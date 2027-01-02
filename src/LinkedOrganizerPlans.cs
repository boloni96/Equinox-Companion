using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private readonly LinkedPlanIndex linkedPlans = new();
    private LinkedPlanSelection? linkedSelected, linkedPrevious, linkedPreparation, linkedCleared;
    private string? linkedPending;
    private DateTimeOffset linkedVisibleUntil;
    private sealed record PlanDecode(LibraryRead Read, Task<RetrievalPreset> Work);
    private PlanDecode? linkedDecode;

    private void ShowLinkedPlanLists()
    {
        var now = DateTimeOffset.UtcNow;
        if (linkedVisibleUntil < now && libraryReceived < now.AddSeconds(-4))
            libraryPoll = default;
        linkedVisibleUntil = now.AddSeconds(1);
    }

    private bool WatchingLinkedPlans(DateTimeOffset now) =>
        linkedVisibleUntil > now || linkedSelected != null || linkedPending != null || linkedCollectionPlans.Count > 0 || deliveryLinkedKeys.Count > 0;

    private void ResetLinkedPlans(bool changedPairing)
    {
        linkedPlans.Clear();
        linkedDecode = null;
        if (!changedPairing) return;
        linkedPending = null;
        linkedCollectionPlans.Clear();
        linkedCollectionLabels.Clear();
        UpdateDeliveryLinks();
        if (linkedPrevious != null)
        {
            craftingWithdrawalPrevious = null;
            craftingWithdrawalPreviousEditing = null;
            linkedPrevious = null;
        }
        if (linkedPreparation != null) { preparationRestore = null; linkedPreparation = null; }
        if (linkedCleared != null) { retrievalCleared = null; linkedCleared = null; }
        // Never switch from an item allowlist to "all retainer items" on disconnect.
        // Retire the old selection when any operation using it has finished.
        if (linkedSelected != null) linkedSelected = new("", "", "Disconnected plan");
    }

    private void ReceiveLinkedPlans(LibraryRequest request, LibraryReply reply)
    {
        linkedPlans.Update(reply.Entries, reply.Owner);
        if (request.Read is not { Kind: "plan" } read || reply.Payload is not { } payload ||
            linkedPlans.Find(read.Owner + "/" + read.Id) is not { Plan: null } row ||
            row.Read != read || linkedDecode != null || retrievalCatalog is not { } catalog) return;

        var categories = StorageGroups().SelectMany(group => group.Categories).Select(c => c.Id).ToHashSet();
        linkedDecode = new(read, Task.Run(() =>
            OrganizerPlanTemplate.Decode(payload, catalog.Names, catalog.Recipes, categories.Contains)));
    }

    private LibraryRead? NextLinkedRead()
    {
        if (linkedDecode != null) return null;
        var read = linkedPlans.Needed(linkedPending, linkedSelected, linkedCollectionPlans, deliveryLinkedKeys);
        if (read == null || retrievalCatalog != null) return read;
        LoadRetrievalCatalog();
        return null;
    }

    private bool LinkedBusy => OrganizerSelectionBusy || WorkshopUiBusy || deliveryRun.Length != 0;
    private LinkedPlanRow? LinkedTarget => (linkedPending ?? linkedSelected?.Key) is { } key ? linkedPlans.Find(key) : null;
    private bool LinkedWaiting => linkedPending != null || (linkedSelected != null && LinkedTarget?.Read.Hash != linkedSelected.Hash);

    private void TickLinkedPlans()
    {
        if (linkedDecode is { Work.IsCompleted: true } job)
        {
            linkedDecode = null;
            if (job.Work.IsCompletedSuccessfully)
                linkedPlans.Resolve(job.Read, job.Work.Result, "");
            else
            {
                var error = job.Work.Exception?.GetBaseException();
                linkedPlans.Resolve(job.Read, null, error is ArgumentException or InvalidOperationException
                    ? error.Message : "Couldn't read this plan. Check the original and retry.");
            }
        }
        if (linkedSelected is { Key.Length: 0 } && !LinkedBusy)
        {
            var pending = linkedPending;
            var restoreTab = retrievalShowList;
            SelectRetrievalPreset(new("Disconnected plan", []), linkedSelected with { Key = "disconnected" });
            retrievalShowList = restoreTab;
            linkedPending = pending;
        }
        if (linkedPending == null && linkedSelected == null) return;
        if (LinkedTarget is not { Plan: { } plan } row) return;
        if (linkedPending == null && linkedSelected != null && linkedSelected.Hash == row.Read.Hash)
        {
            if (linkedSelected.Label != row.Label) linkedSelected = linkedSelected with { Label = row.Label };
            return;
        }
        if (LinkedBusy || editingPlanItems) return;
        var link = new LinkedPlanSelection(row.Key, row.Read.Hash, row.Label);
        if (linkedPending != null)
        {
            SelectRetrievalPreset(plan, link);
            return;
        }

        // The source owns the plan. Destination, partial selection and the open tab
        // belong to this client. Never include new IDs in a user's partial selection.
        var destination = retrievalSendTo;
        var show = retrievalShowList;
        var withdraw = retrievalEntrustWithdrawal;
        var previewSelected = retrievalPreviewSelected;
        var subset = retrievalSelected.Count == retrievalItems.Length ? null : retrievalSelected.ToHashSet();
        SelectRetrievalPreset(plan, link);
        retrievalSendTo = destination;
        retrievalShowList = show;
        retrievalEntrustWithdrawal = withdraw && retrievalEntrust != null;
        if (subset != null) retrievalSelected.IntersectWith(subset);
        retrievalPreviewSelected = previewSelected;
    }

    private void ChooseLinkedPlan(LinkedPlanRow row)
    {
        if (LinkedBusy) return;
        if (retrievalEditingPreset != null) SaveRetrievalPreset();
        FinishPlanEditor();
        linkedPending = row.Key;
        row.Error = "";
        libraryRetry = default;
        TickLinkedPlans();
    }

    private void RequireEditablePlan()
    {
        if (linkedSelected != null || linkedPending != null)
            throw new InvalidOperationException("Edit the original plan or make an independent copy first.");
    }

    private void CopyLinkedPlan()
    {
        if (LinkedWaiting || LinkedBusy || LinkedTarget?.Plan is not { } plan) return;
        var copy = OrganizerPlanTemplate.Copy(plan, config.RetrievalPresets, retrievalName);
        config.RetrievalPresets.Add(copy);
        SaveConfiguration();
        SelectRetrievalPreset(copy);
        OpenPlanEditor();
    }

    private int DrawLinkedRows(string search, bool savedTab)
    {
        var query = search.Trim();
        int count = 0;
        foreach (var row in linkedPlans.Rows)
        {
            if (!row.Label.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            count++;
            ImGui.PushID(row.Key);
            ImGui.BeginDisabled(LinkedBusy);
            if (savedTab)
            {
                if (ImGui.SmallButton("Use")) RetrievalTry(() => ChooseLinkedPlan(row));
                ImGui.SameLine();
            }
            if (row.Plan != null) DrawPlanIcons(row.Plan);
            if (ImGui.Selectable(row.Label, (linkedPending ?? linkedSelected?.Key) == row.Key))
                RetrievalTry(() => ChooseLinkedPlan(row));
            if (LinkedBusy && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("Finish the current operation to switch shared plans.");
            else if (row.Plan != null) DrawRetrievalPresetContents(row.Plan);
            else if (ImGui.IsItemHovered()) ImGui.SetTooltip(row.Error.Length > 0 ? row.Error :
                "Use directly from " + row.Entry.Author + ". Saved edits follow automatically.");
            ImGui.EndDisabled();
            ImGui.PopID();
        }
        return count;
    }

    private void DrawLinkedStatus()
    {
        if (!LinkedWaiting)
        {
            if (linkedSelected != null && libraryError.Length != 0)
                ImGui.TextWrapped("Using the last synced plan. " + libraryError);
            return;
        }
        var row = LinkedTarget;
        var message = libraryError.Length != 0 ? libraryError :
            row == null && (libraryReceived != default || libraryScope == "") ? "Plan unavailable. Choose another plan." :
            row?.Error.Length > 0 ? row.Error :
            LinkedBusy ? "Plan update waiting for the current operation." :
            editingPlanItems ? "Finish viewing to apply the latest version." : "Loading shared plan…";
        ImGui.TextWrapped(message);
        if (linkedPending != null)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("Cancel##SelectShared")) linkedPending = null;
        }
        if (libraryError.Length > 0 || row?.Error.Length > 0)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton("Retry##Linked"))
            {
                if (row != null) row.Error = "";
                libraryPoll = libraryRetry = default;
            }
        }
    }
}
