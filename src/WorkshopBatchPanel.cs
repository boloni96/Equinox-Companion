using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private WorkshopArtisanBatch? workshopArtisanBatch;
    private int? workshopBatchThrough;
    private ulong workshopBatchOwner;
    private int workshopBatchStart,workshopBatchReserve=2;
    private string workshopBatchMessage="";
    private bool workshopBatchAutoFrames;
    private WorkshopBatchAdvance? workshopAdvance;
    private WorkshopSpace? workshopQueueSpace;
    private WorkshopCapacityAdvice? workshopAdvice;
    private void ReviewWorkshopCapacity(WorkshopQueueSave q,WorkshopAmounts full,int count,
        ChestStack[] slots,WorkshopBatchPolicy.StockTotals totals)
    {
        try{
            var parts=q.Items.SelectMany(e=>Enumerable.Repeat(e with{Quantity=1},e.Quantity))
                .Skip(q.Completed+(q.PendingCollection!=0?1:0)).Take(count).ToArray();
            bool grouped=parts.FirstOrDefault()?.WorkshopGroup is {Length:>0};
            bool canSplit=grouped;
            if(!grouped && q.Completed==0 && q.BatchCheckpoint==null && q.FrameBases==0){
                try{canSplit=WorkshopGroupedPlan.Build(q,WeeklyItem,splitKits).Groups.Length!=0;}
                catch(InvalidOperationException){canSplit=false;}
            }
            var stock=ReadWorkshopCapacity();
            var costs=WorkshopSplitPolicy.ForSpace(full,q.MaterialBufferPercent);
            var limits=new Dictionary<uint,int>();
            int Size(uint id){
                if(!limits.TryGetValue(id,out var value))limits[id]=value=OrganizerStackLimit(id);
                return value;
            }
            workshopAdvice=WorkshopCapacityPolicy.Recommend(stock,full,
                MeasureWorkshopSpace(costs,slots,totals,q,count,Size),parts,Size,
                config.WorkshopDepositParts,grouped,canSplit,q.MaterialBufferPercent);
        }catch(Exception e){
            workshopAdvice=new("Capacity · refresh storage",e.Message);
        }
    }

    private string workshopSpaceIssue="",workshopFrameSources="";
    private int workshopSuggestedCount,workshopPinnedCount;
    private bool workshopOpenBatch;
    private bool WorkshopBatchPinned=>workshopPinnedCount>0 && workshopBatchOwner==Player.ContentId &&
        workshopBatchStart==WorkshopSaved().Completed;
    private int WorkshopNextCount=>!WorkshopBatchPinned?workshopSuggestedCount:
        workshopQueueSpace is {Fits:true}?workshopPinnedCount:Math.Min(workshopPinnedCount,workshopSuggestedCount);

    private static void CheckWorkshopBags(ChestStack[] slots)
    {
        if(slots.Length!=140 || slots.Any(s=>s.Container>3) ||
            slots.DistinctBy(s=>(s.Container,s.Slot)).Count()!=140)
            throw new InvalidOperationException("Wait for all four inventory bags.");
    }

    private WorkshopSpace MeasureWorkshopSpace(WorkshopAmounts amounts,ChestStack[] slots,WorkshopBatchPolicy.StockTotals stock,
        WorkshopQueueSave q,int count,Func<uint,int> size)=>
        WorkshopBatchPolicy.SpaceIndexed(amounts,slots,stock,size,
            config.WorkshopDepositParts && q.FrameBases==0?1:count,workshopBatchReserve);

    // Called on the existing materials refresh, never on each draw. The
    // full estimate spans every stage. Only the suggested batch stops at
    // a stage boundary so originals are available before modified parts.
    private void PreviewWorkshopSpace(WorkshopQueueSave q,int count,WorkshopAmounts full,WorkshopPhase? phase,
        Dictionary<uint,int> bags,Dictionary<uint,int> hq,WorkshopBulkStock[] stock,WorkshopBatchPolicy.StockTotals totals)
    {
        workshopAdvice=null;workshopQueueSpace=null;workshopSpaceIssue=workshopFrameSources="";workshopSuggestedCount=0;
        if(count==0)return;
        try
        {
            var slots=FrameBags();
            CheckWorkshopBags(slots);
            var frames=full.Plan.Rows.Where(r=>WorkshopFrames.IsFrame(r.ItemId)).ToArray();
            workshopFrameSources=string.Join("\n",frames.Select(r=>{
                int Stored(bool chest)=>stock.Where(s=>s.Item==r.ItemId && s.Chest==chest).Sum(s=>s.Quantity);
                return $"{r.Name} · need {r.Required} · bags {r.Bags} · retainers {Stored(false)} · FC chest {Stored(true)} · missing {r.Missing}";
            }));
            workshopQueueSpace=MeasureWorkshopSpace(full,slots,totals,q,count,id=>OrganizerStackLimit(id));
            if(!WorkshopUiBusy)ReviewWorkshopCapacity(q,full,count,slots,totals);
            if(workshopQueueSpace.Fits || WorkshopUiBusy)return;
            var b=FitWorkshopBatch(q,phase,int.MaxValue,slots,bags,hq,totals);
            if(b.Space.Fits)workshopSuggestedCount=b.Count;
            else workshopSpaceIssue=b.Space.Crystal!=""?b.Space.Crystal:
                $"Free {b.Space.Slots-b.Space.Free} more slots for the first project, or lower the reserve.";
        }
        catch(Exception e){workshopSpaceIssue=e.Message;}
    }

    private WorkshopArtisanBatch ReadWorkshopBatch(int max,bool cycleReview=false)
    {
        if(!Player.IsLoaded || retrievalCatalog==null)throw new InvalidOperationException("Wait for your character and the recipe list.");
        if(!cycleReview && WorkshopUiBusy || VentureBusy)throw new InvalidOperationException("Finish the active workshop or transfer first.");
        var q=WorkshopSaved();
        var phase=ReadWorkshopPhase();
        RefreshRetrievalStock();
        var slots=FrameBags();
        CheckWorkshopBags(slots);
        var hq=new Dictionary<uint,int>();
        var bags=RetrievalBagTotals(hq);
        var stock=retrievalStock.Select(s=>new WorkshopBulkStock(s.Item,s.Quantity,s.Hq,false))
            .Concat(WorkshopRecordedChest(0,requireReady:true).Select(s=>new WorkshopBulkStock(s.Item,s.Quantity,s.Hq,true))).ToArray();
        return FitWorkshopBatch(q,phase,max,slots,bags,hq,new WorkshopBatchPolicy.StockTotals(stock));
    }

    private WorkshopArtisanBatch FitWorkshopBatch(WorkshopQueueSave q,WorkshopPhase? phase,int max,ChestStack[] slots,
        Dictionary<uint,int> bags,Dictionary<uint,int> hq,WorkshopBatchPolicy.StockTotals stock)
    {
        var window=WorkshopBatchPolicy.Window(q,WeeklyItem,phase);
        var supplies=WorkshopLivePolicy.Supplies(window.Remaining,Math.Min(max,window.Length),retrievalCatalog!.Projects,phase);
        var recipes=RetrievalRecipes();
        var sizes=new Dictionary<uint,int>();
        int Size(uint id)
        {
            if(!sizes.TryGetValue(id,out int size))sizes[id]=size=OrganizerStackLimit(id);
            return size;
        }
        WorkshopAmounts Prepare(int n)=>WorkshopBatchPolicy.PrepareIndexed(supplies.Take(n).SelectMany(x=>x),
            workshopWithdrawQuality,bags,hq,stock,recipes,retrievalStockComplete);
        WorkshopSpace Space(WorkshopAmounts a,int n)=>MeasureWorkshopSpace(a,slots,stock,q,n,Size);
        return WorkshopBatchPolicy.Fit(window,max,Prepare,Space);
    }

    private void SelectWorkshopBatch(WorkshopArtisanBatch batch)
    {
        workshopArtisanBatch=batch;
        workshopBatchOwner=Player.ContentId;
        workshopBatchStart=WorkshopSaved().Completed;
        workshopBatchAutoFrames=WorkshopSaved().AutoFrames;
    }

    private void PlanWorkshopBatch(int maximum=int.MaxValue)
    {
        workshopArtisanBatch=null;
        workshopBatchMessage="";
        try
        {
            if(workshopBatchOwner!=Player.ContentId || workshopBatchStart!=WorkshopSaved().Completed)workshopPinnedCount=0;
            if(workshopPinnedCount>0)maximum=Math.Min(maximum,workshopPinnedCount);
            var batch=ReadWorkshopBatch(maximum);
            if(workshopPinnedCount>0 && batch.Count!=workshopPinnedCount)
                throw new InvalidOperationException("The selected batch no longer fits. Replan to change its size.");
            SelectWorkshopBatch(batch);
        }
        catch(Exception ex){workshopBatchMessage=ex.Message;}
    }

    private void RunWorkshopBatch(string action)
    {
        try
        {
            if(WorkshopSaved().BatchCheckpoint!=null)
                throw new InvalidOperationException("Resume the saved batch or forget it before starting a new one.");
            if(workshopArtisanBatch is not {} selected || Player.ContentId!=workshopBatchOwner ||
                WorkshopSaved().Completed!=workshopBatchStart || WorkshopSaved().AutoFrames!=workshopBatchAutoFrames)
                throw new InvalidOperationException("Character, queue or frame settings changed. Refresh the batch.");
            if(action=="auto" && WorkshopResumePolicy.CanRecoverAll(WorkshopSaved()) &&
                ArtisanInstalled() && ReadArtisan().List)
                throw new InvalidOperationException("Artisan already has a list. Use Resume all batches to reconnect to this queue.");
            if(ActiveSynthesis() || ArtisanInstalled() && ReadArtisan().Task!=ArtisanTask.None)
                throw new InvalidOperationException("Wait for Artisan to finish or pause the list before changing materials.");
            var b=ReadWorkshopBatch(selected.Count);
            if(!b.Window.Remaining.SequenceEqual(selected.Window.Remaining) || b.Count!=selected.Count || !b.Space.Fits)
                throw new InvalidOperationException("Projects or bag capacity changed. Refresh the batch.");
            workshopArtisanBatch=b;
            var a=b.Materials;
            switch(action)
            {
                case "auto":
                    if(WorkshopArtisanAvailable())WorkshopStartArtisan(WorkshopSaved(),userStart:true);
                    BeginWorkshopCycle(b);
                    workshopBatchMessage=workshopStatus;
                    return;
                case "withdraw":
                    BeginWorkshopPreparationWithdrawal(true,true,a);
                    workshopPinnedCount=b.Count;
                    workshopBatchMessage=workshopStatus;
                    return;
                case "copy":
                    if(a.Plan.Steps.Length==0)throw new InvalidOperationException("No recipes left to craft for this batch.");
                    bool skip=workshopArtisanSkipsStock;
                    var steps=skip?CraftingPreparation.ArtisanTargets(a.Plan):a.Plan.Steps;
                    string name=$"Workshop {workshopBatchStart+1}–{workshopBatchStart+b.Count} · {b.Window.Label}";
                    ImGui.SetClipboardText(RetainerRetrieval.ExportArtisan(name,steps,skipIfEnough:skip,quick:WorkshopSaved().QuickSynthesisAll));
                    workshopPinnedCount=b.Count;
                    workshopBatchMessage=$"Copied {steps.Length} recipes for {b.Count} projects. "+
                        (skip?"Use stock skipping up to the list amount. Withdraw allocated items first.":"Use exact counts with stock skipping off.");
                    break;
                case "turn":
                case "next":
                    if(!b.Ready(workshopBatchAutoFrames))
                        throw new InvalidOperationException("Some turn-ins are missing. Refresh after crafting or gathering.");
                    if(a.Plan.Withdraw.Length!=0 && !config.WorkshopWithdrawAndDeliver && !workshopBatchAutoFrames)
                        throw new InvalidOperationException("Withdraw this batch or enable Withdraw + turn in first.");
                    if(action=="next" && (!config.WorkshopDepositParts || b.Count>=b.Window.GroupLength))
                        throw new InvalidOperationException("Enable finished part storage and check the remaining queue first.");
                    StartBoundedTurnIn(WorkshopSaved(),b.Window.Remaining,checked(workshopBatchStart+b.Count),
                        action=="next"?WorkshopBatchFollowUp.Withdraw:WorkshopBatchFollowUp.Stop,a);
                    workshopBatchMessage=workshopStatus;
                    break;
            }
        }
        catch(Exception ex){workshopBatchMessage=workshopStatus=ex.Message;}
    }

    private void AdvanceWorkshopBatch(WorkshopQueueSave q,bool atBell=false)
    {
        // Close the old run before taking a new bag/stock snapshot. A manual
        // stop, failed deposit or changed queue can never reach the withdrawal.
        var advance=workshopAdvance;
        var coverage=workshopCycle?.FrameCoverage;
        bool repeat=workshopCycle is {Stage:BatchStage.TurnIn,FollowUp:WorkshopBatchFollowUp.Artisan};
        bool complete=WorkshopPolicy.Next(q)==null;
        StopWorkshop(complete?"Queue complete.":"Batch complete · plan the next Artisan batch in Materials.");
        ResetWorkshopMaterialPreviews();
        if(TryContinueWorkshopSplit(q,repeat,advance,coverage,atBell))return;
        if(advance==null || complete)return;
        workshopView=2;
        try
        {
            var batch=ReadWorkshopBatch(int.MaxValue);
            if(!advance.Matches(WorkshopSaved(),Player.ContentId,Player.CurrentWorld.RowId,workshopWithdrawQuality,
                config.WorkshopDepositParts,batch.Window))
                throw new InvalidOperationException("Queue or settings changed. Review the next batch.");
            SelectWorkshopBatch(batch);
            if(!batch.Space.Fits)
                throw new InvalidOperationException(batch.Space.Crystal!=""?batch.Space.Crystal:
                    $"Free {batch.Space.Slots-batch.Space.Free} more slots for the next project.");
            if(atBell)RecordTravelPrompt("Workshop bags after entrusting",new{batch.Space.Free,batch.Space.ReserveSlots,batch.Count});
            if(repeat)BeginWorkshopCycle(batch,atBell,coverage);
            else RunWorkshopBatch("withdraw");
        }
        catch(Exception ex){workshopStatus="Batch complete · "+ex.Message;}
    }

    private static string WorkshopSpaceDetails(WorkshopSpace s)=>
        $"Withdraw {s.WithdrawSlots} · Missing {s.MissingSlots} · Crafts {s.CraftSlots} · Finished {s.FinishedSlots} · Reserve {s.ReserveSlots}";

    private void DrawWorkshopSpace()
    {
        if(workshopQueueSpace is {} s)
        {
            if(workshopAdvice is {} advice){
                ImGui.TextUnformatted(advice.Label+"  (?)");
                WorkshopInfoHover(advice.Detail);
            }else{
                ImGui.TextUnformatted($"Bags · {s.Free} free · ~{s.Slots} needed  (?)");
                WorkshopInfoHover(WorkshopSpaceDetails(s)+(s.Crystal==""?"":"\n"+s.Crystal));
            }
            if(workshopFrameSources!="" && ImGui.TreeNode("Frame stock")){
                ImGui.TextWrapped(workshopFrameSources);
                ImGui.TreePop();
            }
        }
        if(workshopSpaceIssue!="")ImGui.TextWrapped(workshopSpaceIssue);
    }

    private void DrawWorkshopQuickSynthesis()
    {
        var queue=WorkshopSaved();
        bool quick=queue.QuickSynthesisAll;
        if(ImGui.Checkbox("Quick synthesis all",ref quick)){
            queue.QuickSynthesisAll=quick;
            SaveConfiguration();
        }
        if(ImGui.IsItemHovered())ImGui.SetTooltip("For this queue's new Artisan lists and top-ups. Recipes without quick synthesis use normal crafting.");
        if(quick && workshopWithdrawQuality==2)ImGui.TextWrapped("Quick synthesis cannot guarantee HQ. Choose Both or supply HQ sets first.");
    }

    private void DrawWorkshopBatchButton()
    {
        ImGui.BeginDisabled(WorkshopUiBusy || VentureBusy);
        bool pinned=WorkshopBatchPinned;
        var width=Math.Max(1,(ImGui.GetContentRegionAvail().X-ImGui.GetStyle().ItemSpacing.X)*.4f);
        if(ImGui.Button("Plan Next Batch",new Vector2(width,0)) || workshopOpenBatch)
        {
            workshopOpenBatch=false;
            PlanWorkshopBatch();
            ImGui.OpenPopup("Artisan batches");
        }
        if(pinned&&ImGui.IsItemHovered())ImGui.SetTooltip($"Current Artisan batch · {workshopPinnedCount} projects");
        ImGui.SameLine();
        bool open=ImGui.Button("Plan Next Big Split Batch",new Vector2(-1,0));
        ImGui.EndDisabled();
        DrawWorkshopSplitPopup(open);
        ImGui.SetNextWindowSizeConstraints(new(335,0),new(600,620));
        if(!ImGui.BeginPopup("Artisan batches"))return;
        bool busy=WorkshopUiBusy || VentureBusy;
        if(workshopBatchOwner!=Player.ContentId)workshopArtisanBatch=null;
        if(ImGui.SmallButton("Close"))ImGui.CloseCurrentPopup();
        ImGui.SameLine();
        ImGui.BeginDisabled(busy);
        if(ImGui.SmallButton("Refresh batch"))PlanWorkshopBatch();
        if(pinned){
            ImGui.SameLine();
            if(ImGui.SmallButton("Replan")){workshopPinnedCount=0;PlanWorkshopBatch();}
            if(ImGui.IsItemHovered())ImGui.SetTooltip("Recalculate the largest batch. This can change the project count.");
        }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(100);
        if(ImGui.InputInt("Extra free slots",ref workshopBatchReserve))
        {
            workshopBatchReserve=Math.Clamp(workshopBatchReserve,0,30);
            PrepareWorkshopMaterials();
            PlanWorkshopBatch();
        }
        if(DrawWorkshopDepositSetting()){PrepareWorkshopMaterials();PlanWorkshopBatch();}
        DrawWorkshopQuickSynthesis();
        ImGui.EndDisabled();
        if(workshopArtisanBatch is {} b)
        {
            var q=WorkshopSaved();
            var window=b.Window;
            var plan=b.Materials.Plan;
            var space=b.Space;
            var groupLength=window.GroupLength;
            int Count(WorkshopChapter c)=>window.Stages.Take(groupLength).Count(x=>x==c);
            if(window.Stages.Take(groupLength).Any(x=>x!=WorkshopChapter.Other))
                ImGui.TextWrapped($"Remaining · {Count(WorkshopChapter.Registration)} new sub parts · {Count(WorkshopChapter.Originals)} normal · {Count(WorkshopChapter.Modified)} modified");
            ImGui.Separator();
            ImGui.TextUnformatted(window.Label);
            ImGui.TextWrapped($"Projects {workshopBatchStart+1}–{workshopBatchStart+b.Count} · {b.Count} of {window.Length} in this stage");
            foreach(var row in window.Remaining.Take(b.Count).GroupBy(p=>p.ItemId))
                DrawItemLine(row.Key,$"{row.Count()} × {row.First().Name}");
            ImGui.TextWrapped($"Est. {space.Slots} slots incl. reserve · {space.Free} free · {plan.Steps.Sum(s=>(long)s.Crafts):N0} missing crafts");
            WorkshopInfoHover(WorkshopSpaceDetails(space));
            if(!space.Fits)ImGui.TextWrapped(space.Crystal!=""?space.Crystal:
                $"Free {space.Slots-space.Free} more bag slots for one project, or reduce the reserve.");
            if(!retrievalStockComplete)ImGui.TextWrapped("Incomplete retainer records. Refresh stock to avoid extra crafts.");
            if(b.Frames>0)ImGui.TextWrapped($"{b.Frames} frames missing · "+(q.AutoFrames?
                "Automatic frames checks originals before modified parts.":"Enable Automatic frames or provide the frames first."));
            if(plan.Missing.Length>0 && ImGui.TreeNode($"Missing materials ({plan.Missing.Length})"))
            {
                foreach(var item in plan.Missing)DrawItemLine(item.ItemId,$"{item.Quantity:N0} × {item.Name}");
                ImGui.TreePop();
            }
            if(plan.Steps.Length>0 && ImGui.TreeNode($"Artisan recipes ({plan.Steps.Length})"))
            {
                foreach(var s in plan.Steps)DrawItemLine(s.ItemId,$"{s.Crafts:N0} × {s.Name} → {s.Crafts*s.Yield:N0}");
                ImGui.TreePop();
            }
            ImGui.BeginDisabled(busy || !space.Fits || q.Completed!=workshopBatchStart);
            ImGui.BeginDisabled(!config.WorkshopDepositParts || !config.EnableWorkshop || !ArtisanInstalled());
            if(ImGui.Button("Run batches with Artisan",new Vector2(-1,0)))RunWorkshopBatch("auto");
            ImGui.EndDisabled();
            if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))ImGui.SetTooltip(
                "Enable Artisan, workshop automation and finished part storage. Runs the remaining queue.\n"+
                "Withdraw, start an exact Artisan list, recheck NQ/HQ sets, turn in, store parts and return spare materials if enabled.\n"+
                "Artisan removes completed crafts and deletes empty automatic lists. Teleport fees may apply.");
            ImGui.Separator();
            ImGui.Checkbox("Artisan skips owned stock",ref workshopArtisanSkipsStock);
            if(ImGui.Button("Withdraw batch",new Vector2(-1,0)))RunWorkshopBatch("withdraw");
            ImGui.BeginDisabled(plan.Steps.Length==0);
            if(ImGui.Button("Copy Artisan batch",new Vector2(-1,0)))RunWorkshopBatch("copy");
            ImGui.EndDisabled();
            if(ImGui.Button($"Turn in this batch ({b.Count})",new Vector2(-1,0)))RunWorkshopBatch("turn");
            if(b.Count<groupLength)
            {
                ImGui.BeginDisabled(!config.WorkshopDepositParts);
                if(ImGui.Button("Turn in + store + withdraw next",new Vector2(-1,0)))RunWorkshopBatch("next");
                ImGui.EndDisabled();
                if(ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))ImGui.SetTooltip(config.WorkshopDepositParts?
                    "Store finished parts, keep required frame bases and withdraw one more batch. Copy its Artisan list after withdrawal.":
                    "Enable Entrust finished parts to FC chest above to use this action.");
            }
            ImGui.EndDisabled();
            WorkshopInfoHover("Manual batches wait for you to start Artisan. Automatic frames runs during turn-in for modified parts.");
        }
        if(busy)ImGui.TextWrapped(workshopStatus);
        else if(workshopBatchMessage!="")ImGui.TextWrapped(workshopBatchMessage);
        ImGui.EndPopup();
    }
}
