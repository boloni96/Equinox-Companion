using Dalamud.Game.ClientState.Conditions;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed class SplitGatherSession(ulong owner,GatherListStart.OwnedRun run,object manager,
        GatherEstimateReader.Target[] targets)
    {
        internal readonly ulong Owner=owner;
        internal readonly GatherListStart.OwnedRun Run=run;
        // Keep the verified request independent of the editable preview.
        internal readonly object Manager=manager;
        internal GatherEstimateReader.Target[] Targets=targets;
        internal WorkshopGatherList? List;
        internal Dictionary<uint,int> InitialBags=[];
        internal SplitLiveSample? Live;
        internal DateTimeOffset NextCheck,StoppedAt;
        internal readonly WorkshopGatherRecovery Recovery=new();
        internal WorkshopReconnectPolicy? Guard;
        internal int Quality,Reserve;
        internal bool KeepOthers;
        internal string RecoveryStatus="";
        internal void ClearIdle()
        {
            StoppedAt=default;
            Recovery.ResetSample();
            RecoveryStatus="";
        }
    }
    private SplitGatherSession? splitGatherSession;

    private static object SplitGatherManager(Type runtime)=>
        runtime.GetProperty("GatherListsManager")?.GetValue(null)??
            throw new InvalidOperationException("GatherBuddy list manager is unavailable. Verify the workshop list.");

    private void StartSplitGather(PreparationPlan plan,string title,int buffer)
    {
        if(splitGatherSession!=null)throw new InvalidOperationException("Finish or stop the current workshop gathering list first.");
        var owner=Player.ContentId;
        var initial=RetrievalBagTotals(quality:RetrievalQuality.NqOnly);
        var list=StartMissingGatherList(plan,title,out var notice,buffer,run=>{
            if(!Player.IsLoaded || owner==0 || Player.ContentId!=owner || GatherRuntime() is not {} runtime)
                throw new InvalidOperationException("The character or GatherBuddy changed while starting the group.");
            var manager=SplitGatherManager(runtime);
            splitGatherSession=new(owner,run,manager,run.Verify(manager));
        });
        workshopGatherPreview=list;
        workshopGatherNotice=notice;
        if(list.Materials.Length==0 || splitGatherSession==null)
            throw new InvalidOperationException("No gatherable shortages for this group. Check missing materials outside GatherBuddy.");
        splitGatherSession.List=list;
        splitGatherSession.InitialBags=initial;
        if(workshopSplit is {} split)TrackSplitGather(split);
    }

    private bool SplitGatherReady()
    {
        var session=splitGatherSession??throw new InvalidOperationException("The original gathering session is unavailable. Review the group.");
        var now=DateTimeOffset.UtcNow;
        // A verified storage run or scheduled character handoff owns the pause.
        // Do not infer completion from an idle Auto-Gather flag during either.
        if(gatherStorageTrip?.Owner==session.Owner || config.FleetGatherResumeCharacter==session.Owner ||
            workshopRejoin!=null || Conditions[ConditionFlag.LoggingOut] ||
            Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51]){
            session.Live=null;
            session.ClearIdle();
            return false;
        }
        if(!Player.IsLoaded || Player.ContentId!=session.Owner)
            throw new InvalidOperationException("Return to the original gathering character before resuming this group.");
        if(now<session.NextCheck)return false;
        session.NextCheck=now.AddSeconds(1);
        if(!GatherBuddyLoaded() || GatherRuntime() is not {} runtime || TemporaryGatheringWork()!=null)
            throw new InvalidOperationException("GatherBuddy or its active task changed. Check the group before resuming.");
        var manager=SplitGatherManager(runtime);
        var goals=session.Run.Verify(manager);
        session.Targets=goals;
        if(AutoGatherEnabled()){
            session.ClearIdle();
            return false;
        }
        // Storage polls once per second and can recover a verified inventory-full
        // stop. Give the last node and inventory receipts time to settle.
        if(session.StoppedAt==default)session.StoppedAt=now;
        if(now-session.StoppedAt<TimeSpan.FromSeconds(2))return false;
        ObserveGathering(now,true);
        var busy=Pi.GetIpcSubscriber<bool>(GatherBuddyIpc+"Automation.IsBusy");
        if(gatherHandoff.Signals!=GatheringSignals.None || busy.HasFunction && busy.InvokeFunc() ||
            !WorkshopStockSettled(goals.Select(g=>g.Id)))
        {
            session.Recovery.ResetSample();
            return false;
        }
        var count=GatherEstimateReader.LiveCounter(runtime.Assembly.GetType("GatherBuddy.AutoGather.Extensions.GatherableExtensions"));
        if(count==null){
            var retainers=WorkshopGatherRetainers(true,out bool verified);
            if(!verified)
            {
                if(now-session.StoppedAt>=TimeSpan.FromSeconds(30))
                    throw new InvalidOperationException("Could not verify GatherBuddy retainer counts. Check the group before resuming.");
                session.Recovery.ResetSample();
                workshopStatus=session.RecoveryStatus="Rechecking GatherBuddy retainer counts";
                return false;
            }
            count=row=>(long)WorkshopGatherBagCount(row.Id)+(row.Count?retainers?.Invoke(row.Id)??0u:0u);
        }
        var missing=WorkshopGatherRecovery.Missing(goals,session.Run.PreviousOrders,count);
        if(AutoGatherEnabled()){session.ClearIdle();return false;}
        // A completed list can close the gathering window before consuming
        // every swing. Never interrupt a live node or infer completion from idle.
        if(gatherHandoff.Holding){
            session.Recovery.ResetSample();
            if(now-session.StoppedAt>=TimeSpan.FromSeconds(5) && gatherHandoff.Owner==session.Owner)
                gatherHandoff.FullInventoryStop(now);
            return false;
        }
        if(missing.Length>0)
        {
            RecoverSplitGather(session,runtime,missing,now);
            return false;
        }
        session.Run.DisableGenerated(SplitGatherManager(runtime));
        splitGatherSession=null;
        if(workshopSplit?.Queue is {} q && q.SplitPause?.Tracking==true){
            q.SplitPause=null;
            SaveConfiguration();
        }
        return true;
    }

    private void RecoverSplitGather(SplitGatherSession session,Type runtime,WorkshopGatherRecovery.Shortage[] missing,DateTimeOffset now)
    {
        var elapsed=now-session.StoppedAt;
        string reason=GatherStopReason();
        if(workshopSplit is not {Gathering:true} run ||
            !WorkshopGatherRecovery.Eligible(run.Automatic,session.Run.GeneratedList!=null,
                gatherStorageBlocked==session.Owner,reason,missing))
            throw new InvalidOperationException("GatherBuddy stopped. Check remaining materials and resume Big Split when ready. "+reason);
        if(WorkshopResumeBlocker()!=null || !VentureInventorySettled() || gatherHandoff.Holding ||
            gatherStorageTrip!=null || config.FleetGatherResumeCharacter!=0 || gatheringPausedFor!=null ||
            GcRequestTurnInBusy || GcCapturePending || GcDeliveryActive || gcGatherRun!=null || gcCraftRun!=null ||
            VisibleFollowAddon("GrandCompanySupplyList") || HelperInCutscene() || artisanPause!=null ||
            ActiveSynthesis() || ArtisanInstalled() && ReadArtisan().Task!=ArtisanTask.None)
        {
            session.Recovery.ResetSample();
            workshopStatus=session.RecoveryStatus="Waiting for the current task before rechecking gathering";
            return;
        }
        var q=run.Queue;
        if(session.Guard==null || Player.HomeWorld.RowId!=run.World ||
            !session.Guard.Matches(WorkshopSaved(),Player.ContentId,Player.CurrentWorld.RowId,FrameCompany()) ||
            !run.Matches(q,Player.ContentId,FrameCompany(),Player.CurrentWorld.RowId) ||
            !WorkshopQueueBook.CanSwitch(q) || !ReferenceEquals(run.Deferred,q.BatchCheckpoint) ||
            session.Quality!=workshopWithdrawQuality || session.Reserve!=workshopBatchReserve ||
            session.KeepOthers!=config.KeepEnabledGatherLists || !config.EnableWorkshop || !config.EnableRetriever ||
            !config.WorkshopEntrustLeftovers || !config.WorkshopDepositParts)
            throw new InvalidOperationException("Check the original gathering character, FC, group and settings.");
        // Give the configured storage trip the first chance to make room.
        bool noRoom=missing.Any(m=>CrystalStorage.IsItem(m.Id) && WorkshopGatherBagCount(m.Id)>=9999) ||
            missing.Any(m=>!CrystalStorage.IsItem(m.Id)) && !FrameBags().Any(s=>s.Item==0);
        if(noRoom)
        {
            session.Recovery.ResetSample();
            if(elapsed>=TimeSpan.FromSeconds(16))
                throw new InvalidOperationException("No gathering space. Check bags, crystal limits and GBR storage.");
            workshopStatus=session.RecoveryStatus="Waiting for gathering storage to make room";
            return;
        }
        long left=missing.Where(m=>m.Workshop).Sum(m=>m.Left);
        var decision=session.Recovery.Check(missing,elapsed);
        if(decision==WorkshopGatherRecovery.Decision.Wait)
        {
            workshopStatus=session.RecoveryStatus=$"Rechecking GatherBuddy · {left:N0} left · Stop split batches to cancel";
            return;
        }
        if(decision==WorkshopGatherRecovery.Decision.Pause)
            throw new InvalidOperationException($"GatherBuddy retry limit reached · {left:N0} left. Check the active list. "+reason);
        // Verify again immediately before the only side effect. GBR subtracts
        // current stock from its absolute goals, including shared orders.
        session.Run.Verify(SplitGatherManager(runtime));
        if(TemporaryGatheringWork()!=null || !ReferenceEquals(session,splitGatherSession) ||
            !Player.IsLoaded || Player.ContentId!=session.Owner)
            throw new InvalidOperationException("GatherBuddy or its character changed during the stock check.");
        if(AutoGatherEnabled()){session.ClearIdle();return;}
        session.Live=null;
        EnableAutoGather(true);
        bool running=AutoGatherEnabled();
        session.ClearIdle();
        if(!running)session.StoppedAt=now;
        workshopStatus=(running?"GatherBuddy resumed":"Checking GatherBuddy restart")+
            $" · {left:N0} left · attempt {session.Recovery.Attempts}";
        RecordTravelPrompt("Big Split gathering recovery",new{run.Group,session.Recovery.Attempts,reason,running,missing});
    }

    private void StopSplitGather()
    {
        var session=splitGatherSession;
        splitGatherSession=null;
        if(session==null)return;
        try{
            // Cancel our pending handoff even if the fleet has switched
            // characters. Mutating a list still requires its verified owner.
            if(gatherStorageTrip?.Owner==session.Owner)StopGatherStorage("Workshop gathering stopped.");
            if(config.FleetGatherResumeCharacter==session.Owner){
                config.FleetGatherResumeCharacter=0;
                gatheringPausedFor=null;
                gatherHandoff.Released();
                SaveConfiguration();
            }
            if(!Player.IsLoaded || Player.ContentId!=session.Owner || !GatherBuddyLoaded() ||
                GatherRuntime() is not {} runtime || TemporaryGatheringWork()!=null)
                throw new InvalidOperationException("The original character or gathering task is unavailable.");
            var manager=SplitGatherManager(runtime);
            session.Run.Verify(manager);
            if(AutoGatherEnabled())EnableAutoGather(false);
            if(AutoGatherEnabled())throw new InvalidOperationException("GatherBuddy has not confirmed its pause.");
            session.Run.DisableGenerated(SplitGatherManager(runtime));
            if(workshopSplit?.Queue is {} q && q.SplitPause is {} pause && stoppedWorkshopLists.GetValueOrDefault(q)==session.Run)
                ClearStoppedList(q,pause);
        }
        catch(Exception ex){
            PrintEquinox("Check GatherBuddy and its enabled lists. "+ex.GetBaseException().Message);
        }
    }
}
