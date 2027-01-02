using Dalamud.Bindings.ImGui;
using System.Numerics;
namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private WorkshopGroupedPlan.Plan? splitProposal;
    private SplitRead? splitPreview;
    private RetrievalEntry[]? splitPreviewSource;
    private WorkshopQueueSave? splitPreviewQueue;
    private string splitNotice="";
    private int splitKits=10;
    private bool splitPause;

    private void RefreshWorkshopSplit(WorkshopQueueSave q)
    {
        splitPreview=null;splitProposal=null;splitNotice="";
        splitPreviewSource=q.Items;splitPreviewQueue=q;
        try{
            if(WorkshopPolicy.Next(q)?.WorkshopGroup is {Length:>0})splitPreview=ReadSplitGroup(q,checkPurchases:true,forecast:true);
            else splitProposal=WorkshopGroupedPlan.Build(q,WeeklyItem,splitKits);
        }catch(Exception e){splitNotice=e.Message;}
    }

    private void DrawWorkshopSplitPopup(bool open)
    {
        var q=WorkshopSaved();
        if(open){
            RefreshWorkshopSplit(q);
            ImGui.OpenPopup("Big split batches");
        }
        ImGui.SetNextWindowSizeConstraints(new(350,0),new(610,650));
        if(!ImGui.BeginPopup("Big split batches"))return;
        var width=ImGui.GetFontSize()*28;
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+width);
        try{
            if(!ReferenceEquals(q,splitPreviewQueue) || q.Character!=Player.ContentId){ImGui.CloseCurrentPopup();return;}
            if(ImGui.SmallButton("Close")){ImGui.CloseCurrentPopup();return;}
            ImGui.SameLine();
            bool busy=WorkshopUiBusy || workshopSplit!=null || VentureBusy || q.BatchCheckpoint!=null;
            ImGui.BeginDisabled(busy);
            if(ImGui.SmallButton("Refresh group"))RefreshWorkshopSplit(q);
            if(splitProposal!=null){
                ImGui.SetNextItemWidth(110);
                if(ImGui.InputInt("Submarines per group",ref splitKits)){
                    splitKits=Math.Clamp(splitKits,1,50);
                    RefreshWorkshopSplit(q);
                }
            }
            ImGui.EndDisabled();
            if(q.SplitPause is {} pause && (q.BatchCheckpoint==null || pause.Deferred))
            {
                DrawPausedSplit(q,pause,true);
                if(splitNotice.Length!=0)ImGui.TextWrapped(splitNotice);
                return;
            }
            if(q.BatchCheckpoint is {} saved && (saved.SplitRun || saved.SplitPreparation))
            {
                DrawWorkshopRecovery(q,null);
                if(workshopSplit!=null || workshopCycle!=null)ImGui.CloseCurrentPopup();
                else ImGui.TextWrapped(workshopStatus);
                return;
            }
            if(splitProposal is {} plan){
                ImGui.TextWrapped($"{plan.Items.Length} projects · {plan.Groups.Length} groups · one FC per upgrade group");
                ImGui.BeginChild("group-plan",new Vector2(width,ImGui.GetTextLineHeightWithSpacing()*8),true);
                foreach(var group in plan.Groups)
                    ImGui.TextWrapped($"{group.Start+1}–{group.End} · {group.Label} · {group.End-group.Start} projects");
                ImGui.EndChild();
                foreach(string warning in plan.Warnings)ImGui.TextWrapped(warning);
                ImGui.TextWrapped("Apply changes the order only. Existing stock credits remain in this queue. Rebuild older plans if they used parts needed at home.");
                ImGui.BeginDisabled(busy||!ReferenceEquals(splitPreviewSource,q.Items));
                if(ImGui.Button("Apply split to this queue",new Vector2(width,0))){
                    try{
                        if(ReadWorkshopPhase()!=null)throw new InvalidOperationException("Finish the current workshop phase before regrouping.");
                        var fresh=WorkshopGroupedPlan.Build(q,WeeklyItem,splitKits);
                        if(!fresh.Items.SequenceEqual(plan.Items))throw new InvalidOperationException("Projects changed. Refresh the group.");
                        q.Items=fresh.Items;q.SplitThroughGroup="";workshopPinnedCount=0;workshopArtisanBatch=null;
                        ResetWorkshopMaterialPreviews();SaveConfiguration();
                        workshopStatus=$"Split into {fresh.Groups.Length} groups · {fresh.Items.Length} projects";
                        RefreshWorkshopSplit(q);
                    }catch(Exception e){splitNotice=e.Message;}
                }
                ImGui.EndDisabled();
            }else if(splitPreview is {} read){
                string label=read.Window.Remaining[0].WorkshopGroup;
                ImGui.TextWrapped($"{label} · #{q.Completed+1}–{q.Completed+read.Window.GroupLength} of {q.Items.Sum(e=>e.Quantity)}");
                ImGui.BeginDisabled(busy);
                ImGui.SetNextItemWidth(110);
                if(ImGui.InputInt("Extra free slots",ref workshopBatchReserve)){
                    workshopBatchReserve=Math.Clamp(workshopBatchReserve,0,30);workshopChestRefreshDue=DateTimeOffset.UtcNow;RefreshWorkshopSplit(q);
                }
                DrawWorkshopDepositSetting();
                DrawWorkshopQuickSynthesis();
                ImGui.Checkbox("Pause after this group for delivery",ref splitPause);
                ImGui.EndDisabled();
                if(read.Purchases is {} shopping)DrawSplitPurchases(q,shopping,width,busy);
                var wave=read.Wave;
                var planRows=read.All.Plan;
                if(wave!=null){
                    ImGui.TextWrapped($"Next smaller batch · {wave.Materials.Plan.Steps.Sum(s=>s.Crafts):N0} of {planRows.Steps.Sum(s=>s.Crafts):N0} crafts · {wave.Space.Slots}/{wave.Space.Free} slots");
                    if(!wave.Space.Fits)ImGui.TextWrapped("Free more bag space or reduce the extra slots.");
                    else if(read.Forecast is {IsCompletedSuccessfully:true} result && result.Result is int loads)
                        ImGui.TextWrapped($"Estimated crafting loads for {label} · {loads}");
                    else if(read.Forecast is {IsCompleted:false})
                        ImGui.TextDisabled("Estimating crafting loads…");
                }else ImGui.TextWrapped("No Artisan recipes left. Check turn-ins and frames.");
                ImGui.TextWrapped("Automatic Big Split uses ready materials first. When retainer space runs low, it can keep supplies in your bags and reserve room for the next load.");
                if(ImGui.TreeNode($"Group projects ({read.Window.GroupLength})")){
                    foreach(var group in read.Window.Remaining.Take(read.Window.GroupLength).GroupBy(e=>e.ItemId))
                        DrawItemLine(group.Key,$"{group.Count()} × {group.First().Name}");
                    ImGui.TreePop();
                }
                if(planRows.Missing.Length!=0 && ImGui.TreeNode($"Group shortages ({planRows.Missing.Length})")){
                    foreach(var item in planRows.Missing)DrawItemLine(item.ItemId,$"{item.Quantity:N0} × {item.Name}");
                    ImGui.TreePop();
                }
                if(wave!=null && ImGui.TreeNode("Next load · missing materials with buffer")){
                    var missing=WorkshopGatherList.WithBuffer(wave.Materials.Plan,q.MaterialBufferPercent,read.Other).Missing;
                    if(missing.Length==0)ImGui.TextUnformatted("Raw materials covered.");
                    foreach(var item in missing)DrawItemLine(item.ItemId,$"{item.Quantity:N0} × {item.Name}");
                    ImGui.TreePop();
                }
                if(wave!=null && ImGui.TreeNode($"Next Artisan recipes ({wave.Materials.Plan.Steps.Length})")){
                    foreach(var step in wave.Materials.Plan.Steps)DrawItemLine(step.ItemId,$"{step.Crafts:N0} × {step.Name}");
                    ImGui.TreePop();
                }
                void ActionButton(string text,Action action,bool disabled=false){
                    ImGui.BeginDisabled(disabled||busy||!ReferenceEquals(splitPreviewSource,q.Items));
                    if(ImGui.Button(text,new Vector2(width,0))){
                        try{
                            splitNotice="";
                            if(!ReferenceEquals(q,WorkshopSaved()) || !read.Window.Remaining.SequenceEqual(
                                WorkshopBatchPolicy.Window(q,WeeklyItem,ReadWorkshopPhase()).Remaining))
                                throw new InvalidOperationException("Queue changed. Refresh the group.");
                            action();
                        }catch(Exception e){splitNotice=e.Message;}
                    }
                    ImGui.EndDisabled();
                }
                ImGui.Separator();
                ActionButton(q.Completed>0?"Resume Big Split Batches":"Start / resume Big Split",()=>{
                    StartSavedSplit(q);
                    ImGui.CloseCurrentPopup();
                });
                WorkshopInfoHover("Follow a matching active GBR list without restarting it, or gather the remaining shortages. Return to the workshop to craft, store and turn in. Teleport fees may apply. Missing purchases allow gathering ahead.");
                ImGui.Separator();
                if(q.Completed>0 && read.Window.Remaining.Length>0 && q.Items.SelectMany(e=>Enumerable.Repeat(e,e.Quantity))
                    .ElementAt(q.Completed-1).WorkshopGroup!=label)
                    ActionButton("Review delivery of completed groups…",()=>{
                        OpenPreparedDelivery(q.UpgradeBatches,true);
                        ImGui.CloseCurrentPopup();
                    },!CanOpenKitDelivery || spareDraft!=null || kitDraft!=null);
                ImGui.TextUnformatted("Manual controls");
                ActionButton("Start GatherBuddy for next load",()=>{BeginSplitGroup(q,false,true);ImGui.CloseCurrentPopup();});
                WorkshopInfoHover("Gather this load and return inside your own FC workshop. Teleport fees may apply. Manual mode waits there.");
                ActionButton("Withdraw next crafting batch",()=>{
                    if(!SplitStockReady(q,ReadSplitPurchases(q,workshopWithdrawQuality,currentOnly:true),open:true))
                    {ImGui.CloseCurrentPopup();return;}
                    var next=ReadSplitGroup(q).Wave??throw new InvalidOperationException("No crafts left. Refresh the group.");
                    if(!next.Space.Fits || next.Materials.Plan.Missing.Length!=0)
                        throw new InvalidOperationException("Check materials and free space first.");
                    if(!OwnFleetWorkshop() || WorkshopHouse().Length==0 || q.House.Length!=0 && WorkshopHouse()!=q.House)
                        throw new InvalidOperationException("Enter your own FC workshop to withdraw this load.");
                    BeginWorkshopPreparationWithdrawal(true,true,next.Materials);
                    ImGui.CloseCurrentPopup();
                },wave==null);
                ActionButton("Copy next Artisan batch",()=>{
                    var next=ReadSplitGroup(q).Wave??throw new InvalidOperationException("No crafts left. Refresh the group.");
                    ImGui.SetClipboardText(RetainerRetrieval.ExportArtisan("Workshop · "+label,next.Materials.Plan.Steps,
                        skipIfEnough:false,quick:q.QuickSynthesisAll));
                    splitNotice="Copied the exact remaining recipe counts for this load.";
                },wave==null);
                ActionButton("Craft + store one smaller batch",()=>{
                    BeginSplitGroup(q,false);ImGui.CloseCurrentPopup();
                },wave==null);
                ActionButton("Turn in this group + store parts",()=>{
                    var fresh=ReadSplitGroup(q);
                    if(fresh.Wave!=null || fresh.All.Plan.Missing.Any(e=>!q.AutoFrames||!WorkshopFrames.IsFrame(e.ItemId)))
                        throw new InvalidOperationException("Finish the missing materials first.");
                    StartBoundedTurnIn(q,fresh.Window.Remaining,checked(q.Completed+fresh.Window.GroupLength),WorkshopBatchFollowUp.Stop);
                    ImGui.CloseCurrentPopup();
                },wave!=null);
            }
            if(q.BatchCheckpoint!=null)ImGui.TextWrapped("Resume the saved batch from the workshop queue.");
            if(busy)ImGui.TextWrapped(workshopStatus);
            if(splitNotice.Length!=0)ImGui.TextWrapped(splitNotice);
        }finally{ImGui.PopTextWrapPos();ImGui.EndPopup();}
    }
}
