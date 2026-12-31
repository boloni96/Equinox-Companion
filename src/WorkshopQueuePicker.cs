using Dalamud.Bindings.ImGui;
using Book=EquinoxCompanion.WorkshopQueueBook;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private WorkshopQueueSave? workshopDisplayedQueue;
    private bool workshopQueueCreating;
    private string workshopQueueName="",workshopQueueError="";
    private (int Row,RetrievalEntry Entry)[] workshopMoveChoices=[];
    private int workshopMoveChoice;

    private string WorkshopQueueLock(WorkshopQueueSave q)
    {
        if(WorkshopUiBusy || fleetRun!=null || deliveryRun.Length!=0)
            return "Finish or stop the active task before switching queues.";
        if(kitDraft!=null || spareDraft!=null)
            return "Choose Back to deliveries in Item Delivery before switching queues.";
        if(!Book.CanSwitch(q))return "Finish collecting or storing the current part before switching queues.";
        return "";
    }

    private void ResetWorkshopMaterialPreviews()
    {
        ResetWorkshopGatherPreview();
        workshopPreparation=workshopArtisanPreview=null;
        workshopPreparationOutputs=[];workshopMaterialSources=null;
        workshopPreparedQualities=[];workshopNqWithdraw=[];workshopHqWithdraw=[];
        workshopPreparationNotice=workshopArtisanNotice="";
        workshopRetryAt=workshopChestRefreshDue=default;
        workshopSeenStock=retrievalStock;
        workshopSeenRevision=Volatile.Read(ref workshopInventoryRevision);
        workshopSupplySource=workshopSupplyPreview=null;
        workshopArtisanBatch=null;workshopBatchOwner=0;workshopBatchMessage="";
        workshopQueueSpace=null;workshopSpaceIssue=workshopFrameSources="";
        workshopPinnedCount=workshopSuggestedCount=0;workshopOpenBatch=false;
    }

    // Called only at rest. Never stop a live operation or bind the next queue
    // to a workshop simply because it was selected.
    private void ResetQueueSelection()
    {
        ResetWorkshopMaterialPreviews();
        ResetWorkshopBulk();
        partReview=null;upgradeSpares=null;upgradeIndex=null;upgradePlanRoster=null;partReviewError="";
        spareRows=[];spareSelection.Clear();
        workshopBatchThrough=null;framesPreparedThrough=0;
        workshopSelection.Clear();workshopActive=null;workshopBefore=null;workshopSupply=null;
        workshopSearch="";workshopAddQuantity=1;
        workshopClearRequested=workshopOptionsRequested=false;
        workshopMoveChoices=[];
    }

    private void WorkshopQueueChanged(WorkshopQueueSave next,bool created=false)
    {
        ResetQueueSelection();
        workshopDisplayedQueue=next;
        if(created)workshopView=0;
        workshopStatus=$"Selected {next.Name} · the in-game project is unchanged.";
        SaveConfiguration();
    }

    private void EditWorkshopQueue(WorkshopQueueSave q,bool create)
    {
        workshopQueueCreating=create;
        workshopQueueName=create?"":q.Name;
        workshopQueueError="";
        workshopMoveChoices=create?Book.Movable(q).ToArray():[];
        workshopMoveChoice=-1;
        ImGui.OpenPopup("Workshop queue");
    }

    // Return immediately after a selection change. No button in this frame
    // may still reference the old queue while WorkshopSaved returns the new one.
    private bool DrawWorkshopQueuePicker(WorkshopQueueSave q)
    {
        string locked=WorkshopQueueLock(q);
        ImGui.BeginDisabled(locked.Length!=0);
        WorkshopQueueSave? next=null;
        bool create=false,manage=false;
        if(ImGui.BeginTable("WorkshopQueuePicker",3,ImGuiTableFlags.SizingStretchSame)){
            ImGui.TableSetupColumn("Queue",ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("New",ImGuiTableColumnFlags.WidthFixed,ButtonWidth("New queue…"));
            ImGui.TableSetupColumn("Edit",ImGuiTableColumnFlags.WidthFixed,ButtonWidth("Manage…"));
            ImGui.TableNextColumn();
            ImGui.SetNextItemWidth(-1);
            if(ImGui.BeginCombo("##queue","Queue · "+q.Name)){
                int id=0;
                foreach(var saved in Book.For(config,q.Character)){
                    ImGui.PushID(id++);
                    int total=saved.Items.Sum(e=>e.Quantity);
                    if(ImGui.Selectable($"{saved.Name} · {saved.Completed}/{total} collected",saved==q) && saved!=q)
                        next=saved;
                    ImGui.PopID();
                }
                ImGui.EndCombo();
            }
            if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(locked.Length>0?locked:
                    "Run full queue processes only this queue. Finished parts in other queues stay protected from frame exchange until you clear their completed rows.");
            ImGui.TableNextColumn();create=ImGui.Button("New queue…");
            ImGui.TableNextColumn();manage=ImGui.Button("Manage…");
            ImGui.EndTable();
        }
        ImGui.EndDisabled();
        if(locked.Length>0 && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))ImGui.SetTooltip(locked);
        if(next!=null){
            Book.Select(config,q,next);
            WorkshopQueueChanged(next);
            return true;
        }
        if(create || manage)EditWorkshopQueue(q,create);
        if(!ImGui.BeginPopup("Workshop queue"))return false;
        try{
            bool adding=workshopQueueCreating;
            ImGui.TextUnformatted(adding?"New queue":"Manage queue · "+q.Name);
            float width=ImGui.GetFontSize()*23;
            ImGui.SetNextItemWidth(width);
            ImGui.InputTextWithHint("##name","Queue name",ref workshopQueueName,180);
            if(adding && workshopMoveChoices.Length>0){
                string Label(int index){
                    var (row,item)=workshopMoveChoices[index];
                    return $"Move row {row+1} · {item.Quantity} × {item.Name}";
                }
                ImGui.SetNextItemWidth(width);
                if(ImGui.BeginCombo("##initial",workshopMoveChoice<0?"Start empty":Label(workshopMoveChoice))){
                    if(ImGui.Selectable("Start empty",workshopMoveChoice<0))workshopMoveChoice=-1;
                    for(int i=0;i<workshopMoveChoices.Length;i++)
                        if(ImGui.Selectable(Label(i),workshopMoveChoice==i))workshopMoveChoice=i;
                    ImGui.EndCombo();
                }
                if(workshopMoveChoice>=0)ImGui.TextUnformatted("Only the remaining copies move to this queue.");
            }
            if(adding)ImGui.TextUnformatted("Creating a queue leaves the in-game project unchanged.");
            bool remove=false;
            ImGui.BeginDisabled(locked.Length!=0);
            bool save=ImGui.Button(adding?"Create and select":"Rename");
            if(!adding && config.SavedWorkshopQueues.Any(other=>other.Character==q.Character)){
                ImGui.SameLine();
                ImGui.BeginDisabled(!Book.Empty(q));
                remove=ImGui.Button("Remove empty queue");
                if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && !Book.Empty(q))
                    ImGui.SetTooltip("Clear the selected queue in Workshop options first.");
                ImGui.EndDisabled();
            }
            ImGui.EndDisabled();
            ImGui.SameLine();
            if(ImGui.Button("Cancel"))ImGui.CloseCurrentPopup();
            if(locked.Length!=0)ImGui.TextUnformatted(locked);
            else if(save || remove){
                try{
                    if(remove)WorkshopQueueChanged(Book.Delete(config,q));
                    else if(adding){
                        int row=workshopMoveChoice<0?-1:workshopMoveChoices[workshopMoveChoice].Row;
                        WorkshopQueueChanged(Book.Create(config,q,workshopQueueName,row),true);
                    }else{
                        Book.Rename(config,q,workshopQueueName);
                        SaveConfiguration();
                    }
                    ImGui.CloseCurrentPopup();
                    return true;
                }catch(InvalidOperationException e){workshopQueueError=e.Message;}
            }
            if(workshopQueueError.Length>0)ImGui.TextUnformatted(workshopQueueError);
            return false;
        }finally{ImGui.EndPopup();}
    }
}
