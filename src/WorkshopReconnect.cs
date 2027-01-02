using Dalamud.Game.ClientState.Conditions;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private sealed record WorkshopGatherOwner(WorkshopQueueSave Queue,SplitGatherSession Session);
    private sealed record WorkshopPullTargets(RetrievalEntry[] Nq,RetrievalEntry[] Hq);
    private sealed record SpareFrameResume(FrameDemand[] Demand,bool BoundOnly,bool IncludeChest,bool Craft,
        Dictionary<uint,int> Received);
    private sealed class WorkshopRejoin(WorkshopReconnectPolicy guard,DateTimeOffset now)
    {
        internal readonly WorkshopReconnectPolicy Guard=guard;
        internal readonly DateTimeOffset Until=now.AddMinutes(2),Ready=now.AddSeconds(2);
        internal WorkshopBatchCheckpoint? Saved;
        internal WorkshopHomeResume? Home;
        internal SplitWorkshopRun? Split;
        internal SplitGatherSession? Gather;
        internal WorkshopSplitDeposit? StoredLoad;
        internal int Pass,BatchCount;
        internal Dictionary<uint,int>? Receipts;
        internal WorkshopPullTargets? Pulls;
        internal SpareFrameResume? Recycle;
        internal PartStorage? Pickup;
        internal int ReceivedThrough;
        internal bool ReturnToStation,Standalone;
    }
    private WorkshopReconnectPolicy? workshopLogin;
    private WorkshopGatherOwner? workshopGatherOwner;
    private WorkshopPullTargets? workshopPullTargets;
    private WorkshopRejoin? workshopRejoin;

    private void ObserveStandaloneWorkshopGathering(DateTimeOffset now)
    {
        if(workshopGatherOwner is not {} owner || !Player.IsLoaded || Player.ContentId!=owner.Queue.Character ||
            now<owner.Session.NextCheck || gatherStorageTrip?.Owner==Player.ContentId ||
            config.FleetGatherResumeCharacter==Player.ContentId || Conditions[ConditionFlag.LoggingOut] ||
            Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51])return;
        owner.Session.NextCheck=now.AddSeconds(1);
        try
        {
            if(workshopSplit==null && workshopCycle==null && !WorkshopInProgress && GatherBuddyLoaded() &&
                AutoGatherEnabled() && ReferenceEquals(owner.Queue,WorkshopSaved()))return;
        }
        catch(Exception e){Log.Debug(e,"Workshop gathering status unavailable");}
        workshopGatherOwner=null;
    }

    // Do not infer activity from a saved queue or a paused purchase monitor.
    // During scheduled handoffs the active tour owns any reconnect.
    private WorkshopQueueSave? WorkshopReconnectOwner()
    {
        if(workshopRejoin is {} pending)return pending.Guard.Queue;
        var q=workshopCycle?.Queue ?? workshopJourney?.Queue ?? frameRun?.Queue;
        if(q==null && workshopSplit is {} split && (!split.AwaitingPurchases || split.Gathering || split.Gc.Active))
            q=split.Queue;
        if(q==null && ((workshopQueueRun && WorkshopInProgress) ||
            (workshopWithdrawOnly && workshopBulkRunning && workshopPullTargets!=null)))
            q=workshopActive;
        if(q==null && workshopGatherOwner is {} gathering)q=gathering.Queue;
        if(q==null || q.Character==0)return null;
        if(Player.IsLoaded && !Reconnecting(q))
        {
            if(Player.ContentId!=q.Character || config.FleetGatherResumeCharacter==q.Character ||
                artisanPause!=null || workshopCycle is {Stage:BatchStage.Crafting,UserPaused:true})return null;
            var home=Player.HomeWorld.RowId;
            var company=workshopSplit?.Company ?? workshopCycle?.Company ?? FrameCompany();
            if(company==0)company=FrameCompany();
            if(company!=0 && home!=0 && workshopLogin?.Matches(q,q.Character,home,company)!=true)
                workshopLogin=new(q,home,company);
        }
        return workshopLogin is {} guard && ReferenceEquals(guard.Queue,q)?q:null;
    }

    private bool WorkshopReconnectNeedsRoom(WorkshopQueueSave q)
    {
        if(workshopJourney!=null || workshopHomeResume!=null || gatherStorageTrip!=null ||
            workshopSplit is {Gathering:true} || workshopSplit?.Gc.Active==true || artisanPause!=null)return false;
        return workshopCycle?.Queue==q || splitGatherStorage?.Run.Queue==q || frameRun?.Queue==q ||
            workshopActive==q && (workshopQueueRun && WorkshopInProgress || workshopWithdrawOnly && workshopBulkRunning);
    }

    private void StopDisconnectedWorkshop(WorkshopQueueSave q,string reason)
    {
        CancelRoutineReconnect(q);
        workshopRejoin=null;
        workshopLogin=null;
        if(workshopGatherOwner?.Queue==q)workshopGatherOwner=null;
        if(workshopSplit is {} split && split.Queue==q)StopSplitRun();
        if(workshopCycle?.Queue==q || WorkshopInProgress && workshopActive==q)
        {
            if(workshopCycle!=null)RememberWorkshopBatch();
            StopWorkshop(reason);
        }
        workshopStatus=reason;
        RecordTravelPrompt("Workshop reconnect stopped",new{q.Name,q.Completed,reason});
    }

    private void ResumeDisconnectedWorkshop(WorkshopQueueSave q,DateTimeOffset now)
    {
        if(workshopRejoin is {} pending && pending.Guard.Queue==q)return;
        if(workshopLogin is not {} guard || !ReferenceEquals(q,guard.Queue) ||
            Player.ContentId!=q.Character || !ReferenceEquals(q,WorkshopSaved()))
            throw new InvalidOperationException("The original workshop queue is no longer selected.");
        var cycle=workshopCycle;
        var split=workshopSplit;
        var restart=new WorkshopRejoin(guard,now)
        {
            Split=split,Home=workshopHomeResume,
            ReturnToStation=workshopJourney is {SplitReturn:true} || split?.Gc.Active==true,
            BatchCount=workshopJourney?.BatchCount ?? (workshopBatchThrough is {} end?Math.Max(0,end-q.Completed):0)
        };
        // A returning storage trip has its own receipt logic. Keep the original
        // GBR session, including other enabled lists and its absolute targets.
        if(split is {Gathering:true} || workshopGatherOwner?.Queue==q && split==null && cycle==null &&
            !WorkshopInProgress)
        {
            restart.Standalone=split==null;
            restart.Gather=(split!=null?splitGatherSession:workshopGatherOwner?.Session)
                ?? throw new InvalidOperationException("Original GatherBuddy session unavailable.");
            if(restart.Gather.Owner!=q.Character || !ReferenceEquals(restart.Gather.Manager,
                SplitGatherManager(GatherRuntime()??throw new InvalidOperationException("GatherBuddy unavailable."))))
                throw new InvalidOperationException("The GatherBuddy session changed during reconnect.");
            if(gatherStorageTrip?.Owner==q.Character)
            {
                if(!guard.Matches(q,Player.ContentId,Player.CurrentWorld.RowId,FrameCompany()) ||
                    Player.HomeWorld.RowId!=guard.World || !config.EnableRetriever || split!=null && !config.EnableWorkshop)
                    throw new InvalidOperationException("Check the gathering queue, FC and storage settings.");
                restart.Gather.Run.Verify(restart.Gather.Manager);
                ResumeDisconnectedGatherStorage(now);
                restart.Gather.NextCheck=restart.Gather.StoppedAt=default;
                return;
            }
        }
        else
        {
            if(split?.Gc.Active==true)
            {
                // A new stock check, never a repeated seal purchase or delivery.
                StopSplitGcVisit(split);
                split.Gc.Attempted=split.Group;
                split.Gc.Note="Reconnected · checking purchased stock";
            }
            if(splitGatherStorage is {} storage)
            {
                restart.StoredLoad=storage.Deposit;
                restart.Pass=storage.Pass;
                if(storage.Port!=null && storage.Port==organizePort)
                    restart.Receipts=new(organizerEntrusted);
                CancelSplitGatherStorage("Reconnecting workshop storage");
            }
            if(frameRun is {Storage:null} job)
            {
                if(job.Pending!=null || job.Parked.Count>0)
                    throw new InvalidOperationException("Verify the last transfer or protected parts before resuming.");
                if(job.Sent)
                {
                    if(!job.Costs.TryPeek(out var cost) || !WorkshopFrames.Confirmed(cost,job.Originals,job.Bound,
                        job.Frames,RetrievalHeld(cost.Recipe.Normal),RetrievalHeld(cost.Recipe.Normal,RetrievalQuality.Any,3),
                        RetrievalHeld(cost.Recipe.Frame)))
                        throw new InvalidOperationException("Verify the last frame exchange before resuming.");
                    job.Received[cost.Recipe.Modified]=job.Received.GetValueOrDefault(cost.Recipe.Modified)+1;
                    job.Sent=false;
                }
                if(job.Recycle)restart.Recycle=new(job.Demand,job.BoundOnly,job.IncludeChest,job.Craft,new(job.Received));
            }
            else if(frameRun?.Storage is {Deposit:false} pickup)restart.Pickup=pickup;
            if(frameReceiptRun)restart.ReceivedThrough=framesPreparedThrough;
            if(cycle!=null)
            {
                // Keep the original list ID, project ceiling, quality floors,
                // frame coverage and per-pass deposit receipts.
                if(cycle.Recovery is {} original && q.BatchCheckpoint==null && cycle.Stage!=BatchStage.TurnIn)
                    q.BatchCheckpoint=original;
                // A final deposit can settle one tick before the batch hands
                // off. Resume that handoff, including the delivery pause.
                else RememberWorkshopBatch(reconnect:true);
                restart.Saved=q.BatchCheckpoint ?? throw new InvalidOperationException("Batch position could not be saved.");
            }
            else if(workshopWithdrawOnly && workshopBulkRunning)
                restart.Pulls=workshopPullTargets ?? throw new InvalidOperationException("Withdrawal targets unavailable.");
            // Drop every old menu, inventory slot, movement and retainer port.
            // Nothing native from before logout may issue another callback.
            ReleaseWorkshopRun("Reconnecting workshop");
        }
        workshopRejoin=restart;
        workshopStatus="Reconnected · checking workshop stock and unfinished work";
        RecordTravelPrompt("Workshop reconnect",new{q.Name,q.Completed,stage=cycle?.Stage.ToString(),
            group=split?.Group,gather=restart.Gather!=null,storage=restart.StoredLoad!=null});
    }

    private void TickWorkshopRejoin(WorkshopRejoin restart,DateTimeOffset now)
    {
        var guard=restart.Guard;
        var q=guard.Queue;
        try
        {
            if(now>=restart.Until)throw new InvalidOperationException("Timed out waiting for workshop inventory.");
            if(!Player.IsLoaded || now<restart.Ready || Conditions[ConditionFlag.BetweenAreas] ||
                Conditions[ConditionFlag.BetweenAreas51] || assignedLogin!=null || FrameCompany()==0 ||
                !FleetBagsLoaded() || StorageOperationsPending() || retrievalCatalog==null || HelperInCutscene())return;
            if(!guard.Matches(WorkshopSaved(),Player.ContentId,Player.HomeWorld.RowId,FrameCompany()) ||
                restart.Home==null && Player.CurrentWorld.RowId!=guard.World || !config.EnableRetriever ||
                !restart.Standalone && restart.Pulls==null && !config.EnableWorkshop || Conditions[ConditionFlag.InCombat] ||
                Conditions[ConditionFlag.BoundByDuty])
                throw new InvalidOperationException("Character, queue, workshop or permissions changed.");
            if(q.DepositInFlight!=0)
                throw new InvalidOperationException("Verify the pending finished part transfer in Workshop options.");
            if(restart.Home is {} home)
            {
                if(!home.Guard.Matches(q,Player.ContentId,Player.HomeWorld.RowId,FrameCompany()))
                    throw new InvalidOperationException("The previous return to your home workshop changed.");
                if(WorkshopResumeBlockerForReconnect())return;
                workshopRejoin=null;
                ResumeWorkshopBatch(q,home.Saved,null,home.StopAtEnd,home.RecoverAll);
                return;
            }
            if(restart.Gather is {} session)
            {
                if(!RejoinWorkshopGather(restart,session,now))return;
                workshopRejoin=null;
                return;
            }
            if(restart.StoredLoad is {} deposit && !deposit.Matches(SplitGatherBags(),restart.Pass,restart.Receipts))
                throw new InvalidOperationException("Check the previous gathered-material transfer. Receipts differ from bags.");
            if(restart.Saved is {} saved)
            {
                if(!ReferenceEquals(saved,q.BatchCheckpoint) || saved.VerifyFrames)
                    throw new InvalidOperationException("Verify the previous batch and automatic frame receipts.");
                if(saved.FollowUp==WorkshopBatchFollowUp.Artisan && !WorkshopArtisanAvailable())return;
                if(artisanPause!=null || ActiveSynthesis() || WorkshopResumeBlockerForReconnect())return;
                if(saved.Stage==nameof(BatchStage.Crafting) && ReadArtisan().List &&
                    WorkshopHouse().Length==0)
                    throw new InvalidOperationException("Return to your FC workshop before resuming this Artisan list.");
                workshopRejoin=null;
                workshopSplit=null;
                ResumeWorkshopBatch(q,saved,null);
                if(workshopSplit is {} restored && restart.Split is {} prior)
                {
                    restored.Gc=prior.Gc;restored.Waves=prior.Waves;restored.AheadLoads=prior.AheadLoads;
                }
                return;
            }
            if(WorkshopResumeBlockerForReconnect())return;
            workshopRejoin=null;
            if(restart.Recycle is {} recycle)
            {
                if(recycle.Demand.Any(d=>RetrievalHeld(d.Recipe.Frame)<recycle.Received.GetValueOrDefault(d.Recipe.Modified)))
                    throw new InvalidOperationException("Verify the frames already received before recycling more parts.");
                StartSpareFrames(q,recycle.Demand,recycle.BoundOnly,recycle.IncludeChest,recycle.Craft);
                foreach(var (id,n) in recycle.Received)frameRun!.Received.Add(id,n);
                return;
            }
            if(restart.Pickup is {} pickup)
            {
                if(pickup.Delivery==null || !ReferenceEquals(spareDraft,pickup.Delivery) || HasSpareTransfer(q.Character) ||
                    q.PendingDeposit!=0 || q.PendingCollection!=0)
                    throw new InvalidOperationException("The cargo route or home stock changed. Check the delivery.");
                // Absolute tradable goals credit all settled pickups. Re-read
                // every source and preserve the original home FC reservation.
                StartPartStorage(q,new(false,new(pickup.Goals)){KeepChest=new(pickup.HomeReserve)},now);
                return;
            }
            if(restart.ReceivedThrough>0)
            {
                if(!OwnFleetWorkshop() || restart.ReceivedThrough!=q.Items.Sum(e=>e.Quantity))
                    throw new InvalidOperationException("Review the projects covered by recycled frames.");
                frameReceiptRun=true;
                framesPreparedThrough=restart.ReceivedThrough;
                workshopNeedsPreparation=true;
                StartWorkshop(true,resumePrepared:true);
                return;
            }
            if(restart.Split is {} split)
            {
                if(!split.Matches(q,Player.ContentId,FrameCompany(),Player.CurrentWorld.RowId))
                    throw new InvalidOperationException("Split group or remaining projects changed.");
                split.Waiting=true;split.Ready=now.AddSeconds(1);split.RecheckAt=now.AddMinutes(2);
                if(restart.ReturnToStation && WorkshopHouse().Length==0)
                    BeginWorkshopJourney(q,0,splitReturn:true);
                return;
            }
            if(restart.Pulls is {} pulls)
            {
                RefreshRetrievalStock();
                var stock=retrievalStock.Select(s=>new WorkshopBulkStock(s.Item,s.Quantity,s.Hq,false))
                    .Concat(WorkshopRecordedChest(0,true).Select(s=>new WorkshopBulkStock(s.Item,s.Quantity,s.Hq,true))).ToArray();
                StartMaterialWithdrawal(
                    WorkshopReconnectPolicy.Outstanding(pulls.Nq,id=>RetrievalHeld(id,RetrievalQuality.NqOnly)),
                    WorkshopReconnectPolicy.Outstanding(pulls.Hq,id=>RetrievalHeld(id,RetrievalQuality.HqOnly)),
                    true,[],stock,false);
                return;
            }
            StartWorkshop(true,batchCount:restart.BatchCount);
        }
        catch(Exception e){StopDisconnectedWorkshop(q,"Workshop reconnect · "+e.Message);}
    }

    private bool WorkshopResumeBlockerForReconnect()=>VentureBusy || FrameConflict() || WorkflowTravelActive() ||
        VisibleFollowAddon("Request") || VisibleFollowAddon("SelectYesno") || AtSummoningBell ||
        VisibleFollowAddon("FreeCompanyChest");

    private bool RejoinWorkshopGather(WorkshopRejoin restart,SplitGatherSession session,DateTimeOffset now)
    {
        if(!GatherBuddyLoaded() || GatherRuntime() is not {} runtime || now<session.NextCheck)return false;
        session.NextCheck=now.AddSeconds(1);
        var manager=SplitGatherManager(runtime);
        var goals=session.Run.Verify(manager);
        if(goals.Length==0 || TemporaryGatheringWork()!=null)
            throw new InvalidOperationException("Check the active gathering list.");
        if(!WorkshopStockSettled(goals.Select(g=>g.Id)) || WorkshopResumeBlockerForReconnect())return false;
        var count=GatherEstimateReader.LiveCounter(runtime.Assembly.GetType("GatherBuddy.AutoGather.Extensions.GatherableExtensions"));
        if(count==null)
        {
            var retainers=WorkshopGatherRetainers(true,out bool verified);
            if(!verified)return false;
            count=row=>(long)WorkshopGatherBagCount(row.Id)+(row.Count?retainers?.Invoke(row.Id)??0u:0u);
        }
        bool complete=goals.All(g=>count(g)>=g.Goal);
        bool running=AutoGatherEnabled();
        var busy=Pi.GetIpcSubscriber<bool>(GatherBuddyIpc+"Automation.IsBusy");
        bool blocked=!running && (busy.HasFunction && busy.InvokeFunc() || ActiveSynthesis() || gatherHandoff.Holding);
        if(blocked)return false;
        if(!running && !complete && session.StoppedAt!=default)
        {
            if(!restart.Standalone && restart.Split is {Automatic:true,Gathering:true} split &&
                ReferenceEquals(workshopSplit,split) && ReferenceEquals(splitGatherSession,session))
            {
                // An idle list before disconnect still owes the normal stock
                // checks. Reconnecting cannot bypass its existing retry limit.
                session.Live=null;
                session.Targets=goals;
                session.Recovery.ResetSample();
                session.StoppedAt=now;
                workshopStatus="Reconnected · rechecking the interrupted gathering load";
                return true;
            }
            throw new InvalidOperationException("GatherBuddy had stopped before the disconnect. Check remaining targets.");
        }
        if(WorkshopReconnectPolicy.RestartGathering(goals.Length>0,running,blocked,complete,session.StoppedAt==default))
        {
            session.Run.Verify(SplitGatherManager(runtime));
            EnableAutoGather(true);
            if(!AutoGatherEnabled())throw new InvalidOperationException("GatherBuddy did not confirm resuming the list.");
        }
        session.Live=null;session.Targets=goals;session.StoppedAt=default;
        if(complete && restart.Standalone)workshopGatherOwner=null;
        workshopStatus=complete?"Reconnected · gathering targets covered":"Reconnected · continuing the same GatherBuddy load";
        RecordTravelPrompt("Workshop gathering rechecked",new{restart.Standalone,complete,running,targets=goals.Length});
        return true;
    }
}
