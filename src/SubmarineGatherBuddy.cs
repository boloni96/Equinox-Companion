using System.Text.Json;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private const string GatherBuddyIpc = "GatherBuddyReborn.";
    private FleetWatch? gatheringPausedFor;
    private DateTimeOffset gatherRestoreCheck;
    private readonly GatheringHandoff gatherHandoff=new();
    private DateTimeOffset nextGatherSample,nextFinishNode;
    private readonly GatheringApproach gatherApproach=new();
    private DateTimeOffset nextApproachCheck;
    private ulong approachOwner;
    private string? approachWait;
    private const string NodeWait="Waiting for the current gathering node to disappear";
    private const string SettleWait="Checking that gathering has finished";

    private bool GatherBuddyLoaded() => Pi.InstalledPlugins.Any(p => p.IsLoaded && p.InternalName == "GatherBuddyReborn");
    private bool AutoGatherEnabled() => Pi.GetIpcSubscriber<bool>(GatherBuddyIpc+"IsAutoGatherEnabled").InvokeFunc();
    private void EnableAutoGather(bool enabled) =>
        Pi.GetIpcSubscriber<bool,object>(GatherBuddyIpc+"SetAutoGatherEnabled").InvokeAction(enabled);

    private void TraceGathering(string action)=>RecordTravelPrompt("Gathering handoff",new {
        action,owner=gatherHandoff.Owner,point=gatherHandoff.Point,signals=gatherHandoff.Signals.ToString(),approach=gatherApproach.Reason,gbrStatus=gatherApproach.Status,
        resume=config.FleetGatherResumeCharacter,needsPause=gatherHandoff.NeedsPause
    });

    private object GatheringReport()
    {
        bool? enabled=null;
        try{if(GatherBuddyLoaded())enabled=AutoGatherEnabled();}
        catch(Exception){ /* The IPC may be unavailable during plugin reload. */ }
        return new {autoGather=enabled,owner=gatherHandoff.Owner,node=gatherHandoff.Point,
            signals=gatherHandoff.Signals.ToString(),approach=gatherApproach.Reason,gbrStatus=gatherApproach.Status,holding=gatherHandoff.Holding,
            finishing=gatherHandoff.NeedsPause,confirming=gatherHandoff.ConfirmPause,
            resume=config.FleetGatherResumeCharacter,fleet=fleetWatch?.Status,
            timer=new{kind=workshopClockKind,hint=workshopClockHint,owner=workshopClockOwner,
                left=workshopClock?.Left,samples=workshopClock?.Samples,workingSeconds=workshopClock?.Active,
                unitsPerHour=workshopClock?.PerHour,activeSecondsLeft=workshopClock?.ActiveEta,
                secondsLeftWithPauses=workshopClock?.WithPausesEta,
                pausedSeconds=workshopClock?.Breaks,pause=workshopClock?.Pause,
                savedRetainers=workshopSavedTotals,bagsOnly=workshopBagsOnly,fallbackList=workshopOtherList,
                coverage=workshopCoverage}};
    }

    private static bool NearbyPoint(IGameObject? obj)=>obj is {ObjectKind:ObjectKind.GatheringPoint,IsTargetable:true}
        && Objects.LocalPlayer is {} self && Vector3.DistanceSquared(obj.Position,self.Position)<=36;

    private ulong EngagedPoint(GatheringSignals signals)
    {
        if(Targets.Target is {} target && NearbyPoint(target))return target.GameObjectId;
        // A native interaction can open the gathering window without a hard target.
        // Infer a point only on entry and only if there is a single nearby candidate.
        const GatheringSignals interaction=GatheringSignals.Gathering|GatheringSignals.Window|
            GatheringSignals.Collectable|GatheringSignals.Swing|GatheringSignals.Spearfishing;
        if((signals&interaction)==0 || (signals&GatheringSignals.Fishing)!=0 ||
            (gatherHandoff.Signals&interaction)!=0 || Objects.LocalPlayer is not {} self)return 0;
        ulong found=0;
        foreach(var obj in Objects)
        {
            if(!NearbyPoint(obj) || Vector3.DistanceSquared(obj.Position,self.Position)>16)continue;
            if(found!=0)return 0;
            found=obj.GameObjectId;
        }
        return found;
    }

    // Sample independently of the slower voyage timer poll. Check again synchronously
    // at the actual pause, character switch and travel boundaries.
    private void ObserveGathering(DateTimeOffset now,bool force=false)
    {
        if(!force && now<nextGatherSample)return;
        nextGatherSample=now.AddMilliseconds(100);
        if(!Player.IsLoaded || Player.ContentId==0 || Conditions[ConditionFlag.BetweenAreas] ||
            Conditions[ConditionFlag.BetweenAreas51] || Conditions[ConditionFlag.LoggingOut])
        {
            gatherHandoff.Observe(0,0,now,GatheringSignals.None,0,false);
            return;
        }
        var signals=GatheringSignals.None;
        if(Conditions[ConditionFlag.Gathering])signals|=GatheringSignals.Gathering;
        if(Conditions[ConditionFlag.ExecutingGatheringAction])signals|=GatheringSignals.Swing;
        if(Conditions[ConditionFlag.Fishing])signals|=GatheringSignals.Fishing;
        if(Conditions[ConditionFlag.Casting])signals|=GatheringSignals.Casting;
        if(Conditions[ConditionFlag.MountOrOrnamentTransition])signals|=GatheringSignals.MountTransition;
        if(VisibleFollowAddon("Gathering"))signals|=GatheringSignals.Window;
        if(VisibleFollowAddon("GatheringMasterpiece"))signals|=GatheringSignals.Collectable;
        if(VisibleFollowAddon("SpearFishing"))signals|=GatheringSignals.Spearfishing;
        bool wasActive=gatherHandoff.Active;
        ulong prior=gatherHandoff.Point;
        bool present=prior!=0 && gatherHandoff.Owner==Player.ContentId && gatherHandoff.Territory==Client.TerritoryType &&
            NearbyPoint(Objects.SearchById(prior));
        ulong point=!present && signals!=GatheringSignals.None?EngagedPoint(signals):0;
        gatherHandoff.Observe(Player.ContentId,Client.TerritoryType,now,signals,point,present);
        if(gatherHandoff.Working)gatherApproach.Interaction(Player.ContentId,now);
        if((wasActive!=gatherHandoff.Active || prior!=gatherHandoff.Point) &&
            (gatheringPausedFor!=null || ventureRun!=null || assignedLogin!=null || fleetWatch?.Warning.Started==true))
            TraceGathering(gatherHandoff.Active?"Node active":"Node cleared");
    }

    private void UpdateGatheringHandoff(DateTimeOffset now)
    {
        if(fleetWatch==null && fleetTour==null && fleetRun==null && !VentureBusy && assignedLogin==null &&
            config.FleetGatherResumeCharacter==0 && gatherStorageTrip==null)
        {
            if(gatherHandoff.Owner!=0)gatherHandoff.Observe(0,0,now,GatheringSignals.None,0,false);
            return;
        }
        ObserveGathering(now);
        // A gathering interaction can reach the server just before AutoGather is
        // switched off. Give only our own interrupted gatherer its task queue back.
        bool pending=gatheringPausedFor!=null ? gatheringPausedFor==fleetWatch : VentureBusy;
        if(now<nextFinishNode || config.FleetGatherResumeCharacter==0 || gatherHandoff.NeedsPause ||
            gatherHandoff.Owner!=Player.ContentId ||
            !gatherHandoff.ShouldFinish(config.FleetGatherResumeCharacter,pending,VisibleFollowAddon("SelectYesno")))return;
        nextFinishNode=now.AddSeconds(2);
        try
        {
            if(!GatherBuddyLoaded() || TemporaryGatheringWork()!=null)return;
            if(!AutoGatherEnabled())EnableAutoGather(true);
            if(!AutoGatherEnabled())return;
            gatherHandoff.FinishingNode();
            TraceGathering("Resumed to finish a late node");
        }
        catch(Exception){ /* Keep the node protected and retry on the owning character. */ }
    }

    private string? TemporaryGatheringWork()
    {
        var state=Pi.GetIpcSubscriber<string>(GatherBuddyIpc+"Automation.GetState");
        if(!state.HasFunction)return null;
        using var json=JsonDocument.Parse(state.InvokeFunc());
        var root=json.RootElement;
        if(!root.GetProperty("ok").GetBoolean())return "Waiting for GatherBuddy Reborn status";
        if(root.GetProperty("autoGather").GetProperty("active").GetBoolean() ||
            root.GetProperty("vulcan").GetProperty("active").GetBoolean())
            return "Waiting for GatherBuddy Reborn’s temporary list or crafting queue";
        return null;
    }

    // Only inspect GBR during a requested handoff. No polling its target
    // collection in the normal draw, list-estimate or frame-update loops.
    private string? ApproachWait(DateTimeOffset now,bool confirm=false)
    {
        if(!Player.IsLoaded || Player.ContentId==0 || Objects.LocalPlayer is not {} self)return null;
        if(gatherHandoff.Active){
            gatherApproach.Engaged(Player.ContentId,now);
            nextApproachCheck=default;
            return NodeWait;
        }
        if(!confirm && approachOwner==Player.ContentId && now<nextApproachCheck)return approachWait;
        nextApproachCheck=now.AddMilliseconds(350);approachOwner=Player.ContentId;
        try{
            if(!GatherBuddyLoaded() || !AutoGatherEnabled()){
                gatherApproach.Clear();
                return approachWait=null;
            }
            var engine=GatherRuntime()?.GetProperty("AutoGather")?.GetValue(null);
            if(engine==null)return approachWait="Waiting for GatherBuddy Reborn status";
            var prior=gatherApproach.Reason;
            var sample=GatheringApproach.Read(engine);
            approachWait=gatherApproach.Wait(Player.ContentId,Client.TerritoryType,self.Position,now,sample);
            if(prior!=gatherApproach.Reason)TraceGathering(approachWait??"Approach released");
            return approachWait;
        }catch(Exception){return approachWait="Waiting for GatherBuddy Reborn status";}
    }

    private string? GatheringDepartureWait(DateTimeOffset now)
    {
        ObserveGathering(now,true);
        if(ApproachWait(now) is {} approach)return approach;
        if(gatherHandoff.Holding)return gatherHandoff.Active?NodeWait:SettleWait;
        if((gatherHandoff.NeedsPause || gatherHandoff.ConfirmPause) && config.FleetGatherResumeCharacter==Player.ContentId)
            return PauseGatheringForFleet(gatheringPausedFor,now);
        return null;
    }

    private string? PauseGatheringForFleet(FleetWatch? watch,DateTimeOffset now)
    {
        ObserveGathering(now,true);
        if(ApproachWait(now) is {} approach)return approach;
        if(gatherHandoff.Holding)return gatherHandoff.Active?NodeWait:SettleWait;
        if(gatherHandoff.Owner==0)return "Waiting for the gathering character";
        if (!GatherBuddyLoaded()) return null;
        try
        {
            if (!AutoGatherEnabled())
            {
                // A due fleet can inherit a pause made by Ventures. Do not
                // restart gathering between closing the bell and departure.
                if(watch!=null && config.FleetGatherResumeCharacter==Player.ContentId)
                    gatheringPausedFor=watch;
                if(gatherHandoff.ConfirmPause)TraceGathering("Pause confirmed after node check");
                gatherHandoff.Released();
                return null;
            }
            if(!gatherHandoff.CanPause(now) || VisibleFollowAddon("SelectYesno"))return SettleWait;
            // Disabling AutoGather deletes a temporary gathering list owned by another routine.
            if(TemporaryGatheringWork() is {} temporary)return temporary;
            if (config.FleetGatherResumeCharacter != 0 && config.FleetGatherResumeCharacter != Player.ContentId)
                return "Waiting for the original gathering character";
            if(ApproachWait(now,true) is {} lastCheck)return lastCheck;
            // A failed IPC response can still have changed the plugin state.
            // Record the owner before sending, then confirm on the next poll.
            config.FleetGatherResumeCharacter = Player.ContentId;
            gatheringPausedFor = watch;
            gatherHandoff.Paused(now);
            TraceGathering("Pause requested");
            SaveConfiguration();
            EnableAutoGather(false);
            gatherApproach.Clear();nextApproachCheck=default;
            if (AutoGatherEnabled()) return "Waiting for GatherBuddy Reborn to pause";
            PrintEquinox(watch==null?"GatherBuddy Reborn paused for Auto Ventures.":"GatherBuddy Reborn paused for Always ON Submarines.");
            return SettleWait;
        }
        catch (Exception) { return "Waiting for GatherBuddy Reborn to confirm its state"; }
    }

    private void RestoreFleetGathering(DateTimeOffset now)
    {
        if (gatherStorageTrip!=null || config.FleetGatherResumeCharacter==0 || now<gatherRestoreCheck ||
            !Player.IsLoaded || !GatheringHandoff.CanRestore(config.FleetGatherResumeCharacter,Player.ContentId,
                AtSummoningBell || bellExit.Active || now<transitionMenuNext,VentureBusy,
                gatheringPausedFor!=null && gatheringPausedFor==fleetWatch || fleetTour!=null || fleetRun!=null))return;
        gatherRestoreCheck = now.AddSeconds(3);
        if (FollowTransitionBusy() || !GatherBuddyLoaded() || character!=Player.ContentId ||
            now<characterReadyAt || assignedLogin!=null || titleLoginProbe.Active || TraderRunning ||
            WorkflowTravelActive() || ArtisanWorkActive || artisanPause!=null || ActiveSynthesis() ||
            VisibleFollowAddon("SelectYesno") || VisibleFollowAddon("Talk") || VisibleFollowAddon("SelectOk") ||
            Conditions[ConditionFlag.LoggingOut] || Conditions[ConditionFlag.BetweenAreas] ||
            Conditions[ConditionFlag.BetweenAreas51] || Conditions[ConditionFlag.InCombat] ||
            Conditions[ConditionFlag.BoundByDuty]) return;
        try
        {
            if(TemporaryGatheringWork()!=null)return;
            if (!AutoGatherEnabled()) EnableAutoGather(true);
            if (!AutoGatherEnabled()) return;
            config.FleetGatherResumeCharacter = 0;
            gatheringPausedFor = null;
            gatherHandoff.Released();
            TraceGathering("Resumed after route");
            SaveConfiguration();
            PrintEquinox("GatherBuddy Reborn resumed on your gathering character.");
        }
        catch (Exception) { /* Retry after the plugin or character finishes loading. */ }
    }
}
