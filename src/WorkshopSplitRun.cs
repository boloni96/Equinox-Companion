namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // A group owns the queue schedule, never the count of collected parts.
    // The count advances only on a real collection in the workshop.
    private sealed class SplitWorkshopRun(WorkshopQueueSave queue,ulong company,uint world,bool automatic)
    {
        internal readonly WorkshopQueueSave Queue=queue;
        internal readonly ulong Company=company;
        internal readonly uint World=world;
        internal readonly bool Automatic=automatic;
        internal RetrievalEntry[] Source=queue.Items;
        internal int Done=queue.Completed;
        internal string Group=WorkshopPolicy.Next(queue)?.WorkshopGroup??"";
        internal bool Gathering,Preparing,Waiting,StopAfter,Returning,Gathered;
        internal int Waves,WaveLimit=int.MaxValue,TurnLimit=int.MaxValue;
        internal long PriorCrafts=long.MaxValue;
        internal DateTimeOffset Ready;
        internal Dictionary<uint,int> Coverage=[];
        internal bool Matches(WorkshopQueueSave current,ulong owner,ulong fc,uint home)=>
            ReferenceEquals(Queue,current) && ReferenceEquals(Source,current.Items) &&
            current.Character==owner && Done==current.Completed && (Company==0 || fc==Company) && World==home &&
            WorkshopPolicy.Next(current)?.WorkshopGroup==Group;
    }
    private SplitWorkshopRun? workshopSplit;
    private sealed record SplitRead(WorkshopWindow Window,WorkshopAmounts All,WorkshopArtisanBatch? Wave);
    private SplitRead ReadSplitGroup(WorkshopQueueSave q,int maxCrafts=int.MaxValue)
    {
        if(retrievalCatalog==null || !Player.IsLoaded || Player.ContentId!=q.Character)
            throw new InvalidOperationException("Wait for the original crafter and recipe catalogue.");
        var phase=ReadWorkshopPhase();
        var window=WorkshopBatchPolicy.Window(q,WeeklyItem,phase);
        if(string.IsNullOrEmpty(window.Remaining[0].WorkshopGroup))
            throw new InvalidOperationException("This project has no split group. Review the remaining queue.");
        var supplies=WorkshopLivePolicy.Supplies(window.Remaining,window.GroupLength,retrievalCatalog.Projects,phase);
        RefreshRetrievalStock();
        var slots=WorkshopReturnBags();
        var stock=new WorkshopBatchPolicy.StockTotals(ReadWorkshopMaterialStock(false).Stock);
        var hq=new Dictionary<uint,int>();
        var bags=RetrievalBagTotals(hq);
        var recipes=RetrievalRecipes();
        var all=WorkshopBatchPolicy.PrepareIndexed(supplies.SelectMany(s=>s),workshopWithdrawQuality,
            bags,hq,stock,recipes,retrievalStockComplete);
        if(all.Plan.Steps.Length==0)return new(window,all,null);
        var wave=WorkshopSplitPolicy.Fit(window,all,recipes,bags,a=>
            MeasureWorkshopSpace(a,slots,stock,q,1,id=>OrganizerStackLimit(id)),maxCrafts,q.MaterialBufferPercent);
        return new(window,all,wave);
    }

    private void StartSavedSplit(WorkshopQueueSave q)
    {
        BeginSplitGroup(q,true);
        if(workshopSplit is {} run)run.StopAfter=splitPause;
    }

    private void BeginSplitGroup(WorkshopQueueSave q,bool automatic,bool gatherOnly=false)
    {
        if(workshopSplit!=null || WorkshopUiBusy || q.BatchCheckpoint!=null || !ReferenceEquals(q,WorkshopSaved()) ||
            !WorkshopQueueBook.CanSwitch(q) || ActiveSynthesis() || GatherBuddyLoaded() && AutoGatherEnabled() || VentureBusy)
            throw new InvalidOperationException("Finish the current task or resume your saved batch first.");
        if(!config.EnableWorkshop || !config.EnableRetriever || FrameCompany()==0)
            throw new InvalidOperationException("Enable workshop and Organizer and confirm your FC before starting a split run.");
        if(!gatherOnly && (!config.WorkshopDepositParts ||
            !config.WorkshopEntrustLeftovers || !WorkshopArtisanAvailable()))
            throw new InvalidOperationException("Enable workshop, Organizer, both storage options and Artisan for automatic groups.");
        if(WorkshopResumeBlocker() is {} reason)throw new InvalidOperationException(reason);
        var run=new SplitWorkshopRun(q,FrameCompany(),Player.HomeWorld.RowId,automatic);
        workshopSplit=run;
        try{PlanSplitStage(run,automatic||gatherOnly,gatherOnly);}
        catch{workshopSplit=null;throw;}
    }

    private void PlanSplitStage(SplitWorkshopRun run,bool allowGather,bool gatherOnly=false)
    {
        var q=run.Queue;
        if(!run.Matches(WorkshopSaved(),Player.ContentId,FrameCompany(),Player.CurrentWorld.RowId) ||
            q.BatchCheckpoint!=null || !WorkshopQueueBook.CanSwitch(q))
            throw new InvalidOperationException("Queue, FC or character changed. Reopen the big batch.");
        var read=ReadSplitGroup(q,run.WaveLimit);
        run.Waiting=false;
        if(!run.Automatic && !gatherOnly && read.Wave==null)
            throw new InvalidOperationException("Crafting is complete. Use the group turn-in button.");
        // Gathering and withdrawals must never expand a load just because
        // an inventory stack was merged or an unrelated bag slot opened.
        var batch=read.Wave??ReadWorkshopBatch(run.TurnLimit);
        if(!batch.Space.Fits)throw new InvalidOperationException(WorkshopBatchBlock(batch,q.AutoFrames));
        var plan=batch.Materials.Plan;
        if(read.Wave!=null)run.WaveLimit=plan.Steps.Sum(s=>s.Crafts);
        else run.TurnLimit=batch.Count;
        if(allowGather){
            var can=WorkshopGatherCheck(GatherBuddyLoaded());
            if(WorkshopGatherList.WithBuffer(plan,q.MaterialBufferPercent).Missing.Any(e=>can(e.ItemId))){
                StartSplitGather(plan,$"Workshop · {run.Group} · load {run.Waves+1}",q.MaterialBufferPercent);
                run.Gathering=true;run.Gathered=true;
                workshopStatus="Gathering · "+run.Group;
                return;
            }
        }
        if(gatherOnly){workshopSplit=null;workshopStatus="No gatherable materials missing for this load.";return;}
        var shortfall=plan.Missing.Where(e=>!q.AutoFrames || !WorkshopFrames.IsFrame(e.ItemId)).ToArray();
        if(shortfall.Length!=0)
            throw new InvalidOperationException("Still needed for "+run.Group+" · "+
                string.Join(", ",shortfall.Take(8).Select(e=>$"{e.Quantity:N0} × {e.Name}")));
        run.Preparing=read.Wave!=null;
        if(run.Preparing){
            long remaining=read.All.Plan.Steps.Sum(s=>(long)s.Crafts);
            if(remaining>=run.PriorCrafts)throw new InvalidOperationException("Crafted stock did not increase. Check stored turn-ins before resuming.");
            run.PriorCrafts=remaining;
            run.Waves++;
        }
        SelectWorkshopBatch(batch);
        BeginWorkshopCycle(batch,frameCoverage:run.Coverage);
        RememberWorkshopBatch();
    }

    private WorkshopArtisanBatch CheckSplitWave(WorkshopCycle cycle)
    {
        var group=ReadSplitGroup(cycle.Queue,workshopSplit?.WaveLimit??int.MaxValue);
        if(group.Wave is not {} wave || !wave.Window.Remaining.SequenceEqual(cycle.Remaining))
            throw new InvalidOperationException("The group stock or projects changed. Refresh before continuing.");
        return wave;
    }

    private void StoreSplitWave(WorkshopCycle cycle)
    {
        var run=workshopSplit!;
        if(!WorkshopBatchPolicy.OutputsPresent(cycle.Outputs,RetrievalBagTotals()))
            throw new InvalidOperationException("Missing Artisan outputs. Verify the group before resuming.");
        run.Returning=true;
        cycle.Stage=BatchStage.Review;
        cycle.Queue.BatchCheckpoint=null;
        SaveConfiguration();
        FinishWorkshopBatch(cycle.Queue);
    }

    private bool TryContinueWorkshopSplit(WorkshopQueueSave q,bool repeat,WorkshopBatchAdvance? advance,
        Dictionary<uint,int>? coverage,bool atBell)
    {
        if(workshopSplit is not {} run || !ReferenceEquals(run.Queue,q))return false;
        run.WaveLimit=run.TurnLimit=int.MaxValue;
        run.Gathered=false;
        if(run.Returning){
            run.Returning=false;
            if(!run.Automatic){workshopSplit=null;return true;}
            run.Waiting=true;run.Ready=DateTimeOffset.UtcNow.AddSeconds(2);
            workshopStatus="Stored smaller batch · checking the next recipes";
            return true;
        }
        if(!repeat || advance==null || WorkshopPolicy.Next(q)==null){workshopSplit=null;return true;}
        try{
            var next=WorkshopBatchPolicy.Window(q,WeeklyItem,ReadWorkshopPhase());
            if(!advance.Matches(q,Player.ContentId,Player.CurrentWorld.RowId,workshopWithdrawQuality,config.WorkshopDepositParts,next))
                throw new InvalidOperationException("Queue or settings changed. Review the next group.");
            string label=next.Remaining[0].WorkshopGroup;
            if(label!=run.Group && run.StopAfter){
                workshopSplit=null;
                workshopStatus=run.Group+" completed · paused for optional delivery";
                return true;
            }
            if(label!=run.Group){run.PriorCrafts=long.MaxValue;run.Waves=0;run.Gathered=false;}
            run.Group=label;run.Source=q.Items;run.Done=q.Completed;
            run.Preparing=false;run.Coverage=coverage??[];
            run.Waiting=true;run.Ready=DateTimeOffset.UtcNow.AddSeconds(2);
            workshopStatus="Checking the next group · "+label;
        }catch(Exception e){workshopStatus=e.Message;workshopSplit=null;}
        return true;
    }

    private void TickSplitWorkshop(DateTimeOffset now)
    {
        if(workshopSplit is not {} run || workshopCycle!=null || workshopJourney!=null)return;
        try{
            if(run.Gathering){
                if(!SplitGatherReady())return;
                run.Gathering=false;
                run.Waiting=true;run.Ready=now.AddSeconds(2);
            }
            if(!run.Waiting){workshopSplit=null;return;}
            if(now>run.Ready.AddMinutes(3))throw new InvalidOperationException("Check inventory, travel and storage, then resume.");
            if(now<run.Ready || StorageOperationsPending() || !FleetBagsLoaded() || VentureBusy ||
                WorkflowTravelActive() || assignedLogin!=null || fleetRun!=null || VisibleFollowAddon("RetainerList"))return;
            if(run.Gathered){
                if(!run.Matches(WorkshopSaved(),Player.ContentId,FrameCompany(),Player.CurrentWorld.RowId) ||
                    !config.EnableWorkshop || !config.EnableRetriever)
                    throw new InvalidOperationException("Check the original FC, queue and crafter before returning.");
                if(WorkshopHouse().Length==0){
                    BeginWorkshopJourney(run.Queue,0,splitReturn:true);
                    return;
                }
                if(!OwnFleetWorkshop() || run.Queue.House.Length!=0 && WorkshopHouse()!=run.Queue.House)
                    throw new InvalidOperationException("Check the original FC workshop before continuing.");
                if(!run.Automatic){
                    workshopSplit=null;
                    ResetWorkshopMaterialPreviews();
                    workshopStatus="Gathered · inside your FC workshop · ready for the next manual step";
                    return;
                }
            }
            PlanSplitStage(run,!run.Gathered);
        }catch(Exception ex){
            if(run.Gathering)try{StopSplitGather();}catch(Exception cleanup){Log.Warning("Split gathering cleanup · "+cleanup.Message);}
            workshopSplit=null;workshopStatus="Split batch paused · "+ex.Message;
        }
    }
}
