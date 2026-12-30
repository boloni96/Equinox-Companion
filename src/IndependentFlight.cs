using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Hooking;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    // Native flight-input ABI documented by awgil/ffxiv_navmesh Movement/OverrideMovement.cs.
    // Adapter and navigation are implemented here; no vnavmesh plugin is required.
    [StructLayout(LayoutKind.Explicit,Size=0x18)]
    private struct NativeFlightInput {
        [FieldOffset(0)]public float Forward;[FieldOffset(4)]public float Left;
        [FieldOffset(8)]public float Up;[FieldOffset(12)]public float Turn;
    }
    private unsafe delegate void FlightInputRead(nint controller,NativeFlightInput* input);
    private Hook<FlightInputRead>? independentFlightHook;
    private readonly WalkingInputLease flightLease=new();
    private readonly GameFlightCollision flightCollision=new();
    private readonly WalkingRecoveryBudget flightRecovery=new();
    private FlightRouteSearch? flightSearch;
    private int flightEscapeCount;
    private bool flightUsedMap,flightMapRejected,flightCruiseSearch;
    private int flightPlanClimbs;
    private DateTimeOffset flightRecheckAt, flightGeometrySince;
    private Vector3? flightRecoveryPoint;
    private Vector3 checkedFlightStart,checkedFlightEnd;
    private DateTimeOffset checkedFlightAt;
    private bool usingCheckedFlight;
    private Vector3[]? flightPath;private int flightWaypoint;
    private Vector3 flightGoal,flightLanding,flightTarget;
    private float flightRange;private ulong flightCharacter;private uint flightTerritory;
    private DateTimeOffset flightStarted,flightActionAt,flightProgressAt;
    private string flightPhase="";private bool flightManual,flightFailed;
    private bool flightFinalApproach,flightUsingMemory,continuationUsingMemory;
    private DateTimeOffset retryFlightMemoryAt;
    private float flightRecoveryDistance;
    private FlightRouteSearch? RecallManualFlight(Vector3 position)
    {
        if(DateTimeOffset.UtcNow<retryFlightMemoryAt)return null;
        LoadIndependentRoutes();
        return FlightRouteSearch.Recall(independentSavedRoutes!,flightTerritory,position,flightGoal,flightCollision);
    }
    private int flightActions;private float? flightHeading;
    private readonly FlightWaypointProgress flightWaypointProgress=new();
    private bool FlightActive=>flightPhase.Length>0;
    private unsafe void IndependentFlightInput(nint controller,NativeFlightInput* input){
        independentFlightHook!.Original(controller,input);
        if(input==null||controller==0||flightLease.Check(DateTimeOffset.UtcNow)!=WalkingInputDecision.Allowed)return;
        if(!FlightNavigationPolicy.CanSupply(input->Forward,input->Left,input->Up,input->Turn)){flightManual=true;flightLease.Revoke();return;}
        try{
            if(!Conditions[ConditionFlag.InFlight]||Objects.LocalPlayer is not {} player||flightHeading is not {} heading)return;
            var cameras=CameraManager.Instance();var camera=cameras==null?null:(FFXIVClientStructs.FFXIV.Client.Game.Camera*)cameras->GetActiveCamera();if(camera==null)return;
            var legacy=MarketGameConfig.UiControl.TryGetUInt("MoveMode",out var mode)&&mode==1;
            var reference=legacy?camera->DirH+MathF.PI:player.Rotation;
            var delta=flightTarget-player.Position;
            if(usingCheckedFlight && !FlightNavigationPolicy.CanContinueChecked(player.Position,checkedFlightStart,checkedFlightEnd,DateTimeOffset.UtcNow-checkedFlightAt))return;
            var throughPoint=flightPhase=="cruise" && flightPath!=null &&  (flightWaypoint<flightPath.Length-1 || flightContinuation?.Path is {Length:>1});
            var axes=FlightNavigationPolicy.InputAxes(heading-reference,delta,throughPoint);
            input->Left=axes.X;input->Forward=axes.Z;input->Up=axes.Y;
        }catch{flightFailed=true;flightLease.Revoke();}
    }
    private void StopIndependentFlight(){
        flightCollision.Ceiling=null;Interlocked.Exchange(ref flightCeilingSignal,0);
        checkedFlightAt=default;usingCheckedFlight=false;flightLease.Revoke();independentFlightHook?.Disable();flightPhase="";ClearFlightContinuation();flightSearch=null;flightPath=null;flightRecoveryPoint=null;flightEscapeCount=flightPlanClimbs=0;flightMapRejected=flightUsedMap=false;flightHeading=null;flightManual=flightFailed=false;
    }
    private unsafe bool StartIndependentFlight(Vector3 goal,float range,DateTimeOffset now,bool requestedFlight,bool keepMount=false){
        var self=Objects.LocalPlayer;if(self==null)return false;
        if((!requestedFlight||CollisionRouteSearch.Horizontal(self.Position,goal)<=60)&&
            (!independentCollision.Ground(goal,out var landing)||!flightCollision.Clear(landing+Vector3.UnitY*4,landing)))return false;
        if(!Conditions[ConditionFlag.InFlight]&&!flightCollision.Clear(self.Position,self.Position+Vector3.UnitY*4))return false;
        StopIndependentWalk("Preparing flight");
        independentRide=keepMount;
        independentNavigationRun=Guid.NewGuid().ToString("N");
        independentGoal=flightGoal=goal;flightLanding=default;flightRange=range;flightCharacter=Player.ContentId;flightTerritory=Client.TerritoryType;
        independentCharacter=flightCharacter;independentTerritory=flightTerritory;independentArrived=false;independentLastWalkFailure=independentWalkFailure="";
        retryFlightMemoryAt=preferLevelCruiseUntil=flightRecheckAt=flightGeometrySince=default;flightUsingMemory=false;
        flightRecoveryDistance=Vector3.Distance(self.Position,goal);
        flightStarted=flightProgressAt=now;flightActionAt=default;flightActions=0;flightRecovery.Reset();flightWaypointProgress.Reset();
        flightPhase=Conditions[ConditionFlag.InFlight]?"plan":"mount";independentWalkStatus="Preparing flight · checking mount and take-off";return true;
    }
    private DateTimeOffset preferLevelCruiseUntil;
    private Vector3 CruiseDestination(Vector3 origin)
    {
        var horizontal=flightGoal-origin;
        horizontal.Y=0;
        var next=origin+Vector3.Normalize(horizontal)*40;
        if(DateTimeOffset.UtcNow<preferLevelCruiseUntil)return next;
        next.Y=MathF.Max(origin.Y,MathF.Min(origin.Y+12,flightGoal.Y+12));
        if(SurfaceMap is {} surface){
            for(var step=1;step<=5;step++)
                if(surface.Top(Vector3.Lerp(origin,next,step/5f)) is {} height)
                    next.Y=MathF.Max(next.Y,MathF.Min(origin.Y+32,height+6));
        }
        if(flightCollision.Ceiling is {} ceiling)next.Y=MathF.Min(next.Y,ceiling);
        return next;
    }

    // Plan from the end of the verified segment while its remaining points are flown.
    private FlightRouteSearch? flightContinuation;
    private bool continuationFinal, continuationMap, continuationUnavailable;
    private Vector3 continuationLanding;

    private void ClearFlightContinuation()
    {
        flightContinuation=null;
        continuationUnavailable=false;
    }

    private void PrepareFlightContinuation(Vector3 end)
    {
        if (continuationUnavailable) return;
        if (flightContinuation==null)
        {
            continuationUsingMemory=false;
            if(RecallManualFlight(end) is {} learned){
                flightContinuation=learned;continuationFinal=continuationMap=false;continuationUsingMemory=true;return;
            }
            continuationFinal=CollisionRouteSearch.Horizontal(end,flightGoal)<=60;
            Vector3 next;
            if (continuationFinal)
            {
                if (!independentCollision.Ground(flightGoal,out continuationLanding) ||
                    !flightCollision.Clear(FlightNavigationPolicy.LandingApproach(continuationLanding,flightCollision.Ceiling),continuationLanding))
                {
                    // Retry the landing survey when its terrain is closer.
                    continuationUnavailable=true;
                    return;
                }
                next=FlightNavigationPolicy.LandingApproach(continuationLanding,flightCollision.Ceiling);
            }
            else next=CruiseDestination(end);
            IFlightCollision planner=flightCollision;
            continuationMap=!continuationFinal && !flightMapRejected && SurfaceMap!=null;
            if (continuationMap) planner=SurfaceMap!;
            flightContinuation=new(planner,end,next,!continuationFinal);
        }
        flightContinuation.Advance(milliseconds:1,budget:32);
        if (flightContinuation.Error.Length>0 || (!continuationFinal && flightContinuation.Path==null && flightContinuation.Expanded>=512))
        {
            flightContinuation = continuationFinal ? null : FlightRouteSearch.LocalCruise(flightCollision, end, flightGoal);
            continuationMap = false;
            continuationUnavailable = flightContinuation == null;
        }
    }

    private sealed class FlightRouteBlocked(string reason):InvalidOperationException(reason) { }
    private unsafe void TickIndependentFlight(DateTimeOffset now){
        flightLease.Revoke();independentMoving=false;usingCheckedFlight=false;
        try{
            if(!Player.IsLoaded||Player.ContentId!=flightCharacter||Client.TerritoryType!=flightTerritory)throw new InvalidOperationException("Flight stopped: character or territory changed.");
            if(now-flightStarted>TimeSpan.FromMinutes(10))throw new FlightRouteBlocked("Flight timed out.");
            if(Conditions[ConditionFlag.InCombat])throw new InvalidOperationException("Flight stopped for combat.");
            if(Conditions[ConditionFlag.BoundByDuty])throw new InvalidOperationException("Flight stopped on entering a duty.");
            if(Conditions[ConditionFlag.Diving])throw new InvalidOperationException("Flight stopped while diving.");
            if(IndependentOtherTravelBusy())throw new InvalidOperationException("Another travel operation started during flight.");
            if(flightFailed)throw new InvalidOperationException("Flight input callback failed; input released.");
            if(QuestManualMovementHeld(now)||flightManual){
                checkedFlightAt=default;ClearFlightContinuation();flightManual=false;flightProgressAt=now;flightPath=null;flightSearch=null;flightHeading=null;
                if(Conditions[ConditionFlag.InFlight])flightPhase="plan";
                independentWalkStatus="Flight paused for your movement · resumes when released";return;
            }
            if(HelperInCutscene()||IndependentMovementWindow()||Conditions[ConditionFlag.OccupiedInEvent]||Conditions[ConditionFlag.OccupiedInQuestEvent]||Conditions[ConditionFlag.Casting]||WaitingOnTextEntry(now,ChatWait.Flight)){flightProgressAt=now;independentWalkStatus="Flight waiting for the game";return;}
            var self=Objects.LocalPlayer;if(self==null)return;
            var action=ActionManager.Instance();if(action==null)return;
            if(flightPhase=="mount"){
                if(Conditions[ConditionFlag.Mounted]){flightPhase="takeoff";flightActions=0;flightActionAt=default;return;}
                independentWalkStatus="Mounting for flight";
                if(now<flightActionAt)return;
                if(action->GetActionStatus(ActionType.GeneralAction,9)!=0){
                    if(now-navigationArrivalReadyAt<TimeSpan.FromSeconds(10)){
                        independentWalkStatus="Waiting for mounting to become available after teleport";
                        flightActionAt=now.AddMilliseconds(250);
                        return;
                    }
                    throw new FlightRouteBlocked("Mounting is unavailable here.");
                }
                if(flightActions++>=3)throw new FlightRouteBlocked("Mounting was not confirmed.");
                action->UseAction(ActionType.GeneralAction,9);flightActionAt=now.AddSeconds(5);return;
            }
            if(flightPhase=="takeoff"){
                if(Conditions[ConditionFlag.InFlight]){flightPhase="plan";flightActionAt=default;return;}
                if(!Control.CanFly)throw new FlightRouteBlocked("Flight is not unlocked or allowed here.");
                independentWalkStatus="Taking off · waiting for flight confirmation";
                if(now<flightActionAt)return;if(flightActions++>=3)throw new FlightRouteBlocked("Take-off was not confirmed.");
                action->UseAction(ActionType.GeneralAction,2);flightActionAt=now.AddSeconds(1);return;
            }
            if(flightPhase=="dismount"){
                if(Conditions[ConditionFlag.InFlight])throw new InvalidOperationException("Landing is not confirmed; dismount was not requested.");
                if(!Conditions[ConditionFlag.Mounted]){var goal=flightGoal;StopIndependentFlight();independentWalkStatus="Landed · continuing on foot";return;}
                if(now<flightActionAt)return;if(flightActions++>=3)throw new InvalidOperationException("Dismounting was not confirmed.");
                if(action->GetActionStatus(ActionType.GeneralAction,23)==0)action->UseAction(ActionType.GeneralAction,23);flightActionAt=now.AddSeconds(2);return;
            }
            if(!Conditions[ConditionFlag.InFlight]){
                if(flightPhase=="land"&&FlightNavigationPolicy.Arrived(self.Position,flightLanding,1.5f)){
                    if(independentRide){
                        StopIndependentFlight();independentWalkStatus="Landed · checking the remaining approach";return;
                    }
                    flightPhase="dismount";flightActionAt=default;flightActions=0;return;
                }
                throw new FlightRouteBlocked("Flight ended before the landing point was reached.");
            }
            if(Interlocked.Exchange(ref flightCeilingSignal,0)!=0 && flightPhase is ("cruise" or "plan")){
                var previousCeiling=flightCollision.Ceiling;
                flightCollision.Ceiling=MathF.Min(previousCeiling??self.Position.Y,self.Position.Y);
                if(previousCeiling==null || flightTarget.Y>self.Position.Y+.1f){
                    flightMapRejected=true;
                    flightUsedMap=flightUsingMemory=false;
                    checkedFlightAt=default;flightHeading=null;
                    ClearFlightContinuation();flightRecoveryPoint=null;flightSearch=null;flightPath=null;
                    flightPhase="plan";flightProgressAt=now;flightRecheckAt=default;
                    RecordTravelPrompt("Flight altitude limit",new{run=independentNavigationRun,logMessageId=FlightCeilingMessage,
                        ceiling=flightCollision.Ceiling,action="Replan at or below this altitude"});
                }
            }
            if(!GameWalkingCollision.Available())throw new CollisionGeometryLoadingException();
            flightGeometrySince=default;
            if(now<flightRecheckAt){flightProgressAt=now;return;}
            if(flightPhase=="plan"){
                ClearFlightContinuation();
                if(flightSearch==null){
                    flightUsingMemory=false;
                    if(flightRecoveryPoint==null && RecallManualFlight(self.Position) is {} learned){
                        flightSearch=learned;flightFinalApproach=flightUsedMap=false;
                        flightUsingMemory=flightCruiseSearch=true;
                        RecordTravelPrompt("Reusing manual flight path",new{run=independentNavigationRun,territory=flightTerritory,points=learned.Path!.Length});
                    }
                }
                if(flightSearch==null){
                    // Distant terrain can be outside the loaded collision scene after teleport.
                    var deltaToGoal=flightGoal-self.Position;
                    var horizontal=new Vector3(deltaToGoal.X,0,deltaToGoal.Z);
                    flightFinalApproach=horizontal.Length()<=60;
                    var cruise=!flightFinalApproach && flightRecoveryPoint==null;
                    Vector3 next;
                    if(flightRecoveryPoint is {} escape){next=escape;flightFinalApproach=false;flightRecoveryPoint=null;}
                    else if(flightFinalApproach){
                        if(!independentCollision.Ground(flightGoal,out flightLanding)||!flightCollision.Clear(FlightNavigationPolicy.LandingApproach(flightLanding,flightCollision.Ceiling),flightLanding))
                            throw new FlightRouteBlocked("No clear landing at the quest destination.");
                        next=FlightNavigationPolicy.LandingApproach(flightLanding,flightCollision.Ceiling);
                    }else{
                        next=CruiseDestination(self.Position);
                    }
                    IFlightCollision planner=flightCollision;
                    flightUsedMap=cruise && !flightMapRejected && SurfaceMap!=null;
                    if(flightUsedMap) planner=SurfaceMap!;
                    flightCruiseSearch=cruise;
                    flightSearch=new(planner,self.Position,next,cruise);
                }
                flightSearch.Advance();independentLastExpanded=flightSearch.Expanded;independentWalkStatus=$"Calculating flight corridor · {flightSearch.Expanded} areas checked";
                if(flightUsedMap && flightSearch.Path==null && (flightSearch.Expanded>=512 || flightSearch.Error.Length>0)){
                    flightMapRejected=true;flightSearch=null;return;
                }
                if (flightCruiseSearch && flightSearch.Path == null &&
                    (flightSearch.Error.Length > 0 || flightSearch.Expanded >= 512) &&
                    FlightRouteSearch.LocalCruise(flightCollision, self.Position, flightGoal) is {} local)
                {
                    flightSearch = local;
                    RecordTravelPrompt("Flight taking a short forward corridor", new { territory = flightTerritory,
                        start = FollowTravelPosition.From(self.Position), end = FollowTravelPosition.From(local.Path![^1]) });
                }
                if(flightSearch.Path==null && (flightSearch.Error.Length>0 || flightCruiseSearch && flightSearch.Expanded>=512)){
                    // A tight take-off can exhaust the four-yalm search lattice immediately.
                    // Move along a measured escape segment and plan again from its actual endpoint.
                    Vector3[] offsets=[new(0,6,0),new(4,4,0),new(-4,4,0),new(0,4,4),new(0,4,-4),
                        new(0,2,0),new(2,1,0),new(-2,1,0),new(0,1,2),new(0,1,-2)];
                    var escape=offsets.FirstOrDefault(offset=>flightCollision.Clear(self.Position,self.Position+offset));
                    if(escape==Vector3.Zero && flightRecovery.Try(self.Position)){
                        flightSearch=null;flightRecheckAt=now.AddMilliseconds(750);
                        independentWalkStatus="Rechecking flight clearance from the current position";
                        return;
                    }
                    if(flightPlanClimbs>=4 || escape==Vector3.Zero)
                        throw new FlightRouteBlocked("Flight could not find a clear corridor or another safe detour.");
                    flightPlanClimbs++;
                    flightRecoveryPoint=self.Position+escape;
                    flightSearch=null;
                    independentWalkStatus="Flight corridor blocked · taking a checked detour";
                    return;
                }
                if(flightSearch.Path!=null && flightCruiseSearch) flightPlanClimbs=0;
                if(flightSearch.Error.Length>0)throw new FlightRouteBlocked(flightSearch.Error);
                if(flightSearch.Path==null)return;flightPath=flightSearch.Path;flightWaypoint=1;flightSearch=null;flightPhase="cruise";flightWaypointProgress.Reset();flightProgressAt=now;
            }
            if(flightPhase=="cruise"){
                if (!flightFinalApproach && flightCruiseSearch && flightPath is {Length:>1} current)
                {
                    PrepareFlightContinuation(current[^1]);
                    if (flightContinuation?.Path is {Length:>1} next &&
                        flightWaypoint>=current.Length-1 && Vector3.DistanceSquared(self.Position,current[^1])<=16 &&
                        FlightRouteSearch.JoinCruise(self.Position,next,flightCollision) is {} connected)
                    {
                        flightPath=connected;
                        flightWaypoint=1;
                        flightFinalApproach=continuationFinal;
                        flightCruiseSearch=!continuationFinal;
                        flightUsedMap=continuationMap;flightUsingMemory=continuationUsingMemory;
                        if (continuationFinal) flightLanding=continuationLanding;
                        ClearFlightContinuation();
                    }
                }
                while(flightPath!=null&&flightWaypoint<flightPath.Length&&Vector3.Distance(self.Position,flightPath[flightWaypoint])<1)flightWaypoint++;
                if(flightPath==null||flightWaypoint>=flightPath.Length){
                    if (flightContinuation!=null && flightContinuation.Path==null)
                    {
                        independentWalkStatus="Checking the next flight corridor";
                        return;
                    }
                    flightPhase=flightFinalApproach?"land":"plan";flightProgressAt=now;return;}
                // Look ahead only across a fully clear body-width chord.
                while(flightWaypoint+1<flightPath.Length&&Vector3.Distance(self.Position,flightPath[flightWaypoint+1])<=7.8f&&
                    flightCollision.Clear(self.Position,flightPath[flightWaypoint+1]))flightWaypoint++;
                flightTarget=FlightRouteSearch.LiveTarget(self.Position,flightPath[flightWaypoint]);independentWalkStatus=$"{(flightUsingMemory?"Following manual flight":"Flying")} · point {flightWaypoint}/{flightPath.Length-1}";
            }else {flightTarget=flightLanding;independentWalkStatus="Landing · checking ground contact";}
            var progressTarget=flightPhase=="cruise"?flightPath![flightWaypoint]:flightLanding;
            if(flightWaypointProgress.Advanced(self.Position,progressTarget))flightProgressAt=now;
            var remainingDistance=Vector3.Distance(self.Position,flightGoal);
            if(remainingDistance+8<=flightRecoveryDistance){
                flightRecoveryDistance=remainingDistance;flightEscapeCount=0;flightRecovery.Reset();
            }
            var legClear=flightCollision.Clear(self.Position,flightTarget);
            if(!legClear || now-flightProgressAt>TimeSpan.FromSeconds(4)){
                if(legClear && flightPhase=="cruise" && !flightFinalApproach &&
                    FlightNavigationPolicy.StalledClimb(self.Position,flightTarget))
                    preferLevelCruiseUntil=now.AddSeconds(12);
                checkedFlightAt=default;
                RecordTravelPrompt("Flight leg rejected",new{run=independentNavigationRun,phase=flightPhase,
                    start=FollowTravelPosition.From(self.Position),target=FollowTravelPosition.From(flightTarget),
                    reason=flightCollision.LastProbe.Length==0?"No movement progress":flightCollision.LastProbe,
                    hit=flightCollision.LastHit is {} hit?FollowTravelPosition.From(hit):null,flightUsedMap,flightUsingMemory});
                if(flightUsingMemory){
                    retryFlightMemoryAt=now.AddSeconds(10);flightUsingMemory=false;
                    ClearFlightContinuation();flightPath=null;flightPhase="plan";flightProgressAt=now;return;
                }
                if(flightUsedMap){
                    flightMapRejected=true;flightUsedMap=false;flightPath=null;flightPhase="plan";
                    flightProgressAt=now;return;
                }
                if(flightPhase=="land")throw new FlightRouteBlocked("Landing corridor became blocked; flight input released.");
                if(!flightRecovery.Try(self.Position))throw new FlightRouteBlocked("Flight remained blocked after four route checks.");
                // Gain clearance before attempting the same horizontal corridor again.
                if(flightEscapeCount>=4)throw new FlightRouteBlocked("Could not reconnect the flight corridor after four clearance detours.");
                if (!flightFinalApproach && FlightRouteSearch.LocalCruise(flightCollision,self.Position,flightGoal)?.Path is {} corridor)
                    flightRecoveryPoint=corridor[^1];
                else foreach(var offset in new[]{new Vector3(0,6,0),new Vector3(4,4,0),new Vector3(-4,4,0),new Vector3(0,4,4),new Vector3(0,4,-4)}){
                    if(!flightCollision.Clear(self.Position,self.Position+offset))continue;
                    flightRecoveryPoint=self.Position+offset;flightEscapeCount++;break;
                }
                if(flightRecoveryPoint==null)flightRecheckAt=now.AddMilliseconds(750);
                ClearFlightContinuation();flightPath=null;flightSearch=null;flightPhase="plan";flightProgressAt=now;return;
            }
            var delta=flightTarget-self.Position;var desired=MathF.Atan2(delta.X,delta.Z);
            // Flight input controls velocity directly. Blending an old heading
            // around a close waypoint can keep the mount orbiting outside reach.
            flightHeading=desired;
            checkedFlightStart=self.Position;
            checkedFlightEnd=flightTarget;
            checkedFlightAt=now;
            if(!TryMovementInput(ActivateFlightInput,flight:true)){flightProgressAt=now;return;}
            flightLease.Arm(DateTimeOffset.UtcNow);independentMoving=independentPositionChanged=true;
        }catch(CollisionGeometryLoadingException){
            flightLease.Revoke();independentMoving=false;flightProgressAt=now;
            if(flightGeometrySince==default){
                flightGeometrySince=now;
                RecordTravelPrompt("Flight waiting for terrain",new{run=independentNavigationRun,phase=flightPhase});
            }
            // Keep the search and the checked section across transient scene loads.
            // Only the untraveled part of the last live body sweep can supply input.
            if(flightPhase=="cruise" && Objects.LocalPlayer is {} pilot &&
                FlightNavigationPolicy.CanContinueChecked(pilot.Position,checkedFlightStart,checkedFlightEnd,now-checkedFlightAt)){
                flightTarget=checkedFlightEnd;
                var onward=flightTarget-pilot.Position;
                flightHeading=MathF.Atan2(onward.X,onward.Z);
                usingCheckedFlight=true;flightLease.Arm(now);independentMoving=true;
                independentWalkStatus="Flying along checked corridor while terrain loads";
            }else independentWalkStatus="Flight waiting for terrain to load";

        }catch(FlightRouteBlocked e) when(CanRerouteVenture()){
            RerouteVenture(now,e.Message,flight:true);
        }catch(Exception e){
            RecordTravelPrompt("Flight stopped", new { run=independentNavigationRun, phase=flightPhase,
                position=Objects.LocalPlayer is {} player ? FollowTravelPosition.From(player.Position) : null,
                goal=FollowTravelPosition.From(flightGoal), flightWaypoint, flightPlanClimbs, flightEscapeCount,
                expanded=flightSearch?.Expanded, reason=e.Message });
            RememberStoppedRoute(e.Message);StopIndependentFlight();independentWalkFailure=independentLastWalkFailure=independentWalkStatus=e.Message;Log.Warning(e,"Independent flight stopped");}
    }
}
