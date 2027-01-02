using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Stay in the finished batch until the last deposit and both quality
    // passes are confirmed. Save per-quality receipts, never slot commands.
    private sealed class WorkshopReturn(WorkshopCycle cycle,HashSet<uint> excluded,DateTimeOffset now)
    {
        internal readonly WorkshopCycle Cycle=cycle;
        internal readonly HashSet<uint> Excluded=excluded;
        internal readonly WorkshopStationExit Exit=new();
        internal DateTimeOffset Until=now.AddMinutes(3),Next;
        internal bool Opened,CheckedCapacity,AllowCarry;
        internal int Pass,Stored,Left,Attempts;
        internal RetrieverPort? Port;
        internal Dictionary<uint,int> Requested=[];
        internal readonly Dictionary<uint,int> Confirmed=[];
        internal WorkshopBatchCheckpoint? Saved;
        internal WorkshopMaterialFloor[] BeforePass=[];
        internal int PassReceipts;
        internal readonly WorkshopReceiptRecheck Receipt=new();
    }

    private WorkshopReturn? workshopReturn;

    private ChestStack[] WorkshopReturnBags()
    {
        var bags=FrameBags();
        CheckWorkshopBags(bags);
        return bags;
    }

    private void TrackWorkshopMaterials(WorkshopCycle cycle,WorkshopAmounts materials,bool turnIn)
    {
        if(config.WorkshopEntrustLeftovers)
            cycle.MaterialFloors=WorkshopMaterialReturn.Reserve(cycle.MaterialFloors,WorkshopReturnBags(),materials,turnIn);
    }

    private bool WorkshopBatchStored(WorkshopQueueSave q)=>workshopCycle is {} cycle &&
        ReferenceEquals(q,cycle.Queue) && WorkshopQueueBook.CanSwitch(q) &&
        (cycle.Stage==BatchStage.TurnIn && q.Completed==cycle.End ||
            workshopSplit is {Returning:true} split && ReferenceEquals(split.Queue,q) &&
            cycle.Stage==BatchStage.Review && q.Completed==cycle.Start && cycle.Remaining.Length>0 &&
            q.Items==split.Source);

    private void FinishWorkshopBatch(WorkshopQueueSave q)
    {
        if(workshopSplit is {Returning:true} && (!config.WorkshopEntrustLeftovers ||
            workshopCycle is not {MaterialFloors.Length:>0,Outputs.Length:>0,FollowUp:WorkshopBatchFollowUp.Artisan}))
            throw new InvalidOperationException("Unable to verify storage for this split load. Check the crafted outputs before resuming.");
        if(workshopCycle is not {} cycle || !config.WorkshopEntrustLeftovers ||
            cycle.FollowUp==WorkshopBatchFollowUp.Stop || cycle.MaterialFloors.Length==0)
        {
            AdvanceWorkshopBatch(q);
            return;
        }
        if(!WorkshopBatchStored(q))throw new InvalidOperationException("Verify the last part before returning materials.");
        var excluded=Enumerable.Range(1,40).Select(i=>WeeklyItem((ushort)i)).ToHashSet();
        excluded.Add(SubmarineKits.Credit);
        excluded.UnionWith(q.Items.Select(e=>e.ItemId));
        var job=new WorkshopReturn(cycle,excluded,DateTimeOffset.UtcNow);
        if(workshopSplit is {Returning:true}){
            job.AllowCarry=workshopSplit.Automatic && cycle.Recovery is not {SplitReturning:true} &&
                q.BatchCheckpoint is not {SplitReturning:true};
            RememberWorkshopBatch();
            if(q.BatchCheckpoint is not {SplitReturning:true} saved)
                throw new InvalidOperationException("Could not save the workshop storage record. Check this load.");
            job.Saved=saved;
            foreach(var (id,n) in WorkshopMaterialReturn.ResumeDeposits(saved,WorkshopReturnBags()))
                job.Confirmed.Add(id,n);
            // From here on, only verified deposits can complete this load.
            cycle.Recovery=null;
        }
        workshopReturn=job;
        workshopStatus="Checking unused materials after storing the batch";
        if(workshopSplit is not {Returning:true})RememberWorkshopBatch();
    }

    private void SaveWorkshopDeposits(WorkshopReturn job)
    {
        if(job.Saved is not {} saved || job.Port==null || job.Port!=organizePort ||
            !ReferenceEquals(job.Cycle.Queue.BatchCheckpoint,saved) || organizerEntrusted.Count==0)return;
        int count=organizerEntrusted.Values.Sum();
        if(count==job.PassReceipts)return;
        saved.SplitDeposited=WorkshopMaterialReturn.Receipts(job.BeforePass,job.Pass==1,job.Requested,organizerEntrusted);
        job.PassReceipts=count;
        SaveConfiguration();
    }

    private void CancelWorkshopReturn(string reason)
    {
        var job=workshopReturn;
        if(job==null)return;
        try{SaveWorkshopDeposits(job);}
        catch(Exception e){Log.Warning("Check the interrupted workshop deposit · "+e.Message);}
        workshopReturn=null;
        if(job.Port!=null && job.Port==organizePort && organizeRunning)StopOrganize(reason);
        if((job.Opened || job.Attempts>0) && Player.IsLoaded && Player.ContentId==job.Cycle.Character &&
            VisibleFollowAddon("RetainerList"))
            CloseSellerAddon("RetainerList");
    }

    // Rebuild the next step against all live slots. Keeping a wave is useful
    // only when the next craft or turn-in still fits, including the user's
    // reserve, its withdrawals, quality splits, crystals and one finished part.
    private bool NextSplitFits(WorkshopCycle cycle)
    {
        if(workshopSplit is not {Automatic:true,Returning:true} run || run.Queue!=cycle.Queue ||
            !run.Matches(WorkshopSaved(),Player.ContentId,FrameCompany(),Player.CurrentWorld.RowId))return false;
        try
        {
            var read=ReadSplitGroup(cycle.Queue);
            if(read.Wave is {} wave)
                return wave.Space.Fits && read.All.Plan.Steps.Sum(s=>(long)s.Crafts)<run.PriorCrafts;
            return ReadWorkshopBatch(cycle.Queue.FrameBases>0?cycle.Queue.FrameBases:int.MaxValue,cycleReview:true).Space.Fits;
        }
        catch(InvalidOperationException){return false;} // retain the normal storage path
    }

    private unsafe void TickWorkshopReturn(WorkshopReturn job,DateTimeOffset now)
    {
        var cycle=job.Cycle;
        var q=cycle.Queue;
        SaveWorkshopDeposits(job);
        if(now>job.Until)throw new InvalidOperationException("Returning batch materials timed out. Check storage before resuming.");
        if(!config.EnableWorkshop || !config.EnableRetriever || !config.WorkshopEntrustLeftovers ||
            !config.WorkshopDepositParts || !Player.IsLoaded || Player.ContentId!=cycle.Character ||
            Player.CurrentWorld.RowId!=cycle.World || Player.HomeWorld.RowId!=cycle.World ||
            Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] ||
            Conditions[ConditionFlag.LoggingOut] || Conditions[ConditionFlag.InCombat] ||
            workshopCycle!=cycle || !WorkshopBatchStored(q) || !ReferenceEquals(q,WorkshopSaved()) ||
            q.AutoFrames!=cycle.Automatic || workshopWithdrawQuality!=cycle.Quality ||
            cycle.Company!=0 && FrameCompany()!=cycle.Company || !OwnFleetWorkshop() || (q.House.Length!=0 || workshopSplit is not {Returning:true}) && WorkshopHouse()!=q.House)
            throw new InvalidOperationException("Workshop or queue changed. Check the finished batch before resuming.");
        if(job.Port!=null && job.Port!=organizePort || organizeRunning && job.Port==null ||
            sellerRun.Running || TraderRunning || gearRouting || armoireRunning || retrievalRun.Running ||
            chestRunning || retainerGilRunning || craftingWithdrawalPending || VentureBusy || fleetRun!=null)
            throw new InvalidOperationException("Another routine took control of storage.");
        if(organizeRunning)
        {
            workshopStatus="Entrusting unused "+(job.Pass==0?"NQ":"HQ")+" materials · "+organizeStatus;
            return;
        }
        if(now<job.Next || !FleetBagsLoaded() || StorageOperationsPending() || HelperInCutscene() ||
            VisibleFollowAddon("Request") || VisibleFollowAddon("SelectYesno"))return;
        if(VisibleFollowAddon("FreeCompanyChest")){CloseSellerAddon("FreeCompanyChest");return;}

        // One bell visit, separate quantity limits. Organizer's confirmed
        // totals are per item, so an NQ move must never reduce an HQ limit.
        if(job.Port!=null)
        {
            if(!organizerFinished || organizerDeferred!=0 || organizePending!=null)
                throw new InvalidOperationException("Check the last retainer transfer. "+organizeStatus);
            if(job.Port.Pause.RestorePending)return;
            if(!VisibleFollowAddon("RetainerList") && AtSummoningBell)
            {
                var active=CurrentRetainerIdentity();
                if(active!=0 && RetrieverActive(active))job.Port.Close(active);
                return;
            }
            var left=WorkshopMaterialReturn.Amounts(cycle.MaterialFloors,WorkshopReturnBags(),job.Pass==1,job.Excluded);
            if(!job.Receipt.Ready(WorkshopMaterialReturn.Confirmed(job.Requested,organizerEntrusted,left),now,
                "Bag totals differ from the confirmed deposits. Check materials before resuming."))
            {
                job.Next=now.AddMilliseconds(250);
                workshopStatus="Rechecking bags against confirmed retainer deposits";
                return;
            }
            if(job.AllowCarry && left.Count>0 &&
                !WorkshopSplitFallbackPolicy.CapacityRemainder(job.Requested,organizerEntrusted,organizeUnmoved,organizerUnassigned))
                job.AllowCarry=false;
            foreach(var (id,quantity) in organizerEntrusted)
                job.Confirmed[id]=checked(job.Confirmed.GetValueOrDefault(id)+quantity);
            job.Stored+=organizerEntrusted.Values.Sum();
            job.Left+=left.Values.Sum();
            job.Port=null;
            job.Pass++;
            job.Until=now.AddSeconds(20);
            job.Next=now.AddMilliseconds(500);
            return;
        }

        var ready=SellerAddon("RetainerList")!=null && AtSummoningBell && RetainerToolsContext();
        if(job.Opened && !ready)
        {
            workshopStatus="Waiting for the same summoning bell after entrusting";
            return;
        }
        var slots=WorkshopReturnBags();
        if(job.Saved is {} saved)
        {
            try
            {
                WorkshopMaterialReturn.ResumeDeposits(saved,slots);
                job.Receipt.Ready(true,now,"");
            }
            catch(InvalidOperationException ex) when(job.Pass>0 && job.Confirmed.Count>0)
            {
                job.Receipt.Ready(false,now,ex.Message);
                job.Next=now.AddMilliseconds(250);
                workshopStatus="Rechecking confirmed NQ and HQ deposits";
                return;
            }
        }
        if(job.AllowCarry && !job.CheckedCapacity && job.Saved is {} checkpoint)
        {
            job.CheckedCapacity=true;
            var normal=WorkshopMaterialReturn.Amounts(cycle.MaterialFloors,slots,false,job.Excluded);
            var high=WorkshopMaterialReturn.Amounts(cycle.MaterialFloors,slots,true,job.Excluded);
            int units=normal.Values.Sum()+high.Values.Sum();
            if(units>0 && SplitRetainers(cycle.Character) is {} storage)
            {
                var fit=SplitFit(storage,normal,high);
                // A partial fit still visits the bell. Organizer fills assigned
                // stacks first and we reconcile the exact remainder below.
                if(fit.CanKeepWhole &&
                    WorkshopMaterialReturn.OutputsAccounted(checkpoint,slots,job.Confirmed,job.Excluded,units) &&
                    NextSplitFits(cycle))
                {
                    job.Left=units;
                    job.Pass=2;
                }
            }
        }
        while(job.Pass<2)
        {
            bool high=job.Pass==1;
            var amounts=WorkshopMaterialReturn.Amounts(cycle.MaterialFloors,slots,high,job.Excluded);
            if(amounts.Count==0){job.Pass++;continue;}
            // A character with assignments enabled but no destinations must
            // keep the stacks. Never silently switch to unrestricted storage.
            if(config.UseRetainerAssignments.Contains(cycle.Character) &&
                !StorageAssignments.HasSelections(config.RetainerAssignments.GetValueOrDefault(cycle.Character)??[],config.RetrievalPresets))
            {
                job.AllowCarry=false;
                job.Left+=amounts.Values.Sum();
                job.Pass++;
                continue;
            }
            if(!ready)
            {
                if(AtSummoningBell || VisibleFollowAddon("RetainerList") || Objects.LocalPlayer is not {} self ||
                    !WorkshopStationClear(job.Exit,now,"Returning batch materials"))return;
                var bell=WorkshopSummoningBell(self.Position);
                workshopStatus="Opening the workshop bell for unused materials";
                if(!ApproachWorkshopTarget(bell,4,now))return;
                if(++job.Attempts>3)throw new InvalidOperationException("Could not open the workshop bell. Resume material storage.");
                HousingInteract(bell);
                job.Next=now.AddSeconds(3);
                return;
            }
            var manager=RetainerManager.Instance();
            if(manager==null || !manager->IsReady)return;
            job.Opened=true;
            if(!ReadSellerRetainers().Any())
            {
                job.AllowCarry=false;
                job.Left+=amounts.Values.Sum();
                job.Pass++;
                continue;
            }
            var quality=high?RetrievalQuality.HqOnly:RetrievalQuality.NqOnly;
            var rule=new StorageRoute(StorageRouting.Bags,StorageAutoRouting.AllRetainers,[],amounts.Keys.ToArray(),
                Quality:quality,Amounts:amounts);
            retrievalError="";
            StartStorageRouting([rule],true,temporarySelection:true);
            if(!organizeRunning || organizePort==null)
                throw new InvalidOperationException(retrievalError.Length>0?retrievalError:"Retainer storage could not start.");
            job.Port=organizePort;
            job.Requested=amounts;
            job.BeforePass=job.Saved?.SplitDeposited??[];
            job.PassReceipts=0;
            job.Until=now.AddMinutes(20);
            return;
        }

        if(workshopSplit is {Returning:true} split)
        {
            if(job.Left==0)
            {
                if(!WorkshopMaterialReturn.OutputsStored(cycle.MaterialFloors,cycle.Outputs,slots,job.Confirmed))
                    throw new InvalidOperationException("Check the crafted batch and storage receipts before resuming.");
            }
            else
            {
                if(!job.AllowCarry || job.Saved is not {} prior ||
                    !WorkshopMaterialReturn.OutputsAccounted(prior,slots,job.Confirmed,job.Excluded,job.Left) ||
                    !NextSplitFits(cycle))
                    throw new InvalidOperationException("Storage did not accept the whole batch. Check assignments and space, then refresh.");
                split.KeptInBags=job.Left;
                split.CurrentGroupOnly=true;
                // Subsequent loads see this as existing bag stock. Its original
                // quantity cannot be swept up by a later deposit request.
            }
        }
        if(job.Stored>0 || job.Left>0)
        {
            var message=$"Workshop · entrusted {job.Stored:N0} unused materials · {slots.Count(s=>s.Item==0)} free bag slots";
            if(job.Left>0)message+=workshopSplit is {Returning:true,KeptInBags:>0}
                ? $" · kept {job.Left:N0} in bags for the next load"
                : $" · {job.Left:N0} still in bags. Check retainer space and assignments.";
            PrintEquinox(message);
        }
        // Re-read all 140 slots and retainer stock in ReadWorkshopBatch.
        // Start the combined NQ/HQ withdrawal on this very list. No second
        // approach or interaction, even when a chest visit follows.
        if(job.Saved!=null){
            if(!ReferenceEquals(q.BatchCheckpoint,job.Saved))
                throw new InvalidOperationException("The workshop storage record changed. Verify the last load.");
            q.BatchCheckpoint=null;
            SaveConfiguration();
        }
        workshopReturn=null;
        try
        {
            AdvanceWorkshopBatch(q,ready);
            if(ready && workshopWithdrawOnly && workshopCombinedStage==1)
                BeginWorkshopRetainerBatch(now);
        }
        finally
        {
            if(ready && !(workshopWithdrawOnly && workshopCombinedStage==2))
                CloseSellerAddon("RetainerList");
        }
    }
}
