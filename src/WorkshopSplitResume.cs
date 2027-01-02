using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private readonly Dictionary<WorkshopQueueSave,GatherListStart.OwnedRun> stoppedWorkshopLists=[];

    private void ClearStoppedList(WorkshopQueueSave q,WorkshopSplitPause pause)
    {
        stoppedWorkshopLists.Remove(q);
        pause.PendingList="";
        if(pause.LiveGoals.Count==0)pause.OtherOrders.Clear();
        SaveConfiguration();
    }

    private void CheckStoppedList(WorkshopQueueSave q,WorkshopSplitPause pause)
    {
        if(pause.PendingList.Length==0)return;
        if(!Player.IsLoaded || Player.ContentId!=pause.Character || !GatherBuddyLoaded() ||
            AutoGatherEnabled() || TemporaryGatheringWork()!=null || GatherRuntime() is not {} runtime)
            throw new InvalidOperationException("Stop GatherBuddy on the original crafter before resuming.");
        var manager=SplitGatherManager(runtime);
        if(!GatherListStart.PreviousOrdersRestored(manager,pause.PendingList,pause.OtherOrders))
        {
            if(!stoppedWorkshopLists.TryGetValue(q,out var owned) || owned.GeneratedName!=pause.PendingList)
                throw new InvalidOperationException("Disable the previous GBR list and restore your other lists · "+pause.PendingList);
            // Verify object identities, enabled state, orders and fallback
            // settings before touching the one Companion-created list.
            owned.DisableGenerated(manager);
        }
        ClearStoppedList(q,pause);
    }

    // Crafting, turn-ins and crafted-material storage already have stricter
    // receipts. Save an early load only when those controllers are idle.
    private void RememberStoppedSplit(SplitWorkshopRun run,bool tracking=false)
    {
        var q=run.Queue;
        if(workshopCycle!=null || !WorkshopQueueBook.CanSwitch(q) || !ReferenceEquals(q.BatchCheckpoint,run.Deferred) ||
            !run.Matches(q,q.Character,run.Company,run.World) || !run.Automatic && !run.Gathered)return;
        var pause=WorkshopSplitPause.Capture(q,run.World,run.Company,run.Group,run.Automatic,workshopWithdrawQuality,workshopBatchReserve);
        pause.Stage=run.Gathering?"Gathering":splitGatherStorage!=null?"Storing":run.Gc.Active?"GC materials":
            run.AwaitingPurchases?"Checking purchases":run.Gathered?"Returning":"Planning";
        pause.Deferred=run.Deferred!=null;
        pause.Ahead=run.Ahead;
        pause.Gathering=run.Gathering;
        pause.Tracking=tracking;
        pause.ReplanOnReturn=run.ReplanOnReturn;
        pause.StopAfter=run.StopAfter;
        pause.Waves=run.Waves;
        pause.AheadLoads=run.AheadLoads;
        pause.CurrentGroupOnly=run.CurrentGroupOnly;
        pause.WaveLimit=run.WaveLimit;
        pause.TurnLimit=run.TurnLimit;
        pause.Coverage=new(run.Coverage);
        if(tracking || !run.Gathering)pause.ExpectedStock=new(run.ExpectedStock);
        if(!pause.Matches(q,q.Character,run.World,run.Company))return;
        // A character switch, an unsettled transfer, or a closed bag may hide
        // stock. Replan from live inventory but claim no unverified gains.
        try
        {
            if(!tracking && run.Automatic && run.LoadLimits.Count>0 && Player.IsLoaded && Player.ContentId==q.Character &&
                Player.CurrentWorld.RowId==run.World && FrameCompany()==run.Company && FleetBagsLoaded() &&
                !StorageOperationsPending() && organizePending==null)
            {
                var excluded=Enumerable.Range(1,40).Select(i=>WeeklyItem((ushort)i)).ToHashSet();
                excluded.Add(SubmarineKits.Credit);
                excluded.UnionWith(q.Items.Select(e=>e.ItemId));
                pause.SaveGains(WorkshopSplitDeposit.Capture(run.BeforeGather,SplitGatherBags(),run.LoadLimits,excluded));
            }
        }
        catch(Exception e){Log.Debug(e,"Big Split stopped without a verified bag snapshot");}
        if(run.Gathering && splitGatherSession is {} session && session.Owner==q.Character)
        {
            pause.PendingList=session.Run.GeneratedName;
            pause.OtherOrders=session.Run.PreviousOrders;
            if(!tracking && pause.PendingList.Length>0)stoppedWorkshopLists[q]=session.Run;
            try{GatherListStart.SaveWorkshopTargets(session.Run,session.Manager,pause);}
            catch(Exception e){Log.Debug(e,"Could not verify the active GBR targets for resume");}
        }
        q.SplitPause=pause;
        SaveConfiguration();
    }

    private void RestoreStoppedSplit(SplitWorkshopRun run,WorkshopSplitPause saved,bool attaching=false)
    {
        var q=run.Queue;
        if(!ReferenceEquals(q.SplitPause,saved) || !saved.Matches(q,Player.ContentId,Player.CurrentWorld.RowId,FrameCompany()) ||
            run.World!=saved.World || run.Automatic!=saved.Automatic ||
            WorkshopHouse().Length>0 && (!OwnFleetWorkshop() || q.House.Length>0 && q.House!=WorkshopHouse()))
            throw new InvalidOperationException("Check the original crafter, FC, queue and selected end group before resuming.");
        if(!FleetBagsLoaded() || StorageOperationsPending())
            throw new InvalidOperationException("Wait for inventory and storage to settle before resuming.");
        if(!attaching)CheckStoppedList(q,saved);
        var other=attaching?saved.OtherOrders:config.KeepEnabledGatherLists && GatherRuntime() is {} runtime?
            GatherListStart.PrimaryOrders(SplitGatherManager(runtime)):null;
        if(saved.AtStop.Length>0)
            (run.BeforeGather,run.LoadLimits)=saved.RestoreGains(SplitGatherBags(),other);
        workshopWithdrawQuality=saved.Quality;
        workshopBatchReserve=saved.Reserve;
        splitPause=run.StopAfter=saved.StopAfter;
        run.WaveLimit=saved.WaveLimit;
        run.TurnLimit=saved.TurnLimit;
        run.Waves=saved.Waves;
        run.AheadLoads=saved.AheadLoads;
        run.CurrentGroupOnly=saved.CurrentGroupOnly;
        run.Coverage=new(saved.Coverage);
        run.Deferred=saved.Deferred?q.BatchCheckpoint:null;
        run.ExpectedStock=saved.ExpectedAfterResume(attaching);
        run.RecheckAt=DateTimeOffset.UtcNow.AddMinutes(2);
        run.Resuming=saved;
        if(attaching){
            run.Ahead=saved.Ahead;
            run.ReplanOnReturn=saved.ReplanOnReturn;
        }
        ResetWorkshopMaterialPreviews();
    }

    private void DrawPausedSplit(WorkshopQueueSave q,WorkshopSplitPause pause,bool popup)
    {
        var mode=pause.Automatic?"Resume Big Split":"Resume gathering only";
        string range=pause.StopAfter?"pause after group":pause.Through.Length==0?"all remaining":"through "+pause.Through;
        ImGui.TextWrapped($"{pause.Group} · {pause.Stage}{(pause.Ahead?" ahead":"")} · load {pause.Load} · {range}");
        ImGui.BeginDisabled(WorkshopUiBusy || workshopSplit!=null || VentureBusy);
        if(ImGui.Button(mode+"##resume-split",new Vector2(-1,0)))
        {
            try
            {
                StartSavedSplit(q);
                if(popup)ImGui.CloseCurrentPopup();
            }
            catch(Exception ex){workshopStatus="Resume · "+ex.Message;if(popup)splitNotice=workshopStatus;}
        }
        WorkshopInfoHover(pause.Automatic?
            "Follow the matching running GBR list without stopping it. Recheck stock before crafting and turning in inside the workshop. Teleport fees may apply.":
            "Gather only the remaining materials and return to the workshop. Crafting and turn-ins stay manual.");
        if(ImGui.SmallButton("Forget paused load"))
        {
            try
            {
                CheckStoppedList(q,pause);
                q.SplitPause=null;SaveConfiguration();
                workshopStatus="Load reminder cleared. Queue, stock and saved batches kept.";
                if(popup)ImGui.CloseCurrentPopup();
            }
            catch(Exception ex){workshopStatus=ex.Message;if(popup)splitNotice=workshopStatus;}
        }
        WorkshopInfoHover("Keep the queue and all confirmed receipts. Use this after changing the group range or projects.");
        ImGui.EndDisabled();
    }
}
