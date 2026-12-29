using System.Collections.Concurrent;
using System.Numerics;
using Dalamud.Game.Network.Structures;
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
        internal DateTimeOffset Due;
        internal int Failures;
    }
    private readonly List<ShoppingEntry> marketShoppingEntries = [];
    // Share the actual rows with the saved list so purchases and quantity edits remain in sync.
    private sealed record MaterialShoppingView(bool NonGatherableOnly, List<ShoppingEntry> Entries);
    private MaterialShoppingView? marketMaterialView;
    private List<ShoppingEntry> VisibleShoppingEntries => marketMaterialView?.Entries ?? marketShoppingEntries;
    private readonly ConcurrentQueue<(uint ItemId, uint Quantity)> shoppingPurchases = new();
    private bool marketShoppingMode;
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
        var empty = plan == null || plan.Missing.Length == 0;
        ImGui.BeginDisabled(empty);
        DrawChoice("All missing", false);
        DrawChoice("Non-gatherable only", true);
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
                ImGui.SetTooltip(plan == null ? "Waiting for material data." :
                    empty ? "No raw materials are missing." :
                    (nonGatherableOnly ? "Check missing materials GatherBuddy cannot gather. Uses game data when GatherBuddy is unavailable."
                        : "Check every raw material still missing, including gatherable items.") +
                    "\nUpdates matching quantities and keeps other shopping entries.");
        }
    }
    private void ShopMissingMaterials(bool workshop, bool nonGatherableOnly)
    {
        if (workshop) PrepareWorkshopMaterials();
        else RefreshPreparation();
        var plan = workshop ? workshopPreparation : craftingPreparation;
        if (plan == null || retrievalCatalog == null) return;
        var missing = MarketShopping.MissingMaterials(plan,
            nonGatherableOnly ? WorkshopGatherCheck(GatherBuddyLoaded()) : null);
        if (missing.Length == 0)
        {
            var message = plan.Missing.Length == 0 ? "No raw materials are missing." :
                "All missing materials are gatherable. Shopping list unchanged.";
            if (workshop) workshopStatus = message;
            else craftingPreparationError = message;
            return;
        }
        OpenMarketShoppingRequirements(missing);
        var names = missing.Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        marketMaterialView = new(nonGatherableOnly, marketShoppingEntries.Where(e => names.Contains(e.Request.Name)).ToList());
        if (workshop) workshopStatus = $"Sent {missing.Length} missing material types to Where Is Cheap.";
    }
    private void OpenMarketShoppingRequirements(IEnumerable<MarketShoppingRequest> requirements)
    {
        var items=MarketShopping.WithRequirements(marketShoppingEntries.Select(e=>e.Request),requirements);
        CancelMarketSearch();CancelMarketShopping();marketMaterialView=null;marketShoppingEntries.Clear();
        marketShoppingEntries.AddRange(items.Select(e=>new ShoppingEntry(e)));
        marketShoppingCursor=0;marketShoppingNext=default;marketShoppingMode=true;marketShoppingExpand=false;
        marketPendingLookup=false;SaveMarketShopping();OpenMarketSearch("");
    }
    private void RestoreMarketShopping()
    {
        foreach(var request in (config.MarketShoppingItems ?? []).Take(MarketShopping.MaxItems))
            if(request is not null && !string.IsNullOrWhiteSpace(request.Name) && request.Quantity is >= 0 and <= MarketShopping.MaxQuantity)
                marketShoppingEntries.Add(new(request));
    }
    private void RecordShoppingPurchase(IMarketBoardPurchase purchase)
    {
        var itemId = purchase.CatalogId % 1_000_000;
        if(itemId != 0 && purchase.ItemQuantity > 0)
            shoppingPurchases.Enqueue((itemId, purchase.ItemQuantity));
    }
    private void ApplyShoppingPurchases()
    {
        var changed = false;
        while(shoppingPurchases.TryDequeue(out var purchase))
        {
            var entry = marketShoppingEntries.FirstOrDefault(e => e.Request.Quantity > 0 &&
                (e.ItemId == purchase.ItemId || (!e.Resolved &&
                 string.Equals(e.Request.Name, SearchItemName(purchase.ItemId), StringComparison.OrdinalIgnoreCase))));
            if(entry is null) continue;
            var remaining = (int)Math.Max(0L, (long)entry.Request.Quantity - purchase.Quantity);
            entry.Request = entry.Request with { Quantity = remaining };
            entry.Plans = MarketShopping.Plans(entry.Result?.Listings ?? [], remaining);
            entry.Due = default;
            changed = true;
        }
        if(changed) SaveMarketShopping();
    }
    private void SaveMarketShopping()
    {
        config.MarketShoppingItems = marketShoppingEntries.Select(x => x.Request).ToList(); SaveConfiguration();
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
        if(ImGui.Button("Import Artisan list")) { marketImportError = ""; ImGui.OpenPopup("Import shopping list"); }
        ImGui.SameLine();
        if(ImGui.Button(marketShoppingMode ? "Single item search" : $"Shopping list ({marketShoppingEntries.Count})"))
        {
            marketShoppingMode = !marketShoppingMode;
            if(marketShoppingMode) CancelMarketSearch(); else CancelMarketShopping();
        }
        ImGui.SameLine();
        if(ImGui.Button("Help")) ImGui.OpenPopup("MarketHelp");
        ImGui.SetNextWindowSize(new Vector2(460, 0), ImGuiCond.Always);
        if(ImGui.BeginPopup("MarketHelp"))
        {
            ImGui.TextWrapped("Market board prices across NA, Europe, Japan and Oceania. Recorded listings may have changed or sold. Totals exclude tax; check your character's world access before travel.");
            ImGui.Separator();
            ImGui.TextWrapped("Shopping lists check one item at a time while open. Large lists take longer than the selected refresh interval. Up to 100 listings are returned per queried world/region.");
            ImGui.TextWrapped("Compare total spend and price per item: buying extra can lower the unit price but cost more overall. Whole stacks only; estimates are not a guaranteed lowest-cost combination.");
            ImGui.EndPopup();
        }
        ImGui.SetNextWindowSize(new Vector2(580, 390), ImGuiCond.FirstUseEver);
        if(ImGui.BeginPopupModal("Import shopping list", ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextWrapped("Artisan: Export Remaining Ingredients as Plain Text. Paste the list below, then import.");
            if(ImGui.Button("Paste clipboard")) marketImportText = ImGui.GetClipboardText() ?? "";
            ImGui.InputTextMultiline("##ArtisanList", ref marketImportText, 20001, new Vector2(550, 190));
            ImGui.TextDisabled("Example: 3x Ashen Alumen · one item per line. Up to 100 items.");
            if(marketShoppingEntries.Count > 0) ImGui.TextWrapped("Import replaces your saved shopping list. Repeated item names are combined.");
            if(marketImportError.Length > 0) ImGui.TextWrapped(marketImportError);
            if(ImGui.Button("Import list"))
            {
                var imported = MarketShopping.Parse(marketImportText);
                if(imported.Errors.Length > 0) marketImportError = string.Join("\n", imported.Errors.Take(5));
                else
                {
                    CancelMarketSearch(); CancelMarketShopping(); marketMaterialView = null; marketShoppingEntries.Clear();
                    marketShoppingEntries.AddRange(imported.Items.Select(x => new ShoppingEntry(x)));
                    marketShoppingCursor = 0; marketShoppingMode = true; marketShoppingExpand = false;
                    SaveMarketShopping(); ImGui.CloseCurrentPopup();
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
        var visible = VisibleShoppingEntries;
        foreach(var entry in visible.Where(x => !x.Resolved))
        {
            entry.Resolved = true;
            if(!marketItemNames.TryGetValue(entry.Request.Name, out var id))
            { entry.Status = "No matching item. Check the English item name."; continue; }
            if(id == 0) { entry.Status = "Ambiguous item name; use single-item search."; continue; }
            entry.ItemId = id;
            entry.Status = marketableIds.Contains(id) ? "Queued…" : "Not marketable · see sources below.";
        }
        if(marketShoppingTask is not null || now < marketShoppingNext) return;
        for(var scanned = 0; scanned < visible.Count; scanned++)
        {
            marketShoppingCursor %= visible.Count;
            var entry = visible[marketShoppingCursor++];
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
        if(DrawMarketFilters()) ResetMarketShoppingResults();
        if (marketMaterialView is {} view)
        {
            ImGui.TextUnformatted((view.NonGatherableOnly ? "Non-gatherable only" : "All missing") +
                $" · {view.Entries.Count} of {marketShoppingEntries.Count} items");
            ImGui.SameLine();
            if (ImGui.SmallButton("Show full list")) { marketMaterialView = null; marketShoppingCursor = 0; }
        }
        var visible = VisibleShoppingEntries;
        PumpMarketShopping();
        if(ImGui.Button("Expand all")) marketShoppingExpand = true;
        ImGui.SameLine(); if(ImGui.Button("Collapse all")) marketShoppingExpand = false;
        ImGui.SameLine(); if(ImGui.Button("Refresh list")) foreach(var entry in visible) entry.Due = default;
        ImGui.SameLine(); ImGui.BeginDisabled(visible.Count == 0);
        if(ImGui.Button(marketMaterialView == null ? "Reset list" : "Reset shown"))
        {
            CancelMarketShopping(); marketShoppingCursor = 0;
            if (marketMaterialView != null) marketShoppingEntries.RemoveAll(visible.Contains);
            visible.Clear();
            marketImportText = ""; marketImportError = ""; SaveMarketShopping();
        }
        ImGui.EndDisabled();
        if(marketShoppingEntries.Count == 0) ImGui.TextWrapped("Import your remaining ingredients from Artisan to start.");
        else if(visible.Count == 0) ImGui.TextWrapped("No items left in this selection. Show the full list to see your other items.");
        if(marketTravelStatus.Length > 0) ImGui.TextWrapped(marketTravelStatus);
        if(ImGui.BeginChild("ShoppingItems", new Vector2(0, 0), false))
        {
            for(var i = 0; i < visible.Count; i++)
            {
                var entry = visible[i]; ImGui.PushID(entry.Request.Name);
                var best = entry.Plans.FirstOrDefault(x => x.Complete);
                var summary = entry.Request.Quantity == 0 ? " · Complete" : best is not null ? $" · est. {best.Cost:N0} gil · {best.World}" : entry.Plans.Length > 0 ? " · partial stock" : " · " + entry.Status;
                if(entry.ItemId != 0) summary = " · " + MarketSourceLabel(entry.ItemId) + summary;
                if(marketShoppingExpand is {} expanded) ImGui.SetNextItemOpen(expanded, ImGuiCond.Always);
                var open = ImGui.TreeNodeEx("##ShoppingItem", ImGuiTreeNodeFlags.None);
                if(ImGui.IsItemHovered()) ImGui.SetTooltip("Expand or collapse item details");
                ImGui.SameLine(); ImGui.TextUnformatted($"{entry.Request.Quantity:N0} × {entry.Request.Name}{summary}");
                CopyTextOnClick(entry.Request.Name);ItemRightClick(entry.ItemId);
                if(open)
                {
                    var quantity = entry.Request.Quantity; ImGui.SetNextItemWidth(140);
                    if(ImGui.InputInt("Needed", ref quantity) && quantity is > 0 and <= MarketShopping.MaxQuantity)
                    { entry.Request = entry.Request with { Quantity = quantity }; entry.Plans = MarketShopping.Plans(entry.Result?.Listings ?? [], quantity); SaveMarketShopping(); }
                    ImGui.SameLine(); var remove = ImGui.SmallButton("Remove item");
                    ImGui.TextWrapped(entry.Request.Quantity == 0 ? "Complete" : entry.Status);
                    DrawMarketItemSources(entry.ItemId, entry.Request.Name);
                    if(entry.Request.Quantity > 0 && entry.Result is {} result)
                    {
                        if(result.FailedRegions.Length > 0) ImGui.TextWrapped("Unavailable / possibly older: " + string.Join(", ", result.FailedRegions));
                        ImGui.TextDisabled("Stock shown is limited to the returned 100 listings per queried region/world.");
                        DrawMarketShoppingPlans(entry);
                        if(ImGui.TreeNode("All returned listings")) { DrawMarketListings(result, entry.Request.Name, "ShoppingListings", 240); ImGui.TreePop(); }
                    }
                    ImGui.TreePop();
                    if(remove)
                    {
                        if(ReferenceEquals(marketShoppingActive, entry)) CancelMarketShopping();
                        marketMaterialView?.Entries.RemoveAt(i);
                        marketShoppingEntries.Remove(entry); SaveMarketShopping(); ImGui.PopID(); break;
                    }
                }
                ImGui.PopID();
            }
        }
        ImGui.EndChild(); marketShoppingExpand = null;
    }
    private void DrawMarketShoppingPlans(ShoppingEntry entry)
    {
        if(!ImGui.BeginTable("WorldPlans", 8, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY | ImGuiTableFlags.ScrollX, new Vector2(0, 210))) return;
        foreach(var column in new[] { "World","DC / Region","Option","Buy quantity","Gil / item","Total gil","Stacks","Travel" })
            ImGui.TableSetupColumn(column);
        ImGui.TableSetupScrollFreeze(1, 1); ImGui.TableHeadersRow();
        foreach(var plan in entry.Plans)
        {
            ImGui.PushID((int)plan.WorldId);
            DrawOption(plan, plan.Purchases, false);
            if(plan.HasUnitPriceAlternative) DrawOption(plan, plan.UnitPricePurchases, true);
            ImGui.PopID();
        }
        ImGui.EndTable();
        if(entry.Plans.FirstOrDefault(x => x.WorldId == entry.PlanWorld) is {} selected)
        {
            var rows = entry.PlanUnitPrice && selected.HasUnitPriceAlternative ? selected.UnitPricePurchases : selected.Purchases;
            var quantity = rows.Sum(x => (long)x.Quantity); var cost = rows.Sum(x => x.Total);
            ImGui.TextWrapped($"{selected.World} · {MarketDataCenter(selected.WorldId)} / {selected.Region}: buy {quantity:N0} for {cost:N0} gil before tax · need {entry.Request.Quantity:N0} · " + QuantityDifference(quantity));
            DrawMarketListings(new(rows, [], entry.Result!.FetchedAt), entry.Request.Name, "ChosenStacks", 170);
        }
        string QuantityDifference(long quantity) => quantity >= entry.Request.Quantity ? $"{quantity - entry.Request.Quantity:N0} extra" : $"{entry.Request.Quantity - quantity:N0} short";
        void DrawOption(MarketWorldPlan plan, MarketListing[] rows, bool unitPrice)
        {
            var quantity = rows.Sum(x => (long)x.Quantity); var cost = rows.Sum(x => x.Total);
            ImGui.PushID(unitPrice ? 1 : 0); ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.TextUnformatted(plan.World);
            if(ImGui.IsItemHovered()) ImGui.SetTooltip($"Returned stock on this world: {plan.Available:N0}");
            ImGui.TableNextColumn(); ImGui.TextUnformatted(MarketDataCenter(plan.WorldId) + " / " + plan.Region);
            ImGui.TableNextColumn(); ImGui.TextUnformatted(unitPrice ? "Lowest unit first" : "Lower total est.");
            if(ImGui.IsItemHovered()) ImGui.SetTooltip(unitPrice ? "Whole stacks ordered by unit price until your required quantity is covered." : "Lower total of the cheapest-unit stack plan and a single sufficient stack. Not an exhaustive combination search.");
            ImGui.TableNextColumn(); ImGui.TextUnformatted($"{quantity:N0} ({QuantityDifference(quantity)})");
            ImGui.TableNextColumn(); ImGui.TextUnformatted(quantity > 0 ? ((decimal)cost / quantity).ToString("N2") : "—");
            if(ImGui.IsItemHovered()) ImGui.SetTooltip("Average gil per purchased item across these whole stacks.");
            ImGui.TableNextColumn(); ImGui.TextUnformatted(cost.ToString("N0"));
            ImGui.TableNextColumn(); if(ImGui.SmallButton("View")) { entry.PlanWorld = plan.WorldId; entry.PlanUnitPrice = unitPrice; }
            ImGui.TableNextColumn(); var here = Player.IsLoaded && Player.CurrentWorld.RowId == plan.WorldId;
            ImGui.BeginDisabled(!Player.IsLoaded || shoppingTravel is not null || DateTimeOffset.UtcNow < marketTravelNext);
            if(ImGui.SmallButton("Travel")) TravelToMarketWorld(plan.WorldId);
            ImGui.EndDisabled(); ImGui.PopID();
        }
    }
}
