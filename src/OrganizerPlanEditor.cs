using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private readonly OrganizerPlanRows organizerPlanRows = new();
    private RemovedPlanItem? removedPlanItem;
    private PlanAmountEdit? planAmountEdit;
    private string planAmountInput = "";
    private bool planAmountUnchanged;
    private string planItemSearch = "", planNameSearch = "";
    private bool editingPlanItems, resetPlanScroll;

    private void FinishPlanEditor()
    {
        planItemSearch = "";
        planAmountInput = "";
        planAmountEdit = null;
        planAmountUnchanged = false;
        editingPlanItems = false;
    }

    private void ResetPlanEditor()
    {
        removedPlanItem = null;
        FinishPlanEditor();
        resetPlanScroll = true;
    }

    private void OpenPlanEditor()
    {
        organizerSelectInventory = false;
        retrievalShowList = true;
        // Don't grab keyboard focus. Inventory shortcuts must work immediately.
        editingPlanItems = resetPlanScroll = true;
    }

    private void DrawPlanHoverStatus()
    {
        if (!editingPlanItems) return;
        if (ImGui.SmallButton(linkedSelected != null ? "Done viewing" : "Done editing")) {
            FinishPlanEditor();
            return;
        }
        ImGui.SameLine();
        if (linkedSelected != null) { ImGui.TextUnformatted(linkedSelected.Label + " · read only"); return; }
        var hint = duplicateExclusionsOpen ? "Editing duplicate exclusions" :
            OrganizerSelectionBusy ? "Inventory shortcuts paused during transfers" :
            TradeInventoryPickerOpen ? "Bag shortcuts go to Gil & Item Trader" :
            ImGui.GetIO().WantTextInput ? "Press Enter after typing to use inventory shortcuts" : null;
        var title = retrievalEditingPreset ?? "Unsaved list";
        ImGui.TextWrapped(hint == null ? title : $"{title} · {hint}");
        if (hint == null) {
            SameLineIfFits(32);
            WorkshopInfoHint("Hold Shift and hover to add inventory items to this plan. Hold Alt and hover to remove them.");
        }
    }

    private void SavePlanItemChanges()
    {
        planAmountUnchanged = false;
        if (planAmountEdit?.CanUndo(retrievalEditingPreset, retrievalItems, retrievalEntrust) == false)
            planAmountEdit = null;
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
        if (linkedSelected != null || linkedPending != null) return;
        var removed = RemovedPlanItem.Remove(retrievalEditingPreset, retrievalItems, id,
            retrievalSelected, retrievalRecipeOverrides, retrievalEntrust);
        if (removed == null) return;
        removedPlanItem = removed;
        retrievalItems = removed.After;
        SavePlanItemChanges();
    }

    private bool UndoPlanRemoval()
    {
        if (removedPlanItem == null || !removedPlanItem.Undo(retrievalEditingPreset, ref retrievalItems,
            retrievalSelected, retrievalRecipeOverrides, retrievalEntrust)) return false;
        removedPlanItem = null;
        SavePlanItemChanges();
        return true;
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
        ImGui.SetNextItemWidth(Math.Max(120, ImGui.GetContentRegionAvail().X - ImGui.GetFontSize()*5));
        if (ImGui.InputTextWithHint("##PlanItemSearch", "Search plan items by name or ID…", ref planItemSearch, 128)) {
            editingPlanItems = resetPlanScroll = true;
            planAmountUnchanged = false;
        }
        if (planItemSearch.Length != 0) {
            ImGui.SameLine();
            if (ImGui.SmallButton("Clear##PlanSearch")) {
                planItemSearch = "";
                planAmountUnchanged = false;
                resetPlanScroll = true;
            }
        }
        if (removedPlanItem is {} removed && removed.CanUndo(retrievalEditingPreset, retrievalItems)) {
            if (ImGui.SmallButton("Undo remove")) UndoPlanRemoval();
            ImGui.SameLine();
            ImGui.TextUnformatted(removed.Item.Name);
        }
        if (!editingPlanItems) return false;
        var rows = organizerPlanRows.Search(retrievalItems, planItemSearch);
        var hint = linkedSelected != null ? "Edit on the original client" : retrievalEditingPreset == null ? "Unsaved list" : "Changes save automatically";
        ImGui.TextDisabled($"{rows.Length:N0} / {retrievalItems.Length:N0} · All categories · {hint}");
        if (linkedSelected == null && retrievalItems.Length > 0 && DrawPlanAmountControls(rows))
            rows = organizerPlanRows.Search(retrievalItems, planItemSearch);
        if (rows.Length == 0)
            ImGui.TextWrapped(retrievalItems.Length == 0 ? "Shift-hover an inventory item or add items in Plans." : "No matching items in this plan.");
        else
            DrawEditablePlanRows("##FullPlanItems", rows, true);
        return true;
    }

    private bool DrawPlanAmountControls(RetrievalEntry[] rows)
    {
        var keep = retrievalEntrust != null;
        var min = keep ? 0 : 1;
        var max = RetainerRetrieval.MaxQuantity / (keep ? 1 : Math.Max(1, retrievalMultiplier));
        var filtered = !string.IsNullOrWhiteSpace(planItemSearch);
        ImGui.TextUnformatted(keep ? "Keep in bags" : "Quantity");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(ImGui.GetFontSize()*7);
        if (ImGui.InputTextWithHint("##PlanBulkAmount", $"{min}–{max:N0}", ref planAmountInput, 24))
            planAmountUnchanged = false;
        var valid = int.TryParse(planAmountInput, out var amount) && amount >= min && amount <= max;
        ImGui.SameLine();
        ImGui.BeginDisabled(!valid || rows.Length == 0 || OrganizerSelectionBusy);
        var apply = ImGui.Button(filtered ? $"Set matches · {rows.Length:N0}" : $"Set all · {rows.Length:N0}");
        ImGui.EndDisabled();
        MarketHelp(keep
            ? "Set Keep in bags for every matching item. Zero keeps none. Protected items and category rules stay unchanged."
            : $"Set each requested quantity before the ×{retrievalMultiplier:N0} multiplier. All available ignores these amounts.");
        if (apply) {
            var edit = PlanAmountEdit.Create(retrievalEditingPreset, retrievalItems, retrievalEntrust, rows, amount);
            if (edit != null) {
                removedPlanItem = null;
                retrievalItems = edit.After;
                retrievalEntrust = edit.AfterEntrust;
                planAmountEdit = edit;
                SavePlanItemChanges();
                return true;
            }
            planAmountUnchanged = true;
        }
        if (!valid && planAmountInput.Length > 0)
            ImGui.TextDisabled($"Enter a whole number from {min} to {max:N0}.");
        else if (planAmountUnchanged) ImGui.TextDisabled("No editable amounts needed changing.");
        if (planAmountEdit is {} undo && undo.CanUndo(retrievalEditingPreset, retrievalItems, retrievalEntrust)) {
            ImGui.BeginDisabled(OrganizerSelectionBusy);
            var restore = ImGui.SmallButton($"Undo bulk edit · {undo.Changed:N0}");
            ImGui.EndDisabled();
            MarketHelp("Restore all amounts from the last bulk edit, even if the search has changed.");
            if (restore && undo.Undo(retrievalEditingPreset, ref retrievalItems, ref retrievalEntrust)) {
                planAmountEdit = null;
                SavePlanItemChanges();
                return true;
            }
        }
        return false;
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
            if (linkedSelected != null) {
                ImGui.TextDisabled(protect ? "Protected" : amount.ToString("N0"));
            } else if (protect) {
                ImGui.TextDisabled("Protected");
            } else if (ImGui.InputInt("##PlanAmount", ref amount)) {
                if (plan != null) {
                    planAmountEdit = null;
                    plan.Keep[e.ItemId] = Math.Clamp(amount, 0, RetainerRetrieval.MaxQuantity);
                    SavePlanItemChanges();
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
            if (linkedSelected == null) {
                if (ImGui.SmallButton("Remove")) RemovePlanItem(e.ItemId);
                MarketHelp("Remove this item from the plan. Nothing moves in your inventory.");
            }
            ImGui.PopID();
        }
        clip.End();
        clip.Destroy();
        ImGui.EndTable();
    }
}
