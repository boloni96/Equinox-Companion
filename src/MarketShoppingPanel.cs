using System.Numerics;
using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed class ShoppingEntry(MarketShoppingRequest request)
    {
        internal MarketShoppingRequest Request = request;
        internal uint ItemId, PlanWorld;
        internal bool Resolved, PlanUnitPrice;
        internal string Status = "Preparing item names…";
        internal MarketResult? Result;
        internal MarketWorldPlan[] Plans = [];
        internal readonly MarketPlanOrder PlanOrder = new();
        internal readonly MarketListingOrder AllOrder = new(), ChosenOrder = new();
        internal DateTimeOffset Due;
        internal int Failures;
    }
    private readonly List<ShoppingEntry> marketShoppingEntries = [];
    private readonly MarketShoppingBook shoppingBook = new();
    private MarketShoppingList? activeShoppingList;
    private bool marketShoppingMode, shoppingShowFilters, shoppingShowDone, shoppingConfirmDelete;
    private string marketImportText = "", marketImportError = "";
    private CancellationTokenSource? marketShoppingCancellation;
    private Task<MarketResult>? marketShoppingTask;
    private ShoppingEntry? marketShoppingActive;
    private DateTimeOffset marketShoppingNext;
    private int marketShoppingCursor;
    private bool? marketShoppingExpand;
    private void DrawMaterialShoppingButtons(PreparationPlan? plan, bool workshop)
    {
        ImGui.TextUnformatted("Where Is Cheap");
        var empty = plan == null || !plan.Missing.Any(item => item.Quantity > 0 && !WorkshopFrames.IsFrame(item.ItemId));
        bool split=workshop && WorkshopDeliveryBoundary.Split(WorkshopSaved());
        ImGui.BeginDisabled(empty);
        DrawChoice("All missing", false);
        ImGui.EndDisabled();
        ImGui.BeginDisabled(empty && !split);
        DrawChoice(split?"Non-gatherable · all groups":"Non-gatherable only", true);
        ImGui.EndDisabled();

        void DrawChoice(string label, bool nonGatherableOnly)
        {
            if (!workshop) SameLineIfFits(ButtonWidth(label));
            if (ImGui.Button(label, workshop ? new Vector2(-1, 0) : Vector2.Zero))
            {
                RetrievalTry(() => ShopMissingMaterials(workshop, nonGatherableOnly));
                if (workshop) ImGui.CloseCurrentPopup();
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(split && nonGatherableOnly ? "Recheck all remaining groups together. Uses recorded storage and your buffer." :
                    plan == null ? "Waiting for material data." :
                    empty ? (plan.Missing.Length == 0 ? "No raw materials are missing." : "Only submarine frames are missing. These stay in FC Workshop.") :
                    (nonGatherableOnly ? "Check missing materials GatherBuddy cannot gather. Uses game data when GatherBuddy is unavailable."
                        : "Check every raw material still missing, including gatherable items.") +
                    "\nCreates a separate shopping list without submarine frames. Other lists keep their quantities.");
        }
    }
    private void ShopMissingMaterials(bool workshop, bool nonGatherableOnly)
    {
        if (workshop && nonGatherableOnly && WorkshopSaved() is {} queue && WorkshopDeliveryBoundary.Split(queue))
        {
            OpenSplitShopping(queue,ReadSplitPurchases(queue,queue.BatchCheckpoint?.Quality??workshopWithdrawQuality));
            return;
        }
        if (workshop) PrepareWorkshopMaterials();
        else RefreshPreparation();
        var plan = workshop ? workshopPreparation : craftingPreparation;
        if (plan == null || retrievalCatalog == null) return;
        if (workshop) plan = WorkshopGatherList.WithBuffer(plan, WorkshopSaved().MaterialBufferPercent);
        var missing = MarketShopping.MissingMaterials(plan,
            nonGatherableOnly ? WorkshopGatherCheck(GatherBuddyLoaded()) : null);
        if (missing.Length == 0)
        {
            var message = plan.Missing.Length == 0 ? "No raw materials are missing." :
                plan.Missing.All(item => WorkshopFrames.IsFrame(item.ItemId)) ?
                    "Only submarine frames are missing. These stay in FC Workshop." :
                    "No non-gatherable shopping materials are missing. Shopping list unchanged.";
            if (workshop) workshopStatus = message;
            else craftingPreparationError = message;
            return;
        }
        var source = workshop ? WorkshopSaved().Name :
            string.IsNullOrWhiteSpace(retrievalName) ? "Crafting" : retrievalName;
        var filter = nonGatherableOnly ? "Non-gatherable only" : "All missing";
        OpenMarketShoppingRequirements(missing, $"{source} · {filter}");
        if (workshop) workshopStatus = missing.Length == 1 ? "Where Is Cheap · 1 missing material." :
            $"Where Is Cheap · {missing.Length} missing materials.";
    }
    private void OpenMarketShoppingRequirements(IEnumerable<MarketShoppingRequest> requirements, string name = "Transfer")
    {
        UpdateShoppingInventory(DateTimeOffset.UtcNow, force: true);
        shoppingBook.Add(name, requirements);
        shoppingState.CountInventory = true;
        CancelMarketSearch();
        LoadSelectedShoppingList(captureStock: true);
        marketShoppingMode = true;
        marketPendingLookup = false;
        SaveShoppingBook();
        OpenMarketSearch("");
    }
    private void LoadSelectedShoppingList(bool captureStock = false)
    {
        CancelMarketShopping();
        shoppingConfirmDelete = false;
        activeShoppingList = shoppingBook.Active;
        if (newSharedShoppingList == activeShoppingList) newSharedShoppingList = null;
        marketShoppingEntries.Clear();
        if (activeShoppingList is {} list)
            marketShoppingEntries.AddRange(list.Items.Select(x => new ShoppingEntry(x)));
        marketShoppingCursor = 0;
        marketShoppingNext = default;
        marketShoppingExpand = false;
        if (captureStock)
        {
            shoppingInventory.Reset();
            UpdateShoppingInventory(DateTimeOffset.UtcNow, force: true);
        }
    }
    private void SyncShoppingQuantities(bool fromJournal = false)
    {
        if (!ReferenceEquals(shoppingBook.Active, activeShoppingList))
            LoadSelectedShoppingList(captureStock: fromJournal);
        else if (fromJournal && activeShoppingList is {} updated &&
            !updated.Items.Select(i => i.Name).SequenceEqual(marketShoppingEntries.Select(e => e.Request.Name)))
            LoadSelectedShoppingList();
        else if (activeShoppingList is {} current)
        {
            // Only the amounts changed. Retain the selected list's price results.
            for (var i = 0; i < marketShoppingEntries.Count; i++)
            {
                var entry = marketShoppingEntries[i];
                if (entry.Request == current.Items[i]) continue;
                entry.Request = current.Items[i];
                entry.Plans = MarketShopping.Plans(entry.Result?.Listings ?? [], entry.Request.Quantity);
                entry.Due = default;
            }
        }
        SaveShoppingBook();
    }
    private void SaveMarketShopping()
    {
        if (shoppingBook.UpdateActive(marketShoppingEntries.Select(x => x.Request)))
            LoadSelectedShoppingList(captureStock: true);
        SaveShoppingBook();
    }
    private void SaveShoppingBook()
    {
        shoppingBook.SaveTo(shoppingState);
        SaveConfiguration();
    }
    private void CancelMarketShopping()
    {
        marketShoppingCancellation?.Cancel(); marketShoppingCancellation?.Dispose(); marketShoppingCancellation = null;
        marketShoppingTask = null; marketShoppingActive = null;
    }
    private void ResetMarketShoppingResults()
    {
        CancelMarketShopping(); marketShoppingCursor = 0;
        foreach(var entry in marketShoppingEntries) { entry.Result = null; entry.Plans = []; entry.Due = default; entry.Failures = 0; if(entry.ItemId != 0) entry.Status = marketableIds.Contains(entry.ItemId) ? "Queued…" : "Not marketable · see sources below."; }
        // The single-item result also belongs to the previous filter scope.
        CancelMarketSearch(); marketResult = null; marketAutoRefreshAt = default;
    }
    private void DrawMarketShoppingToolbar()
    {
        DrawNewShoppingListButton();
        ImGui.SameLine();
        if(ImGui.SmallButton(marketShoppingMode ? "Item search" : $"Lists ({shoppingBook.Lists.Count})"))
        {
            marketShoppingMode = !marketShoppingMode;
            if(marketShoppingMode) { shoppingPollAt = default; CancelMarketSearch(); }
            else CancelMarketShopping();
        }
        ImGui.SameLine();
        if(ImGui.SmallButton("Import")) { marketImportError = ""; ImGui.OpenPopup("Import shopping list"); }
        if(ImGui.IsItemHovered()) ImGui.SetTooltip("Import an Artisan list");
        if (marketShoppingMode)
        {
            ImGui.SameLine();
            var filtered = marketWorld != 0 || marketRegion != 0 || marketQuality != 0;
            if (ImGui.SmallButton(shoppingShowFilters ? "Hide filters" : filtered ? "Filters *" : "Filters"))
                shoppingShowFilters = !shoppingShowFilters;
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Prices, quality, refresh interval and travel destination");
        }
        ImGui.SameLine();
        if(ImGui.SmallButton("?##MarketHelp")) ImGui.OpenPopup("MarketHelp");
        if(ImGui.IsItemHovered()) ImGui.SetTooltip("Shopping help");
        if (marketShoppingMode) DrawShoppingSharing();
        ImGui.SetNextWindowSize(new Vector2(460, 0), ImGuiCond.Always);
        if(ImGui.BeginPopup("MarketHelp"))
        {
            ImGui.TextWrapped("Market board prices across NA, Europe, Japan and Oceania. Recorded listings may have changed or sold. Totals exclude tax; check your character's world access before travel.");
            ImGui.Separator();
            ImGui.TextWrapped("Each import or shortage export creates a new list. Only the selected list checks prices. Completed lists disappear automatically.");
            ImGui.TextWrapped("Paired clients share lists, remaining quantities, edits and deletions. Each client chooses its own list and price filters. The first list received on an empty client opens with counting off.");
            ImGui.TextWrapped("Enable Count my items to reduce Needed when you receive items, even with this window closed. Existing stock and moves between bags, equipped gear and the Armoury Chest don’t count. Turn it off before receiving items already counted by another client.");
            ImGui.TextWrapped("Click a column header to sort, click again to reverse, and click a third time to restore the original order. Price sorting includes worlds with partial stock.");
            ImGui.TextWrapped("Shopping lists check one item at a time while open. Large lists take longer than the selected refresh interval. Up to 100 listings are returned per queried world/region.");
            ImGui.TextWrapped("Compare total spend and price per item: buying extra can lower the unit price but cost more overall. Whole stacks only; estimates are not a guaranteed lowest-cost combination.");
            ImGui.EndPopup();
        }
        ImGui.SetNextWindowSize(new Vector2(580, 390), ImGuiCond.FirstUseEver);
        if(ImGui.BeginPopupModal("Import shopping list", ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextWrapped("Paste an Artisan list to create a new shopping list.");
            if(ImGui.Button("Paste clipboard")) marketImportText = ImGui.GetClipboardText() ?? "";
            SameLineIfFits(32);
            WorkshopInfoHint("In Artisan, choose Export Remaining Ingredients as Plain Text. For example, paste 3x Ashen Alumen on its own line. Import combines repeated item names.");
            ImGui.InputTextMultiline("##ArtisanList", ref marketImportText, 20001, new Vector2(550, 190));
            ImGui.TextDisabled("One item per line · up to 100 items");
            if(marketImportError.Length > 0) ImGui.TextWrapped(marketImportError);
            if(ImGui.Button("Import list"))
            {
                var imported = MarketShopping.Parse(marketImportText, shoppingBook.IsFrameName);
                if(imported.Errors.Length > 0) marketImportError = string.Join("\n", imported.Errors.Take(5));
                else
                {
                    OpenMarketShoppingRequirements(imported.Items, "Artisan");
                    ImGui.CloseCurrentPopup();
                }
            }
            ImGui.SameLine(); if(ImGui.Button("Cancel")) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
        ImGui.Separator();
    }
    private void PumpMarketShopping()
    {
        var now = DateTimeOffset.UtcNow;
        if(marketShoppingTask?.IsCompleted == true && marketShoppingActive is {} completed)
        {
            if(marketShoppingTask.IsCompletedSuccessfully)
            {
                var incoming = marketShoppingTask.Result;
                completed.Result = MarketRefresh.Merge(completed.Result, incoming);
                completed.Failures = incoming.FailedRegions.Length == 0 ? 0 : Math.Min(4, completed.Failures + 1);
                completed.Plans = MarketShopping.Plans(completed.Result.Listings, completed.Request.Quantity);
                completed.Due = MarketRefresh.Next(incoming, completed.Failures, config.MarketRefreshSeconds);
                completed.Status = incoming.FailedRegions.Length > 0 ? "Some regions unavailable; older listings retained." : completed.Plans.Length == 0 ? "No market listings returned." : "Checked " + incoming.FetchedAt.LocalDateTime.ToString("HH:mm:ss");
            }
            else
            {
                _ = marketShoppingTask.Exception;
                completed.Failures = Math.Min(4, completed.Failures + 1);
                completed.Due = MarketRefresh.Next(new([], [], now), completed.Failures);
                completed.Status = "Price check failed; retry queued.";
            }
            marketShoppingTask = null; marketShoppingActive = null;
            marketShoppingCancellation?.Dispose(); marketShoppingCancellation = null;
        }
        if(!marketIndexReady) return;
        foreach(var entry in marketShoppingEntries.Where(x => !x.Resolved))
        {
            entry.Resolved = true;
            if(!marketItemNames.TryGetValue(entry.Request.Name, out var id))
            { entry.Status = "No matching item. Check the English item name."; continue; }
            if(id == 0) { entry.Status = "Ambiguous item name; use single-item search."; continue; }
            entry.ItemId = id;
            entry.Status = marketableIds.Contains(id) ? "Queued…" : "Not marketable · see sources below.";
        }
        if(marketShoppingTask is not null || now < marketShoppingNext) return;
        for(var scanned = 0; scanned < marketShoppingEntries.Count; scanned++)
        {
            marketShoppingCursor %= marketShoppingEntries.Count;
            var entry = marketShoppingEntries[marketShoppingCursor++];
            if(entry.Request.Quantity == 0 || entry.ItemId == 0 || !marketableIds.Contains(entry.ItemId) || now < entry.Due) continue;
            var selected = marketWorlds?.FirstOrDefault(w => w.Id == marketWorld) ?? default;
            var id = entry.ItemId; var region = marketWorld == 0 ? marketRegion : selected.Region;
            var quality = marketQuality; var world = marketWorld; var worldName = selected.Name ?? "";
            marketShoppingCancellation = new(); var token = marketShoppingCancellation.Token;
            marketShoppingActive = entry; entry.Status = "Checking prices…"; marketShoppingNext = now.AddSeconds(2);
            var force = entry.Result is not null;
            marketShoppingTask = Task.Run(() => marketSearch.Search(id, region, quality, token, force, world, worldName), token);
            break;
        }
    }
    private void DrawMarketShopping()
    {
        if (shoppingShowFilters)
        {
            DrawShoppingDestination();
            if (DrawMarketFilters()) ResetMarketShoppingResults();
        }
        else if (shoppingTravel != null && ImGui.SmallButton("Stop travel")) StopShoppingTrip();
        DrawNewSharedList();
        if (activeShoppingList is {} list)
        {
            var controls = ImGui.GetFrameHeight() + ImGui.CalcTextSize("Count my items").X +
                ButtonWidth("More…") + ImGui.GetStyle().ItemSpacing.X * 4;
            ImGui.SetNextItemWidth(Math.Max(100, ImGui.GetContentRegionAvail().X - controls));
            if (ImGui.BeginCombo("##ShoppingLists", $"{list.Name} · {list.Items.Count(x => x.Quantity > 0)} left"))
            {
                foreach (var option in shoppingBook.Lists)
                {
                    var selected = ReferenceEquals(option, list);
                    if (ImGui.Selectable($"{option.Name} · {option.Items.Count(x => x.Quantity > 0)} left", selected) && !selected)
                    {
                        SelectShoppingList(option);
                        break;
                    }
                    if (selected) ImGui.SetItemDefaultFocus();
                }
                ImGui.EndCombo();
            }
            ImGui.SameLine();
            DrawShoppingCounter();
            if (activeShoppingList is {} current)
            {
                ImGui.SameLine();
                DrawShoppingListActions(current);
            }
        }
        else ImGui.TextDisabled(shoppingFlight != null ? "Checking paired lists…" : "Create a list or import missing items.");
        PumpMarketShopping();
        if (marketTravelStatus.Length > 0 && (shoppingTravel != null || shoppingShowFilters ||
            !(marketTravelStatus.StartsWith("Arrived at ") || marketTravelStatus.StartsWith("Already at "))))
            ImGui.TextWrapped(marketTravelStatus);
        if(ImGui.BeginChild("ShoppingItems", new Vector2(0, 0), false))
        {
            for(var i = 0; i < marketShoppingEntries.Count; i++)
            {
                var entry = marketShoppingEntries[i];
                if (entry.Request.Quantity == 0 && !shoppingShowDone) continue;
                ImGui.PushID(entry.Request.Name);
                if(DrawShoppingRow(entry))
                {
                    var quantity = entry.Request.Quantity; ImGui.SetNextItemWidth(140);
                    if(ImGui.InputInt("Needed", ref quantity) && quantity is > 0 and <= MarketShopping.MaxQuantity)
                    { entry.Request = entry.Request with { Quantity = quantity }; entry.Plans = MarketShopping.Plans(entry.Result?.Listings ?? [], quantity); SaveMarketShopping(); }
                    ImGui.SameLine();
                    if (entry.Request.Quantity > 0 && ImGui.SmallButton("Mark done"))
                    {
                        entry.Request = entry.Request with { Quantity = 0 };
                        entry.Plans = [];
                        SaveMarketShopping();
                        ImGui.TreePop(); ImGui.PopID(); break;
                    }
                    if (entry.Request.Quantity > 0) ImGui.SameLine();
                    var remove = ImGui.SmallButton("Remove item");
                    ImGui.TextWrapped(entry.Request.Quantity == 0 ? "Complete" : entry.Status);
                    DrawMarketItemSources(entry.ItemId, entry.Request.Name);
                    if(entry.Request.Quantity > 0 && entry.Result is {} result)
                    {
                        if(result.FailedRegions.Length > 0) ImGui.TextWrapped("Unavailable / possibly older: " + string.Join(", ", result.FailedRegions));
                        ImGui.TextDisabled("Up to 100 listings per region or world.");
                        SameLineIfFits(32);
                        WorkshopInfoHint("Stock totals reflect the listings returned by each search. A large market may have more available.");
                        DrawMarketShoppingPlans(entry);
                        if(ImGui.TreeNode("All returned listings")) { DrawMarketListings(result.Listings, entry.Request.Name, "ShoppingListings", entry.AllOrder, 240); ImGui.TreePop(); }
                    }
                    ImGui.TreePop();
                    if(remove)
                    {
                        if(ReferenceEquals(marketShoppingActive, entry)) CancelMarketShopping();
                        marketShoppingEntries.Remove(entry); SaveMarketShopping(); ImGui.PopID(); break;
                    }
                }
                ImGui.PopID();
            }
        }
        ImGui.EndChild(); marketShoppingExpand = null;
        if (marketShoppingEntries.Count > 0) windowFooter = DrawShoppingEstimate;
    }
    private void DrawShoppingEstimate()
    {
        // Re-read after edits or removals, even if rendering stopped partway
        // through the list. No listing scans, sorting or market requests here.
        ShoppingEstimate total = default;
        foreach (var entry in marketShoppingEntries)
            total = total.Include(entry.Request.Quantity, entry.Plans);
        if (total.Needed == 0) { ImGui.Dummy(Vector2.Zero); return; }
        var text = total.Label;
        // Use the fixed footer alongside the window launcher, outside both
        // scroll regions. Leave the full height of the shopping list intact.
        float width = ImGui.GetContentRegionAvail().X - Math.Max(32, ImGui.GetFrameHeight()) - ImGui.GetStyle().ItemSpacing.X;
        float offset = width - ImGui.CalcTextSize(text).X;
        if (offset > 0) ImGui.SetCursorPosX(ImGui.GetCursorPosX() + offset);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(GoddessAppearance ? EquinoxAppearance.GoddessAccent : new Vector4(.53f, .88f, 1f, 1f), text);
        if (!ImGui.IsItemHovered()) return;
        ImGui.BeginTooltip();
        ImGui.TextUnformatted(
            "Cheapest complete estimate per remaining item across the selected worlds. Includes extra stack items.\n" +
            "Excludes tax, travel and items without enough listed stock on one world.");
        long count = 0, seals = 0;
        foreach (var entry in marketShoppingEntries)
        {
            int price = VentureMaterialPolicy.UnitSeals(entry.ItemId);
            int quantity = entry.Request.Quantity;
            if (price == 0 || quantity <= 0) continue;
            if (count == 0)
            {
                ImGui.Separator();
                ImGui.TextUnformatted("GC alternative · Second Lieutenant · remaining quantities");
            }
            long cost = (long)quantity * price;
            ImGui.TextUnformatted($"{quantity:N0} × {entry.Request.Name} · {cost:N0} seals");
            count += quantity;
            seals += cost;
        }
        if (count > 0) ImGui.TextUnformatted($"{count:N0} items · {seals:N0} seals before spending limits");
        ImGui.EndTooltip();
    }
    private void DrawMarketShoppingPlans(ShoppingEntry entry)
    {
        if(!ImGui.BeginTable("WorldPlans", 8, MarketPriceTableFlags, new Vector2(0, 210))) return;
        foreach(var column in new[] { "World","DC / Region","Option","Buy quantity","Gil / item","Total gil","Stacks" })
            ImGui.TableSetupColumn(column);
        ImGui.TableSetupColumn("Travel", ImGuiTableColumnFlags.NoSort);
        ImGui.TableSetupScrollFreeze(1, 1); ImGui.TableHeadersRow();
        foreach(var option in entry.PlanOrder.Rows(entry.Plans, MarketHeaderSort(), MarketDataCenter))
            DrawOption(option);
        ImGui.EndTable();
        if(entry.Plans.FirstOrDefault(x => x.WorldId == entry.PlanWorld) is {} selected)
        {
            var rows = entry.PlanUnitPrice && selected.HasUnitPriceAlternative ? selected.UnitPricePurchases : selected.Purchases;
            var quantity = rows.Sum(x => (long)x.Quantity); var cost = rows.Sum(x => x.Total);
            ImGui.TextWrapped($"{selected.World} · {MarketDataCenter(selected.WorldId)} / {selected.Region}: buy {quantity:N0} for {cost:N0} gil before tax · need {entry.Request.Quantity:N0} · " + QuantityDifference(quantity));
            DrawMarketListings(rows, entry.Request.Name, "ChosenStacks", entry.ChosenOrder, 170);
        }
        string QuantityDifference(long quantity) => quantity >= entry.Request.Quantity ? $"{quantity - entry.Request.Quantity:N0} extra" : $"{entry.Request.Quantity - quantity:N0} short";
        void DrawOption(MarketPlanRow option)
        {
            var (plan, unitPrice, quantity, cost) = option;
            ImGui.PushID((int)plan.WorldId);
            ImGui.PushID(unitPrice ? 1 : 0); ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.TextUnformatted(plan.World);
            if(ImGui.IsItemHovered()) ImGui.SetTooltip($"Returned stock on this world: {plan.Available:N0}");
            ImGui.TableNextColumn(); ImGui.TextUnformatted(MarketDataCenter(plan.WorldId) + " / " + plan.Region);
            ImGui.TableNextColumn(); ImGui.TextUnformatted(unitPrice ? "Lowest unit first" : "Lower total est.");
            if(ImGui.IsItemHovered()) ImGui.SetTooltip(unitPrice ? "Whole stacks ordered by unit price until your required quantity is covered." : "Lower total of the cheapest-unit stack plan and a single sufficient stack. Not an exhaustive combination search.");
            ImGui.TableNextColumn(); ImGui.TextUnformatted($"{quantity:N0} ({QuantityDifference(quantity)})");
            ImGui.TableNextColumn(); ImGui.TextUnformatted(quantity > 0 ? option.GilPerItem.ToString("N2") : "—");
            if(ImGui.IsItemHovered()) ImGui.SetTooltip("Average gil per purchased item across these whole stacks.");
            ImGui.TableNextColumn(); ImGui.TextUnformatted(cost.ToString("N0"));
            ImGui.TableNextColumn(); if(ImGui.SmallButton($"View ({option.Stacks.Length})")) { entry.PlanWorld = plan.WorldId; entry.PlanUnitPrice = unitPrice; }
            ImGui.TableNextColumn();
            ImGui.BeginDisabled(!Player.IsLoaded || shoppingTravel is not null || DateTimeOffset.UtcNow < marketTravelNext);
            if(ImGui.SmallButton("Travel")) TravelToMarketWorld(plan.WorldId);
            ImGui.EndDisabled(); ImGui.PopID(); ImGui.PopID();
        }
    }
}
