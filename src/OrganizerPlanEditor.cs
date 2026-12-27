using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private readonly OrganizerPlanRows organizerPlanRows = new();
    private RemovedPlanItem? removedPlanItem;
    private string planItemSearch = "", planNameSearch = "";
    private bool editingPlanItems, focusPlanSearch, resetPlanScroll;

    private void ResetPlanEditor()
    {
        removedPlanItem = null;
        planItemSearch = "";
        editingPlanItems = focusPlanSearch = false;
        resetPlanScroll = true;
    }

    private void OpenPlanEditor()
    {
        organizerSelectInventory = false;
        retrievalShowList = true;
        editingPlanItems = focusPlanSearch = resetPlanScroll = true;
    }

    private void SavePlanItemChanges()
    {
        retrievalPreview = [];
        retrievalPlan = [];
        retrievalCraftSteps = [];
        retrievalExportSteps = [];
        retrievalRecipeChoice = 0;
        retrievalPreviewDirty = true;
        InvalidateOrganizePreview();
        if (retrievalEditingPreset != null) RetrievalTry(SaveRetrievalPreset);
    }

    private void RemovePlanItem(uint id)
    {
        var removed = RemovedPlanItem.Remove(retrievalEditingPreset, retrievalItems, id,
            retrievalSelected, retrievalRecipeOverrides, retrievalEntrust);
        if (removed == null) return;
        removedPlanItem = removed;
        retrievalItems = removed.After;
        SavePlanItemChanges();
    }

    private void DrawSavedPlanSearch()
    {
        if (ImGui.IsWindowAppearing()) {
            planNameSearch = "";
            ImGui.SetKeyboardFocusHere();
        }
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##PlanNameSearch", "Find a saved plan…", ref planNameSearch, 100);
    }

    private RetrievalPreset[] MatchingSavedPlans()
    {
        var query = planNameSearch.Trim();
        return config.RetrievalPresets.Where(p => p.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    private RetrievalEntry[] VisibleTransferRows() =>
        organizerPlanRows.Transfer(retrievalItems, retrievalFilterCategories, retrievalSendCategories, OrganizeCategory);

    private void OpenSavedPlan(RetrievalPreset plan, bool edit)
    {
        RetrievalTry(() => {
            var same = retrievalEditingPreset == plan.Name;
            if (retrievalEditingPreset != null) SaveRetrievalPreset();
            var name = same ? retrievalEditingPreset : plan.Name;
            SelectRetrievalPreset(config.RetrievalPresets.First(p => p.Name == name));
            if (edit) OpenPlanEditor();
        });
    }

    // Searching opens the full plan in place. Hide the Transfer actions until Done
    // so a search result can never look like a selection for a bulk transfer.
    private bool DrawPlanEditor()
    {
        if (NoOrganizerPlan && !editingPlanItems && removedPlanItem == null) return false;
        if (focusPlanSearch) {
            ImGui.SetKeyboardFocusHere();
            focusPlanSearch = false;
        }
        ImGui.SetNextItemWidth(Math.Max(120, ImGui.GetContentRegionAvail().X - ImGui.GetFontSize()*9));
        if (ImGui.InputTextWithHint("##PlanItemSearch", "Search plan items by name or ID…", ref planItemSearch, 128))
            editingPlanItems = resetPlanScroll = true;
        if (planItemSearch.Length != 0) {
            ImGui.SameLine();
            if (ImGui.SmallButton("Clear##PlanSearch")) {
                planItemSearch = "";
                resetPlanScroll = focusPlanSearch = true;
            }
        }
        if (editingPlanItems) {
            ImGui.SameLine();
            if (ImGui.SmallButton("Done##PlanSearch")) {
                planItemSearch = "";
                editingPlanItems = focusPlanSearch = false;
            }
            MarketHelp("Return to Transfer with the same category and quality filters.");
        }
        if (removedPlanItem is {} removed && removed.CanUndo(retrievalEditingPreset, retrievalItems)) {
            if (ImGui.SmallButton("Undo remove")) {
                if (removed.Undo(retrievalEditingPreset, ref retrievalItems, retrievalSelected, retrievalRecipeOverrides, retrievalEntrust)) {
                    removedPlanItem = null;
                    SavePlanItemChanges();
                }
            }
            ImGui.SameLine();
            ImGui.TextUnformatted(removed.Item.Name);
        }
        if (!editingPlanItems) return false;
        var rows = organizerPlanRows.Search(retrievalItems, planItemSearch);
        var hint = retrievalEditingPreset == null ? "Unsaved list" : "Changes save automatically";
        ImGui.TextDisabled($"{rows.Length:N0} / {retrievalItems.Length:N0} · All categories · {hint}");
        if (rows.Length == 0)
            ImGui.TextWrapped(retrievalItems.Length == 0 ? "This plan is empty. Add items in Plans." : "No matching items in this plan.");
        else
            DrawEditablePlanRows("##FullPlanItems", rows, true);
        return true;
    }

    private void DrawEditablePlanRows(string table, RetrievalEntry[] rows, bool editor)
    {
        var plan = retrievalEntrust;
        if (!ImGui.BeginTable(table, 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp,
            new(0, Math.Max(80, ImGui.GetContentRegionAvail().Y - 8)))) return;
        if (resetPlanScroll) { ImGui.SetScrollY(0); resetPlanScroll = false; }
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn(plan != null ? "Keep in bags" : "Quantity", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFontSize()*7);
        ImGui.TableSetupColumn("##PlanAction", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFontSize()*4.5f);
        ImGui.TableHeadersRow();
        var height = Math.Max(ImGui.GetFrameHeight(), ImGui.GetTextLineHeight()+4) + ImGui.GetStyle().CellPadding.Y*2;
        var clip = ImGui.ImGuiListClipper();
        clip.Begin(rows.Length, height);
        while (clip.Step()) for (var i = clip.DisplayStart; i < clip.DisplayEnd; ++i) {
            var e = rows[i];
            ImGui.PushID((int)e.ItemId);
            ImGui.TableNextRow(ImGuiTableRowFlags.None, height);
            ImGui.TableNextColumn();
            var protect = plan != null && plan.Protected.Contains(e.ItemId);
            DrawOrganizerItemName(e.ItemId, e.Name, retrievalQuality == RetrievalQuality.HqOnly);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{e.Name} · #{e.ItemId}" + (protect ? " · Protected from Entrust" : ""));
            ImGui.TableNextColumn();
            var amount = plan != null ? plan.Keep.GetValueOrDefault(e.ItemId) : e.Quantity;
            ImGui.SetNextItemWidth(-1);
            if (protect) {
                ImGui.TextDisabled("Protected");
            } else if (ImGui.InputInt("##PlanAmount", ref amount)) {
                if (plan != null) {
                    plan.Keep[e.ItemId] = Math.Clamp(amount, 0, RetainerRetrieval.MaxQuantity);
                    if (retrievalEditingPreset != null) RetrievalTry(SaveRetrievalPreset);
                } else {
                    amount = Math.Clamp(amount, 1, RetainerRetrieval.MaxQuantity);
                    retrievalItems = retrievalItems.Select(x => x.ItemId == e.ItemId ? x with { Quantity = amount } : x).ToArray();
                    SavePlanItemChanges();
                }
            }
            if (protect) MarketHelp("Protected items stay in your bags. Removing the row leaves its protection unchanged.");
            else if (plan != null) MarketHelp("Leave this many in your bags when entrusting. With 100 in bags, 10 sends 90. Zero sends all eligible copies.");
            else if (editor) MarketHelp("Requested quantity before the plan multiplier. All available ignores this number.");
            ImGui.TableNextColumn();
            if (ImGui.SmallButton("Remove")) RemovePlanItem(e.ItemId);
            MarketHelp("Remove this item from the plan. Nothing moves in your inventory.");
            ImGui.PopID();
        }
        clip.End();
        clip.Destroy();
        ImGui.EndTable();
    }
}
