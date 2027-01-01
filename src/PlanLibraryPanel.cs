using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private string libraryKind = "plan", librarySearch = "", libraryFilter = "";
    private string[] libraryRows = [];
    private string[]? libraryFilteredFrom;
    private bool libraryRemove;
    private MarketShoppingList? libraryShopping;
    private MarketShoppingRequest[] libraryItems = [];

    private void ChangeLibraryKind(string kind)
    {
        libraryKind = kind;
        librarySelection = libraryRequested = null;
        libraryView = null;
        libraryMessage = librarySearch = libraryFilter = "";
        libraryShopping = null;
        libraryRemove = false;
        if (kind == "shop") shoppingRetryAfter = shoppingPollAt = default;
        else LoadRetrievalCatalog();
    }

    private void DrawPlanLibraryButton(string initial)
    {
        if (ImGui.SmallButton(initial == "plan" ? "Sharing…" : "Shared lists…"))
        {
            ChangeLibraryKind(initial);
            libraryRetry = libraryPoll = default;
            if (libraryLabel.Length == 0)
                libraryLabel = CurrentSharedCharacter()?.Name ?? "";
            ImGui.OpenPopup("Shared lists");
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Manage sharing and independent copies. Shared Organizer plans appear automatically in your normal plan lists.");
        ImGui.SetNextWindowSize(Vector2.Min(new Vector2(590,540),ImGui.GetMainViewport().WorkSize * 0.92f),ImGuiCond.Appearing);
        if (!ImGui.BeginPopup("Shared lists")) return;
        try
        {
            libraryVisibleUntil = DateTimeOffset.UtcNow.AddSeconds(1);
            if (ImGui.SmallButton("Close")) ImGui.CloseCurrentPopup();
            ImGui.SameLine();
            if (ImGui.SmallButton("Refresh"))
            {
                shoppingRetryAfter = shoppingPollAt = libraryRetry = libraryPoll = default;
                libraryCheckServer = true;
                libraryRevision = -1;
                libraryCheck = default;
            }
            ImGui.SameLine();
            ImGui.TextUnformatted("Shared lists · Equinox Journal");
            if (!ShoppingPaired || libraryScope.Length == 0 || libraryScope != ShoppingScope)
            {
                ImGui.TextWrapped("Pair Companion with the same Journal and turn on sync to browse shared lists.");
                return;
            }
            if (libraryKind != "shop") DrawLibraryPublisher();
            ImGui.Separator();
            void Kind(string key, string title)
            {
                ImGui.BeginDisabled(libraryKind == key);
                if (ImGui.SmallButton(title)) ChangeLibraryKind(key);
                ImGui.EndDisabled();
            }
            Kind("plan","Organizer");
            ImGui.SameLine(); Kind("queue","FC workshop");
            ImGui.SameLine(); Kind("shop","Where Is Cheap");
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##FindShared","Search lists or publisher…",ref librarySearch,100);
            if (libraryKind == "shop") DrawShoppingCopies();
            else DrawLibraryIndex();
            if (libraryMessage.Length != 0) ImGui.TextWrapped(libraryMessage);
            if (libraryView is { } view) DrawLibraryPreview(view);
        }
        finally { ImGui.EndPopup(); }
    }

    private void DrawLibraryPublisher()
    {
        if (planPublisher?.Enabled != true)
        {
            ImGui.TextWrapped("Shared plans appear in the normal Organizer lists for everyone paired to this Journal. Only the original client edits them.");
            ImGui.SetNextItemWidth(164);
            ImGui.InputTextWithHint("##Publisher","Your display name",ref libraryLabel,40);
            ImGui.SameLine();
            ImGui.BeginDisabled(!PlanLibrary.Label(libraryLabel,40) || libraryFlight != null || planPublisher?.Removing == true);
            if (ImGui.SmallButton("Share all my plans and queues"))
            {
                var publisher = planPublisher ?? new PlanPublisher();
                publisher.Enabled = true;
                publisher.Removing = false;
                publisher.Label = libraryLabel.Trim();
                config.PlanPublishers[libraryScope] = publisher;
                SaveConfiguration();
                ResetPlanLibrary(libraryScope);
                libraryStatus = "Preparing saved lists…";
            }
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Share this profile’s saved Organizer plans and non-empty FC queues with everyone paired to this Journal.\nFuture saves sync automatically. Others can use plans directly and make independent copies.");
        }
        else
        {
            ImGui.TextUnformatted($"Sharing as {planPublisher.Label}"); ImGui.SameLine();
            if (ImGui.SmallButton(libraryRemove ? "Cancel" : "Stop sharing…")) libraryRemove = !libraryRemove;
            if (libraryRemove)
            {
                ImGui.TextWrapped("Remove this publisher’s plans and queues from the shared browser? Local lists, saved copies and live shopping stay intact.");
                ImGui.BeginDisabled(libraryFlight != null);
                if (ImGui.SmallButton("Remove my shared versions"))
                {
                    planPublisher.Enabled = false;
                    planPublisher.Removing = true;
                    SaveConfiguration();
                    libraryRemove = false;
                    ResetPlanLibrary(libraryScope);
                    libraryStatus = "Removing shared versions…";
                }
                ImGui.EndDisabled();
            }
        }
        if (libraryError.Length > 0) ImGui.TextWrapped(libraryError);
        else if (libraryFlight?.Request.Change is { } sending)
            ImGui.TextWrapped((sending.Payload == null ? "Removing · " : "Sharing · ") + sending.Name);
        else if (libraryStatus.Length > 0) ImGui.TextWrapped(libraryStatus);
        if (libraryConflicts > 0)
            ImGui.TextWrapped($"{libraryConflicts} versions differ on another client. Both versions kept. You can copy the shared version under a new name.");
    }

    private void DrawLibraryIndex()
    {
        if (ImGui.BeginChild("SharedCatalog",new Vector2(0,ImGui.GetTextLineHeightWithSpacing()*6),true))
        {
            int shown = 0;
            foreach (var row in libraryIndex)
            {
                if (row.Kind != libraryKind || (!row.Name.Contains(librarySearch,StringComparison.OrdinalIgnoreCase)
                    && !row.Author.Contains(librarySearch,StringComparison.OrdinalIgnoreCase))) continue;
                shown++;
                var selected = librarySelection != null && PlanLibrary.Matches(librarySelection,row);
                var label = $"{row.Name} · {row.Author}" + (row.Owner == libraryOwner ? " · mine" : "");
                ImGui.PushID(row.Owner + row.Id);
                if (ImGui.Selectable(label,selected))
                {
                    libraryView = null;
                    libraryFilter = "";
                    libraryMessage = "Opening shared list…";
                    librarySelection = libraryRequested = new(row.Owner,row.Kind,row.Id,row.Hash);
                    libraryRetry = default;
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"{label}\nUpdated {DateTimeOffset.FromUnixTimeMilliseconds(row.Updated).LocalDateTime:g} · read-only preview");
                ImGui.PopID();
            }
            if (shown == 0) ImGui.TextWrapped(libraryReceived == default ?
                (libraryError.Length == 0 ? "Checking Journal…" : "No shared lists loaded.") :
                librarySearch.Length == 0 ? "No shared lists here yet. Enable sharing on the client that saved them." : "No matches.");
        }
        ImGui.EndChild();
    }

    private void DrawShoppingCopies()
    {
        if (shoppingSyncError.Length > 0) ImGui.TextWrapped(shoppingSyncError);
        ImGui.TextWrapped("Shopping lists already sync live. A copy gets its own quantities and is also visible to paired shoppers.");
        if (ImGui.BeginChild("LiveShopping",new Vector2(0,ImGui.GetTextLineHeightWithSpacing()*6),true))
        {
            int shown = 0;
            foreach (var list in shoppingBook.Lists)
            {
                if (!list.Name.Contains(librarySearch,StringComparison.OrdinalIgnoreCase)) continue;
                shown++;
                ImGui.PushID(list.Id);
                if (ImGui.Selectable(list.Name,libraryShopping == list))
                {
                    libraryShopping = list;
                    libraryMessage = libraryFilter = "";
                    libraryView = null;
                }
                ImGui.PopID();
            }
            if (shown == 0) ImGui.TextDisabled("No matching shopping lists.");
        }
        ImGui.EndChild();
        if (libraryShopping is not { } selected) return;
        if (!shoppingBook.Lists.Contains(selected))
        {
            libraryShopping = null;
            libraryView = null;
            libraryMessage = "That shopping list has finished or was removed.";
            return;
        }
        if (libraryView != null && libraryItems.SequenceEqual(selected.Items)) return;
        libraryItems = [..selected.Items];
        string[] rows = selected.Items.Where(x => x.Quantity > 0).Select(x => $"{x.Quantity:N0} × {x.Name}").ToArray();
        libraryView = new($"{selected.Name} · {rows.Length} requests left",rows,() =>
        {
            shoppingBook.CopyOutstanding(selected);
            SaveShoppingBook();
        });
    }

    private void DrawLibraryPreview(SharedView view)
    {
        ImGui.TextWrapped(view.Summary);
        if (ImGui.SmallButton(libraryKind switch { "shop" => "Copy remaining requests", "queue" => "Save inactive queue", _ => "Save local copy" }))
        {
            try
            {
                view.Copy();
                libraryMessage = libraryKind switch
                {
                    "shop" => $"Saved · {shoppingBook.Lists[1].Name}",
                    "queue" => $"Saved · {config.SavedWorkshopQueues[^1].Name}",
                    _ => $"Saved · {config.RetrievalPresets[^1].Name}"
                };
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { libraryMessage = ex.Message; }
        }
        ImGui.SameLine(); ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint("##FindSharedItems","Find an item…",ref libraryFilter,100) || libraryFilteredFrom != view.Lines)
        {
            libraryFilteredFrom = view.Lines;
            libraryRows = libraryFilter.Length == 0 ? view.Lines :
                view.Lines.Where(x => x.Contains(libraryFilter,StringComparison.OrdinalIgnoreCase)).ToArray();
        }
        if (ImGui.BeginChild("SharedPreview",Vector2.Zero,true))
        {
            var clip = ImGui.ImGuiListClipper();
            clip.Begin(libraryRows.Length,ImGui.GetTextLineHeightWithSpacing());
            while (clip.Step()) for (int i=clip.DisplayStart; i<clip.DisplayEnd; i++)
                ImGui.TextUnformatted(libraryRows[i]);
            clip.End(); clip.Destroy();
        }
        ImGui.EndChild();
    }
}
