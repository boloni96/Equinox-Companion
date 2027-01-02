using Dalamud.Game.ClientState.Conditions;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private enum BatchStage { Travel, Review, Storage, Crafting, TurnIn }
    private sealed class WorkshopCycle(WorkshopQueueSave queue,int start,int end,RetrievalEntry[] remaining,
        uint world,ulong company,int quality)
    {
        internal readonly WorkshopQueueSave Queue=queue;
        internal readonly ulong Character=queue.Character,Company=company;
        internal readonly uint World=world;
        internal readonly int Start=start,End=end,Quality=quality;
        internal int Count=>End-Start;
        internal readonly bool Automatic=queue.AutoFrames;
        internal readonly RetrievalEntry[] Remaining=remaining;
        internal WorkshopLiveView? LiveView;
        internal RetrievalEntry[] Outputs=[];
        internal uint[] RecipeIds=[];
        internal int[] Counts=[];
        internal WorkshopBatchCheckpoint? Recovery;
        internal WorkshopMaterialFloor[] MaterialFloors=[];
        internal Dictionary<uint,int> FrameCoverage=[];
        internal WorkshopBatchFollowUp FollowUp=WorkshopBatchFollowUp.Artisan;
        internal BatchStage Stage;
        internal int ListId,Lists,Withdrawals;
        internal int? LaterCrafts;
        internal bool ReusedBell,UserPaused;
        internal int LastPosition;
        internal object? Created;
        internal long LastCrafts=long.MaxValue;
        internal DateTimeOffset Until,ReadyAt;
        internal void Review(DateTimeOffset now)
        {
            Stage=BatchStage.Review;
            Until=now.AddSeconds(45);
            ReadyAt=now.AddSeconds(1);
        }
    }
    private WorkshopCycle? workshopCycle;

    private void BeginWorkshopCycle(WorkshopArtisanBatch b,bool atBell=false,Dictionary<uint,int>? frameCoverage=null)
    {
        var q=WorkshopSaved();
        if(q.BatchCheckpoint!=null)
            throw new InvalidOperationException("Resume the saved batch or forget it before starting a new one.");
        if(!config.EnableWorkshop || !config.EnableRetriever || !config.WorkshopDepositParts)
            throw new InvalidOperationException("Enable workshop automation and Entrust finished parts to FC chest first.");
        if(!WorkshopArtisanAvailable())throw new InvalidOperationException("Update or enable Artisan to run batches.");
        var state=ReadArtisan();
        if(Player.CurrentWorld.RowId!=Player.HomeWorld.RowId)
            throw new InvalidOperationException("Return to your home world to run workshop batches.");
        if(artisanPause!=null)
            throw new InvalidOperationException("Waiting for Companion to return control of Artisan to the original character.");
        if(state.List)
            throw new InvalidOperationException(WorkshopResumePolicy.CanRecoverAll(q)?
                "Artisan already has a list. Use Resume all batches to reconnect to this queue.":
                "Finish the active Artisan list before starting another batch.");
        if(state.Repeat || state.StopRequested || ArtisanRead("IsBusy") || ActiveSynthesis())
            throw new InvalidOperationException("Wait for Artisan to finish its current task or stop request.");
        if(WorkshopUiBusy || FrameConflict())
            throw new InvalidOperationException("Finish the other running routine before starting workshop batches.");
        if(WorkshopBatchPolicy.NextAction(b,q.AutoFrames)==WorkshopBatchAction.Blocked)
            throw new InvalidOperationException(WorkshopBatchBlock(b,q.AutoFrames));
        var cycle=new WorkshopCycle(q,q.Completed,checked(q.Completed+b.Count),b.Window.Remaining,
            Player.CurrentWorld.RowId,FrameCompany(),workshopWithdrawQuality)
            {ReusedBell=atBell,FrameCoverage=frameCoverage??[]};
        if(workshopSplit is {} split && ReferenceEquals(q,split.Queue))
            cycle.MaterialFloors=split.BeforeGather;
        TrackWorkshopMaterials(cycle,b.Materials,false);
        if(WorkshopHouse().Length==0)
        {
            cycle.Stage=BatchStage.Travel;
            BeginWorkshopJourney(q,b.Count);
        }
        else
        {
            if(!OwnFleetWorkshop())throw new InvalidOperationException("Return to your own FC workshop.");
            cycle.Review(DateTimeOffset.UtcNow);
            workshopStatus="Checking materials for the next Artisan list";
        }
        workshopPinnedCount=b.Count;
        config.WorkshopBatchTracked=true;
        workshopCycle=cycle;
        // A just-verified open bell is still ours. Start the withdrawal from
        // this fresh plan before the normal review closes retainer windows.
        if(atBell && cycle.Stage==BatchStage.Review && b.Materials.Plan.Withdraw.Length>0)
        {
            try{WithdrawWorkshopCycle(cycle,b.Materials);}
            catch(Exception ex){StopWorkshop(ex.Message);}
        }
    }

    private void WithdrawWorkshopCycle(WorkshopCycle cycle,WorkshopAmounts materials)
    {
        if(++cycle.Withdrawals>4)
            throw new InvalidOperationException("Material requests did not settle. Check recorded stock.");
        cycle.Stage=BatchStage.Storage;
        BeginWorkshopPreparationWithdrawal(true,true,materials);
        if(workshopCycle==cycle && !workshopWithdrawOnly)
            throw new InvalidOperationException("No withdrawal started. Check stock and crystal space.");
        cycle.Recovery=null;
    }

    private static string WorkshopBatchBlock(WorkshopArtisanBatch b,bool frames)
    {
        if(!b.Space.Fits)return b.Space.Crystal!=""?b.Space.Crystal:
            $"Free {b.Space.Slots-b.Space.Free} slots or replan a smaller batch.";
        var shortfall=b.Materials.Plan.Missing.Where(x=>!frames || b.Window.Current!=WorkshopChapter.Modified ||
            !WorkshopFrames.IsFrame(x.ItemId)).ToArray();
        return "Missing · "+string.Join(", ",shortfall.Select(e=>$"{e.Quantity:N0} × {e.Name}"));
    }

    private void TickWorkshopCycle(WorkshopCycle cycle,DateTimeOffset now)
    {
        var q=cycle.Queue;
        // The shared handoff owns the pause and can log into other characters.
        // Keep the original list and queue, never mistake a logout for completion.
        if(cycle.Stage==BatchStage.Crafting && (ArtisanWorkActive || artisanPause!=null ||
            assignedLogin!=null || WorkflowTravelActive() || Conditions[ConditionFlag.BetweenAreas] ||
            Conditions[ConditionFlag.BetweenAreas51] || Conditions[ConditionFlag.LoggingOut]))
        {
            cycle.ReadyAt=default;
            workshopStatus="Artisan batch on hold · waiting for the original character";
            return;
        }
        if(!Player.IsLoaded || cycle.Character!=Player.ContentId || !ReferenceEquals(q,WorkshopSaved()) ||
            cycle.World!=Player.CurrentWorld.RowId || cycle.World!=Player.HomeWorld.RowId ||
            q.Completed!=cycle.Start || q.AutoFrames!=cycle.Automatic || workshopWithdrawQuality!=cycle.Quality ||
            !config.EnableWorkshop || !config.EnableRetriever || !config.WorkshopDepositParts ||
            !WorkshopQueueBook.CanSwitch(q) || cycle.Company!=0 && cycle.Company!=FrameCompany() ||
            FrameConflict() || Conditions[ConditionFlag.InCombat] || Conditions[ConditionFlag.BoundByDuty])
            throw new InvalidOperationException("Workshop, queue, settings or active routine changed. Review this batch.");
        if(!ArtisanInstalled())throw new InvalidOperationException("Artisan unavailable. Review the current batch.");
        var state=ReadArtisan();
        if(state.Repeat || state.StopRequested || artisanPause!=null)
            throw new InvalidOperationException("Another task or pause took control of Artisan.");
        if(cycle.Stage==BatchStage.Crafting)
        {
            if(!SameWorkshopArtisanList(cycle.ListId) && (state.List || !WorkshopArtisanEmpty(cycle.Created)))
                throw new InvalidOperationException("Artisan list changed. Check the current batch.");
            if(state.List)
            {
                cycle.ReadyAt=default;
                cycle.UserPaused=state.Paused;
                cycle.LastPosition=Math.Max(cycle.LastPosition,WorkshopListPosition(cycle.ListId));
                workshopStatus=state.Paused?"Artisan paused · resume this list in Artisan or stop batches":
                    $"Artisan list {cycle.ListId} · projects {cycle.Start+1}–{cycle.End}";
                return;
            }
            if(cycle.ReadyAt==default)
            {
                cycle.ReadyAt=now.AddSeconds(2);
                cycle.Until=now.AddSeconds(45);
            }
        }
        else if(state.List)throw new InvalidOperationException("Another Artisan list started.");
        if(now>=cycle.Until)throw new InvalidOperationException("Waiting for inventory or crafting to settle timed out. Check Artisan.");
        if(now<cycle.ReadyAt || ActiveSynthesis() || Conditions[ConditionFlag.Crafting] || ArtisanRead("IsBusy") ||
            StorageOperationsPending() || !FleetBagsLoaded())return;
        if(cycle.Stage==BatchStage.Crafting)
        {
            // A user cancellation, a skipped recipe and a finished list can all
            // look idle. Do not start a replacement list just because it stopped.
            if(!WorkshopArtisanEmpty(cycle.Created) &&
                !WorkshopBatchPolicy.OutputsPresent(cycle.Outputs,RetrievalBagTotals()))
                throw new InvalidOperationException("Artisan stopped with unfinished outputs. Check the list and resume the batch.");
            cycle.ListId=0;
            cycle.Created=null;
            if(workshopSplit is {Preparing:true} && OwnFleetWorkshop()){
                StoreSplitWave(cycle);
                return;
            }
            if(WorkshopHouse().Length==0)
            {
                BeginWorkshopJourney(q,cycle.Count);
                cycle.Stage=BatchStage.Travel;
                return;
            }
            cycle.Review(now);
            workshopStatus="Crafts received · checking complete NQ and HQ sets";
            return;
        }
        if(!OwnFleetWorkshop() || workshopSplit!=null && (WorkshopHouse().Length==0 || q.House.Length!=0 && q.House!=WorkshopHouse()))
            throw new InvalidOperationException("Return to your original FC workshop to continue the batch.");
        if(cycle.Withdrawals>0 || cycle.ReusedBell)
        {
            if(VisibleFollowAddon("FreeCompanyChest")){CloseSellerAddon("FreeCompanyChest");return;}
            if(VisibleFollowAddon("RetainerList")){CloseSellerAddon("RetainerList");return;}
        }
        if(Conditions[ConditionFlag.OccupiedSummoningBell] || VisibleFollowAddon("FreeCompanyChest") ||
            VisibleFollowAddon("Request") || VisibleFollowAddon("SelectYesno"))return;
        bool preparing=workshopSplit is {Preparing:true};
        if(preparing && cycle.Lists>0 && cycle.Outputs.Length>0 && cycle.ListId==0){
            StoreSplitWave(cycle);
            return;
        }
        var b=preparing?CheckSplitWave(cycle):ReadWorkshopBatch(cycle.Count,cycleReview:true);
        if(DeferSplitForPurchases(cycle,b))return;
        if(b.Count!=cycle.Count || !b.Window.Remaining.SequenceEqual(cycle.Remaining))
            throw new InvalidOperationException("Projects or free space changed. Replan the batch.");
        SelectWorkshopBatch(b);
        var plan=b.Materials.Plan;
        var action=WorkshopBatchPolicy.NextAction(b,cycle.Automatic);
        TrackWorkshopMaterials(cycle,b.Materials,action==WorkshopBatchAction.TurnIn);
        switch(action)
        {
            case WorkshopBatchAction.Blocked:
                throw new InvalidOperationException(WorkshopBatchBlock(b,cycle.Automatic));
            case WorkshopBatchAction.Withdraw:
                WithdrawWorkshopCycle(cycle,b.Materials);
                return;
            case WorkshopBatchAction.Craft:
                long crafts=plan.Steps.Sum(s=>(long)s.Crafts);
                if(cycle.Lists>=3 || crafts>=cycle.LastCrafts)
                    throw new InvalidOperationException("The remaining quality sets need review. "+string.Join(" ",b.Materials.Notes));
                string label=WorkshopResumePolicy.Label(q.Name,cycle.Start,cycle.End,cycle.Lists);
                cycle.Outputs=b.Materials.Outputs;
                cycle.RecipeIds=plan.Steps.Select(s=>s.RecipeId).ToArray();
                cycle.Counts=plan.Steps.Select(s=>s.Crafts).ToArray();
                cycle.ListId=StartWorkshopArtisanList(label,plan.Steps,q.QuickSynthesisAll,out cycle.Created);
                cycle.Recovery=null;
                cycle.Lists++;cycle.LastPosition=0;cycle.UserPaused=false;
                cycle.LastCrafts=crafts;
                cycle.Stage=BatchStage.Crafting;
                cycle.ReadyAt=default;
                if(preparing)RememberWorkshopBatch();
                workshopStatus=$"Started {label} · {crafts:N0} crafts";
                RecordTravelPrompt("Workshop Artisan list",new{cycle.ListId,label,crafts});
                return;
            case WorkshopBatchAction.TurnIn:
                cycle.Stage=BatchStage.TurnIn;
                workshopAdvance=b.Count<b.Window.Remaining.Length?new(q,b,cycle.World,cycle.Quality):null;
                StartWorkshop(true,batchCount:b.Count);
                cycle.Recovery=null;
                return;
        }
    }
}
