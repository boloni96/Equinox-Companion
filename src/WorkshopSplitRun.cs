namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // A group owns the queue schedule, never the count of collected parts.
    // The count advances only on a real collection in the workshop.
    private sealed class SplitWorkshopRun(WorkshopQueueSave queue,ulong company,uint world,bool automatic)
    {
        internal readonly WorkshopQueueSave Queue=queue;
        internal readonly SplitMonitor View=new();
        internal SplitGcState Gc=new();
        internal readonly ulong Company=company;
        internal readonly uint World=world;
        internal readonly bool Automatic=automatic;
        internal readonly string Through=queue.SplitThroughGroup;
        internal RetrievalEntry[] Source=queue.Items;
        internal int Done=queue.Completed,Total=queue.Items.Sum(e=>e.Quantity);
        internal string Group=WorkshopPolicy.Next(queue)?.WorkshopGroup??"";
        internal bool Gathering,Preparing,Waiting,StopAfter,Returning,Gathered,ReplanOnReturn;
        internal int Waves,WaveLimit=int.MaxValue,TurnLimit=int.MaxValue;
        internal long PriorCrafts=long.MaxValue;
        internal Task<int?>? LoadForecast;
        internal int? EstimatedLoads;
        internal string LoadLabel=>WorkshopLoadForecast.Label(Waves,EstimatedLoads);
        internal DateTimeOffset Ready;
        internal Dictionary<uint,int> Coverage=[];
        internal WorkshopMaterialFloor[] BeforeGather=[];
        internal Dictionary<uint,int> LoadLimits=[];
        internal WorkshopBatchCheckpoint? Deferred;
        internal WorkshopSplitPause? Resuming;
        internal int AheadLoads;
        internal long AheadRemaining=long.MaxValue;
        internal bool Ahead,AwaitingPurchases,CurrentGroupOnly;
        internal int KeptInBags;
        internal string PurchaseNote="";
        internal DateTimeOffset RecheckAt;
        internal Dictionary<uint,long> ExpectedStock=[];
        internal bool Matches(WorkshopQueueSave current,ulong owner,ulong fc,uint home)=>
            ReferenceEquals(Queue,current) && ReferenceEquals(Source,current.Items) &&
            current.Character==owner && Through==current.SplitThroughGroup && Done==current.Completed && (Company==0 || fc==Company) && World==home &&
            WorkshopPolicy.Next(current)?.WorkshopGroup==Group;
    }
    private SplitWorkshopRun? workshopSplit;
    private sealed record SplitRead(WorkshopWindow Window,WorkshopAmounts All,WorkshopArtisanBatch? Wave,Dictionary<uint,uint>? Other,WorkshopSplitPurchases? Purchases,WorkshopAmounts Selected,
        Task<int?>? Forecast=null);
    private SplitRead ReadSplitGroup(WorkshopQueueSave q,int maxCrafts=int.MaxValue,bool checkPurchases=false,
        bool currentOnly=false,bool automatic=false,bool suppliedOnly=false,bool forecast=false)
    {
        if(retrievalCatalog==null || !Player.IsLoaded || Player.ContentId!=q.Character)
            throw new InvalidOperationException("Wait for the original crafter and recipe catalogue.");
        var phase=ReadWorkshopPhase();
        var window=WorkshopBatchPolicy.Window(q,WeeklyItem,phase);
        if(string.IsNullOrEmpty(window.Remaining[0].WorkshopGroup))
            throw new InvalidOperationException("This project has no split group. Review the remaining queue.");
        var length=window.GroupLength;
        var scope=checkPurchases?WorkshopSplitScope.Run(window.Remaining,currentOnly?window.Remaining[0].WorkshopGroup:q.SplitThroughGroup):null;
        var supplies=WorkshopLivePolicy.Supplies(window.Remaining,scope?.Parts.Length??length,retrievalCatalog.Projects,phase);
        RefreshRetrievalStock();
        var slots=WorkshopReturnBags();
        var stock=new WorkshopBatchPolicy.StockTotals(ReadWorkshopMaterialStock(false).Stock);
        var hq=new Dictionary<uint,int>();
        var bags=RetrievalBagTotals(hq);
        var recipes=RetrievalRecipes();
        var all=WorkshopBatchPolicy.PrepareIndexed(supplies.Take(length).SelectMany(s=>s),workshopWithdrawQuality,
            bags,hq,stock,recipes,retrievalStockComplete);
        var full=all;
        WorkshopSplitPurchases? purchases=null;
        if(scope!=null)
        {
            // Only the current group's purchases can hold up its crafts.
            // Gather ahead across the run using a single shared stock count.
            var current=WorkshopSplitScope.Run(window.Remaining,window.Remaining[0].WorkshopGroup);
            purchases=ProjectSplitPurchases(q,current,workshopWithdrawQuality,all);
            if(automatic && purchases.BlockingTypes>0 && length<supplies.Length)
                full=WorkshopBatchPolicy.PrepareIndexed(supplies.SelectMany(s=>s),workshopWithdrawQuality,
                    bags,hq,stock,recipes,retrievalStockComplete);
        }
        var other=config.KeepEnabledGatherLists && GatherRuntime() is {} runtime?
            GatherListStart.PrimaryOrders(SplitGatherManager(runtime)):null;
        if(all.Plan.Steps.Length==0 || automatic && purchases is {BlockingTypes:>0})
            return new(window,all,null,other,purchases,full);
        var wave=WorkshopSplitPolicy.Fit(window,all,recipes,bags,a=>
            MeasureWorkshopSpace(a,slots,stock,q,1,id=>OrganizerStackLimit(id)),maxCrafts,q.MaterialBufferPercent,other,suppliedOnly);
        // The full recipe tree here is for this group only. Selected may
        // also include later groups that are eligible for gathering ahead.
        var estimate=forecast?WorkshopLoadForecast.Start(all,wave,recipes,bags,slots,stock,
            OrganizerStackLimit,workshopBatchReserve,q.MaterialBufferPercent,other,workshopWithdrawQuality):null;
        return new(window,all,wave,other,purchases,full,estimate);
    }

    private string SplitProgress(SplitWorkshopRun split)
    {
        string phase=split.Gc.Active?"Grand Company · restocking":
            splitGatherStorage!=null?"Storing gathered materials":
            split.AwaitingPurchases?"Waiting for materials":
            split.Gathering && split.Ahead?$"Gathering ahead · load {split.AheadLoads}":
            split.Gathering?$"Gathering load {split.Waves+1}":
            workshopJourney!=null?"Returning to workshop":split.Returning?"Storing crafted materials":
            split.Waiting?"Rechecking stock":workshopReturn!=null?"Storing materials":
            workshopCycle?.Stage==BatchStage.TurnIn?"Turning in":
            workshopCycle?.Stage==BatchStage.Storage?"Withdrawing":split.Preparing?split.LoadLabel:"Workshop";
        return split.Group+" · "+phase+(split.Through.Length==0?"":" · through "+split.Through);
    }

    private void StopSplitRun()
    {
        if(workshopSplit is not {} split)return;
        if(Reconnecting(split.Queue))CancelRoutineReconnect(split.Queue);
        if(workshopRejoin?.Guard.Queue==split.Queue)workshopRejoin=null;
        try{RememberStoppedSplit(split);}
        catch(Exception e){Log.Warning("Could not save the paused Big Split load · "+e.Message);}
        try{
            StopSplitGcVisit(split);
            if(split.Gathering)StopSplitGather();
            if(splitGatherStorage!=null)CancelSplitGatherStorage("Big Split stopped.");
            if(workshopCycle is {} cycle && cycle.Stage is not (BatchStage.TurnIn or BatchStage.Crafting) &&
                cycle.Recovery==null && !split.Returning)RememberWorkshopBatch();
            if(workshopCycle!=null || workshopJourney is {SplitReturn:true})StopWorkshop("Split batches stopped. Queue preserved.");
            else workshopStatus="Split batches stopped. Queue preserved.";
        }
        catch(Exception ex){workshopStatus=ex.Message;}
        finally{workshopSplit=null;}
    }

    private void StartSavedSplit(WorkshopQueueSave q)
    {
        var saved=q.SplitPause;
        try{BeginSplitGroup(q,saved?.Automatic??true,saved?.Automatic==false,saved,followRunning:true);}
        catch(Exception ex)
        {
            NoteWorkshopResumeFailure(q,q.BatchCheckpoint,ex.Message,"Big Split");
            throw;
        }
    }

    private void BeginSplitGroup(WorkshopQueueSave q,bool automatic,bool gatherOnly=false,WorkshopSplitPause? resume=null,
        bool followRunning=false)
    {
        bool running=GatherBuddyLoaded() && AutoGatherEnabled();
        if(workshopSplit!=null || WorkshopUiBusy || !ReferenceEquals(q.SplitPause,resume) ||
            q.BatchCheckpoint!=null && resume?.Deferred!=true || !ReferenceEquals(q,WorkshopSaved()) ||
            !WorkshopQueueBook.CanSwitch(q) || ActiveSynthesis() || running && !followRunning || VentureBusy)
            throw new InvalidOperationException("Finish the current task or resume your saved batch first.");
        if(!config.EnableWorkshop || !config.EnableRetriever || FrameCompany()==0)
            throw new InvalidOperationException("Enable workshop and Organizer and confirm your FC before starting a split run.");
        if(!gatherOnly && (!config.WorkshopDepositParts ||
            !config.WorkshopEntrustLeftovers || !WorkshopArtisanAvailable()))
            throw new InvalidOperationException("Enable workshop, Organizer, both storage options and Artisan for automatic groups.");
        if(WorkshopResumeBlocker() is {} reason)throw new InvalidOperationException(reason);
        var run=new SplitWorkshopRun(q,FrameCompany(),Player.HomeWorld.RowId,automatic){StopAfter=automatic && splitPause};
        if(followRunning && (running || ResumeActiveWorkshopList(resume))){
            FollowSplitGather(run,resume,running);
            return;
        }
        if(resume!=null)RestoreStoppedSplit(run,resume);
        if(followRunning && automatic && !gatherOnly)
        {
            if(!run.Matches(WorkshopSaved(),Player.ContentId,FrameCompany(),Player.CurrentWorld.RowId))
                throw new InvalidOperationException("Check the original crafter, FC and home world before resuming.");
            var state=WorkshopStartArtisan(q,userStart:true);
            if(state.List || state.Repeat)
                throw new InvalidOperationException("Finish the current Artisan task before starting a new Big Split.");
        }
        workshopSplit=run;
        try{PlanSplitStage(run,automatic||gatherOnly,gatherOnly);}
        catch{workshopSplit=null;throw;}
        if(resume!=null && workshopSplit!=null){
            run.Resuming=null;
            if(ReferenceEquals(q.SplitPause,resume))q.SplitPause=null;
            SaveConfiguration();
        }
    }

    private void PlanSplitStage(SplitWorkshopRun run,bool allowGather,bool gatherOnly=false)
    {
        var q=run.Queue;
        if(!run.Matches(WorkshopSaved(),Player.ContentId,FrameCompany(),Player.CurrentWorld.RowId) ||
            !ReferenceEquals(q.BatchCheckpoint,run.Deferred) || !WorkshopQueueBook.CanSwitch(q))
            throw new InvalidOperationException("Queue, FC or character changed. Reopen the big batch.");
        if(!FleetBagsLoaded() || StorageOperationsPending())
            throw new InvalidOperationException("Wait for inventory and storage transfers to settle.");
        var read=ReadSplitGroup(q,run.WaveLimit,checkPurchases:true,currentOnly:!run.Automatic || run.StopAfter || run.CurrentGroupOnly,automatic:run.Automatic);
        run.View.Observe(run,read);
        if(run.Automatic)
        {
            if(HandleSplitPurchases(run,read,out var supplied))return;
            if(supplied!=null)
            {
                read=read with{Wave=supplied};
                allowGather=false;
            }
        }
        if(!run.Automatic && !SplitStockReady(q,read.Purchases!,open:!run.Waiting))
        {
            // The saved queue owns all progress. No list or withdrawal has
            // been started, so the next Run can recheck it from scratch.
            workshopSplit=null;
            return;
        }
        run.Waiting=false;
        if(!run.Automatic && !gatherOnly && read.Wave==null)
            throw new InvalidOperationException("Crafting is complete. Use the group turn-in button.");
        // Gathering and withdrawals must never expand a load just because
        // an inventory stack was merged or an unrelated bag slot opened.
        var batch=read.Wave??ReadWorkshopBatch(q.FrameBases>0?Math.Min(q.FrameBases,run.TurnLimit):run.TurnLimit);
        if(!batch.Space.Fits)throw new InvalidOperationException(WorkshopBatchBlock(batch,q.AutoFrames));
        var plan=batch.Materials.Plan;
        run.View.Load=plan;
        if(read.Wave!=null)run.WaveLimit=plan.Steps.Sum(s=>s.Crafts);
        else run.TurnLimit=batch.Count;
        if(allowGather){
            var can=WorkshopGatherCheck(GatherBuddyLoaded());
            var request=WorkshopGatherList.WithBuffer(plan,q.MaterialBufferPercent,read.Other).Missing.Where(e=>can(e.ItemId)).ToArray();
            if(request.Length>0){
                // Capture only this order's raw materials before GBR fills
                // the bags. Preserve all pre-existing stock and other lists.
                if(run.Automatic)CaptureSplitGather(run,request,read.Other);
                StartSplitGather(plan,$"Workshop · {run.Group} · load {run.Waves+1}",q.MaterialBufferPercent);
                run.Gathering=true;run.Gathered=true;
                workshopStatus="Gathering · "+run.Group;
                return;
            }
        }
        if(gatherOnly && run.Resuming!=null){
            run.Waiting=run.Gathered=true;run.Ready=DateTimeOffset.UtcNow.AddSeconds(1);
            workshopStatus="Gathering covered · returning to the workshop";
            return;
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
            run.EstimatedLoads=null;
            run.LoadForecast=null;
        }
        SelectWorkshopBatch(batch);
        BeginWorkshopCycle(batch,frameCoverage:run.Coverage);
        RememberWorkshopBatch();
    }

    private WorkshopArtisanBatch CheckSplitWave(WorkshopCycle cycle)
    {
        bool recovering=cycle.Recovery is {Stage:"Crafting",SplitPreparation:true};
        var group=ReadSplitGroup(cycle.Queue,workshopSplit?.WaveLimit??int.MaxValue,suppliedOnly:recovering,forecast:true);
        if(group.Wave is not {} wave || !wave.Window.Remaining.SequenceEqual(cycle.Remaining))
            throw new InvalidOperationException("The group stock or projects changed. Refresh before continuing.");
        if(workshopSplit is {} run)
        {
            if(recovering && wave.Materials.Plan.Missing.Length==0)
                run.WaveLimit=Math.Min(run.WaveLimit,wave.Materials.Plan.Steps.Sum(s=>s.Crafts));
            // Use the actual list after withdrawals or recovery. An earlier
            // preview may have fit more crafts than this particular load.
            cycle.LaterCrafts=WorkshopLoadForecast.LaterCrafts(group.All.Plan.Steps,wave.Materials.Plan.Steps);
            run.LoadForecast=group.Forecast;
            run.EstimatedLoads=null;
            UpdateLoadForecast(run);
        }
        return wave;
    }

    private void StoreSplitWave(WorkshopCycle cycle)
    {
        var run=workshopSplit!;
        if(cycle.Recovery is not {SplitReturning:true} &&
            !WorkshopBatchPolicy.OutputsPresent(cycle.Outputs,RetrievalBagTotals()))
            throw new InvalidOperationException("Missing Artisan outputs. Verify the group before resuming.");
        run.Returning=true;
        cycle.Stage=BatchStage.Review;
        FinishWorkshopBatch(cycle.Queue);
    }

    private bool TryContinueWorkshopSplit(WorkshopQueueSave q,bool repeat,WorkshopBatchAdvance? advance,
        Dictionary<uint,int>? coverage,bool atBell)
    {
        if(workshopSplit is not {} run || !ReferenceEquals(run.Queue,q))return false;
        run.WaveLimit=run.TurnLimit=int.MaxValue;
        run.LoadForecast=null;
        run.EstimatedLoads=null;
        run.Gathered=false;
        run.BeforeGather=[];
        run.LoadLimits.Clear();
        if(run.Returning){
            run.Returning=false;
            if(!run.Automatic){workshopSplit=null;return true;}
            run.Waiting=true;run.Ready=DateTimeOffset.UtcNow.AddSeconds(2);
            workshopStatus=run.KeptInBags>0
                ? $"Kept {run.KeptInBags:N0} materials in bags · checking the next recipes"
                : "Stored smaller batch · checking the next recipes";
            run.KeptInBags=0;
            return true;
        }
        if(!repeat || advance==null || WorkshopPolicy.Next(q)==null){workshopSplit=null;return true;}
        try{
            var next=WorkshopBatchPolicy.Window(q,WeeklyItem,ReadWorkshopPhase());
            if(!advance.Matches(q,Player.ContentId,Player.CurrentWorld.RowId,workshopWithdrawQuality,config.WorkshopDepositParts,next))
                throw new InvalidOperationException("Queue or settings changed. Review the next group.");
            string label=next.Remaining[0].WorkshopGroup;
            // Storage and pending receipts have finished. Consume the range
            // once, leaving every subsequent project queued in place.
            if(WorkshopSplitScope.Reached(run.Group,label,run.Through))
            {
                workshopSplit=null;
                q.SplitThroughGroup="";
                splitShopping=null;
                SaveConfiguration();
                workshopStatus=run.Group+" stored · range complete · next "+label;
                return true;
            }
            if(label!=run.Group && run.StopAfter){
                workshopSplit=null;
                workshopStatus=run.Group+" completed · paused for optional delivery";
                return true;
            }
            if(label!=run.Group)
            {
                run.PriorCrafts=long.MaxValue;
                run.Waves=run.AheadLoads=0;
                run.CurrentGroupOnly=false;
                run.AheadRemaining=long.MaxValue;
                run.Gathered=false;
                run.Gc.Note=run.Gc.StoredGroup="";
            }
            run.Group=label;run.Source=q.Items;run.Done=q.Completed;
            run.Preparing=false;run.Coverage=coverage??[];
            run.Waiting=true;run.Ready=DateTimeOffset.UtcNow.AddSeconds(2);
            workshopStatus="Checking the next group · "+label;
        }catch(Exception e){workshopStatus=e.Message;workshopSplit=null;}
        return true;
    }

    private static void UpdateLoadForecast(SplitWorkshopRun run)
    {
        if(run.LoadForecast is not {IsCompleted:true} job)return;
        run.LoadForecast=null;
        if(!run.Preparing || !job.IsCompletedSuccessfully)return;
        run.EstimatedLoads=WorkshopLoadForecast.Total(run.Waves,job.Result);
        // Keep the estimate with this load for the next normal save. Never
        // schedule a save, a hand-in or a replan because a forecast finished.
        if(run.Queue.BatchCheckpoint is {SplitPreparation:true} saved &&
            saved.SplitWaves==run.Waves && saved.Remaining.FirstOrDefault()?.WorkshopGroup==run.Group)
            saved.SplitEstimatedLoads=run.EstimatedLoads;
    }

    private void TickSplitWorkshop(DateTimeOffset now)
    {
        if(workshopSplit is not {} run)return;
        UpdateLoadForecast(run);
        if(workshopCycle!=null || workshopJourney!=null)return;
        try{
            if(TickSplitGcVisit(run,now))return;
            if(splitGatherStorage!=null){
                if(TickSplitGatherStorage(run,now))SplitGatherStored(run,now);
                return;
            }
            if(run.AwaitingPurchases){
                if(now<run.RecheckAt || !Player.IsLoaded || Player.ContentId!=run.Queue.Character || WorkshopResumeBlocker()!=null ||
                    assignedLogin!=null || fleetRun!=null || !FleetBagsLoaded() || StorageOperationsPending())return;
                run.RecheckAt=now.AddSeconds(30);
                if(!run.Matches(WorkshopSaved(),Player.ContentId,FrameCompany(),Player.CurrentWorld.RowId))
                    throw new InvalidOperationException("Check the original queue and crafter before continuing.");
                run.Ready=now;
            }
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
            if(run.Gathered && run.Ahead){
                StoreSplitGatheredLoad(run);
                return;
            }
            // A pre-bookmark list did not save its craft window. Recompute
            // from live stock once inside, allowing a new load only if needed.
            bool replan=run.ReplanOnReturn;
            run.ReplanOnReturn=false;
            PlanSplitStage(run,!run.Gathered || replan);
        }catch(Exception ex){
            try{RememberStoppedSplit(run);}catch(Exception e){Log.Debug(e,"Could not save the split load");}
            if(run.Gc.Active)StopSplitGcVisit(run);
            if(run.Gathering)try{StopSplitGather();}catch(Exception cleanup){Log.Warning("Split gathering cleanup · "+cleanup.Message);}
            if(splitGatherStorage!=null)CancelSplitGatherStorage(ex.Message);
            workshopSplit=null;workshopStatus="Split batch paused · "+ex.Message;
        }
    }
}
