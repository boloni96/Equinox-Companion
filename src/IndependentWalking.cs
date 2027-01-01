using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Dalamud.Hooking;
using Dalamud.Game.ClientState.Conditions;
using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private DateTimeOffset groundDismountSince, groundDismountNext;
    private bool independentRide;
    private uint independentQuestTargetId;
    private Vector3[]? recordedLeg;
    private string recordedLegLabel="";
    private bool OnRecordedLeg=>recordedLeg!=null && independentPath==recordedLeg;
    private unsafe bool WaitForGroundDismount(DateTimeOffset now)
    {
        if(!Conditions[ConditionFlag.Mounted]){
            groundDismountSince=groundDismountNext=default;
            return false;
        }
        independentLease.Revoke();
        independentMoving=false;
        independentWalkStatus="Dismounting for the next action";
        if(Conditions[ConditionFlag.InFlight] || Conditions[ConditionFlag.Diving])
            throw new InvalidOperationException("Ground approach requires a confirmed landing.");
        if(groundDismountSince==default)groundDismountSince=now;
        if(now-groundDismountSince>TimeSpan.FromSeconds(12))
            throw new InvalidOperationException("The game did not confirm dismounting for the ground approach.");
        if(now>=groundDismountNext && !Conditions[ConditionFlag.MountOrOrnamentTransition] &&
            !Conditions[ConditionFlag.BetweenAreas] && !Conditions[ConditionFlag.BetweenAreas51] &&
            !Conditions[ConditionFlag.InCombat] && !Conditions[ConditionFlag.BoundByDuty] && !Conditions[ConditionFlag.Casting]){
            var action=FFXIVClientStructs.FFXIV.Client.Game.ActionManager.Instance();
            if(action!=null && action->GetActionStatus(FFXIVClientStructs.FFXIV.Client.Game.ActionType.GeneralAction,23)==0)
                action->UseAction(FFXIVClientStructs.FFXIV.Client.Game.ActionType.GeneralAction,23);
            groundDismountNext=now.AddSeconds(2);
        }
        return true;
    }
    private DateTimeOffset navigationArrivalReadyAt;
    private const string ArrivalWaitStatus="Waiting for teleport arrival before navigating";

    private unsafe bool NavigationArrivalPending(DateTimeOffset now)
    {
        var loading=Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51];
        if(!loading && Player.IsLoaded){
            var teleport=Telepo.Instance();
            loading=teleport!=null && teleport->ActiveTeleportRequest;
        }
        if(loading) navigationArrivalReadyAt=now.AddSeconds(1);
        return loading || now<navigationArrivalReadyAt;
    }

    private CollisionRouteSearch? independentSearch;
    private NavigationSearchDiagnostic? independentLastSearchDiagnostic;
    private EntranceForwardProgress? independentEntranceForward;
    private readonly GameWalkingCollision independentCollision=new();
    private readonly WalkingGroundReadiness independentGroundReadiness=new();
    private unsafe delegate void GroundMovementRead(nint controller,float* left,float* forward,float* turn,byte* strafe,byte* flags,byte additive);
    private delegate byte GroundMovementEnabled(nint controller);
    private Hook<GroundMovementRead>? independentForwardHook;
    private GroundMovementEnabled? independentGroundEnabled1,independentGroundEnabled2;
    private Vector3 independentGoal,independentPrevious,independentLastProgress;
    private Vector3[]? independentPath;
    private int independentWaypoint,independentReplans;
    private const int MaxRouteRetries = 3;
    private int independentRouteRetries;
    private DateTimeOffset independentRetryAt;
    private sealed class WalkingRouteException(string message,bool searchFailed=false) : InvalidOperationException(message)
    {
        public bool SearchFailed { get; }=searchFailed;
    }
    private readonly WalkingRecoveryBudget independentRecovery=new();
    private readonly List<Vector3> independentWalkedPoints=[];
    private ulong independentCharacter;
    private uint independentTerritory;
    private float independentRange;
    private Vector2 independentAxes;
    private float independentSpeed=1;
    private DateTimeOffset independentFacingAt;
    private bool independentFacingOnly,independentLegacyMode;
    private bool independentGameGateBlocked;
    private DateTimeOffset independentGatePauseSince;
    private Vector3[]? independentPendingPath;
    private float? independentHeading;
    private DateTimeOffset independentSteeringAt;
    private int independentLastRoutePoints,independentLastExpanded;
    private double independentPlanningSeconds;
    private readonly NavigationPhaseTimer independentPhaseTimer=new();
    private bool independentNearbyApproach,independentGeometryOnly,independentInteractionRegion,independentObjectRangeArrival;
    private readonly List<Vector3> independentBlockedTargets=[];
    private readonly RecentWalkingBlocks independentRecentBlocks=new();
    private bool independentBacktracking,independentFullRoute,independentWaitForCompletion;
    private readonly List<Vector3> independentRetreats=[];
    private DateTimeOffset independentBacktrackUntil;
    private int shortTargetCandidate = ShortTargetApproach.CandidateCount;
    private bool independentEscortWaypoint;
    private bool ElevatedHousingWalk(Vector3 start,Vector3 goal)=>
        (roundWalking || nativeHousingTrip is { Stage:10 }) &&
        NavigationStreetCorridors.NeedsHousingDetour(Client.TerritoryType,start,goal);

    private bool VisiblePlotApproach(Vector3 p,Vector3 placard,float range)=>
        InteractionApproachPolicy.WithinDistance(p,placard,range) &&
        MathF.Abs(p.Y-placard.Y)<=3 && independentCollision.InteractionVisible(p,placard);

    private CollisionRouteSearch CreateIndependentSearch(Vector3 start,Vector3 goal,float range){
        independentWaitForCompletion=false;
        var housingRetry=ElevatedHousingWalk(start,goal)?independentRouteRetries:0;
        var street=independentGeometryOnly||independentFullRoute||housingRetry>0?null:NavigationStreetCorridors.Guide(Client.TerritoryType,start,goal);
        if(street!=null)RecordTravelPrompt("Navigation street corridor",new{run=independentNavigationRun,territory=Client.TerritoryType,points=street.Select(FollowTravelPosition.From).ToArray(),source="Known housing street corridor · every step requires native geometry validation"});
        var target=independentInteractionRegion&&independentInteractionTarget!=0?Objects.FirstOrDefault(x=>x.GameObjectId==independentInteractionTarget):null;
        var targetPosition=target?.Position;var limit=target==null?0:InteractionLimit(target)-.25f;
        Func<Vector3,bool>? arrival=targetPosition is {} position?p=>InteractionApproachPolicy.WithinDistance(p,position,limit)&&independentCollision.InteractionVisible(p,position):null;
        if(independentEscortWaypoint)arrival=p=>CollisionRouteSearch.Horizontal(p,goal)<=range && MathF.Abs(p.Y-goal.Y)<=1.2f;
        if(independentObjectRangeArrival)arrival=p=>ObjectApproachReached(p,goal,range);
        // The live housing step accepts any visible placard approach. Avoid
        // routing around a fence to an exact point chosen from the distant shard.
        if(arrival==null && (street!=null || housingRetry>0) && nativeHousingTrip is { Stage:10, ShardOnly:0 } trip){
            var placard=trip.Geometry.Result.Placards[trip.Plot-1];
            arrival=p=>VisiblePlotApproach(p,placard,4.25f);
        }
        var surface = independentEscortWaypoint ? null : SurfaceMap;
        // A fresh search from the same shard should not replay an identical
        // blocked map line four times. Try the floor mesh without map bias,
        // then prioritize finer edge probes with and without road guidance.
        bool unlock=OwnedVentureQuest!=null;
        var recovery=ActiveVentureRecovery(goal);
        int unlockRetry=recovery?.Strategy??(unlock?independentRouteRetries:0);
        // Vary the grid as well as the guide after repeated failures in place.
        // A real move starts a fresh series and still prefers saved walks.
        int stationary=recovery?.FailuresHere(start)??0;
        if(stationary>=4 && stationary%2==0)surface=null;
        bool differentLevels=unlock && !independentEscortWaypoint && !independentGeometryOnly &&
            (range>=1 && MathF.Abs(start.Y-goal.Y)>=2 && CollisionRouteSearch.Horizontal(start,goal) is >=12 and <=90 ||
             recovery!=null && CollisionRouteSearch.Horizontal(start,goal) is >=5 and <=240);
        // The receptionist can be outside object range at the shard. Use the
        // journal marker's ordinary arrival rule until the NPC can be targeted.
        // Only IndependentQuestRuntime can initiate the actual conversation.
        if(unlock && arrival==null && range>=1)
            arrival=p=>CollisionRouteSearch.Horizontal(p,goal)<=range && MathF.Abs(p.Y-goal.Y)<=1.2f;
        // A continuous line on the map can go over the street instead of
        // joining it. Probe actual floors first, then change the search on retry.
        float probe=differentLevels?unlockRetry switch{0=>recovery==null?1.25f:1.5f,2=>.85f,3=>1f,_=>0}:0;
        // The city map can lead into the side of the Flame Barracks stairs.
        // Try a complete ground-checked climb before the usual road search.
        // A nearby door still uses the short, visible interaction approach.
        if(target!=null && ventureRun is {Stage:VStage.Wardrobe,Wardrobe:{Leaving:false} visit} &&
            VentureRewardPolicy.Barracks(visit.Company)?.ProbeClimb(Client.TerritoryType,target.BaseId,
                goal.Y-start.Y,CollisionRouteSearch.Horizontal(start,goal))==true)
        {
            probe=1.25f;
            RecordTravelPrompt("Barracks entrance climb",new{run=independentNavigationRun,target.BaseId,probe});
        }
        bool ignoreRoads=independentGeometryOnly || unlockRetry is 1 or 3 || differentLevels && unlockRetry==0;
        // Change the search after a stationary housing failure. Probe the
        // actual floors, try an unbiased surface route, then a finer probe.
        if(housingRetry>0){
            probe=housingRetry switch{1=>1.25f,3=>.85f,_=>0};
            ignoreRoads=true;
        }
        var road = ignoreRoads ? null : independentRoadGuide;
        var crossing=differentLevels || housingRetry>0 || (street!=null && ElevatedHousingWalk(start,goal)) ||
            surface?.CrossesStackedSurfaces(start,goal,street??(ignoreRoads?null:independentRoadRoute?.Points))==true;
        float spacing=independentBlockedTargets.Count>0 && Vector3.Distance(start,goal)<12 ? .5f :
            stationary<4 ? 1f : stationary%2==0 ? .75f : 1.25f;
        float priority=stationary<4 ? 4f : 1.5f+stationary%5*.5f;
        if(differentLevels)RecordTravelPrompt("Venture route between floors",new{run=independentNavigationRun,
            attempt=unlockRetry+1,stationary,spacing,priority,probe,ignoreRoads,surfaceReady=surface!=null});
        if(housingRetry>0)RecordTravelPrompt("Housing route between floors",new{run=independentNavigationRun,
            attempt=housingRetry+1,probe,ignoreRoads,surfaceReady=surface!=null});
        return new(new AvoidStalledTargets(new GameWalkingCollision(cacheGround:true,roadGuide:road),independentBlockedTargets.ToArray()),
            start,goal,range,spacing,heuristicWeight:priority,
            roads:ignoreRoads||independentFullRoute?null:independentRoadRoute,streetGuide:street,layeredCrossing:crossing,
            geometryGuide:surface==null?null:blocked=>surface.FloorGuide(start,goal,road==null?null:road.Penalty,blocked),
            arrival:arrival,narrowApproach:unlockRetry>=2 || independentGeometryOnly&&Vector3.Distance(start,goal)<=30,
            floorProbeStride:probe);
    }
    private bool ObjectApproachReached(Vector3 position,Vector3 target,float range)=>InteractionApproachPolicy.WithinDistance(position,target,range)&&independentCollision.InteractionVisible(position,target)&&!CollisionRouteSearch.HasStackedFloors(independentCollision,position,target);
    private bool IndependentTraversableConnector(Vector3 from,Vector3 to)=>AvoidStalledTargets.ClearOfBlocked(from,to,independentBlockedTargets)&&independentCollision.Traverse(from,to);
    private bool IndependentClearConnector(Vector3 from,Vector3 to)=>AvoidStalledTargets.ClearOfBlocked(from,to,independentBlockedTargets)&&independentCollision.ComfortableTraverse(from,to);
    private bool independentMoving,independentArrived,independentDirectOnly;
    private DateTimeOffset independentPulseUntil,independentSince,independentPlanningSince,independentProgressAt,independentCollisionAt;
    private int independentCheckedWaypoint=-1,independentInputReads,independentInputOverrides;
    private string independentNavigationRun="";
    private readonly WalkingInputLease independentLease=new();
    private readonly WalkingInputYield independentInputYield=new();
    private bool independentInputPaused;
    private Vector3 independentConflictingAxes;
    private int independentNativeGateRejects,independentNativeManualReads,independentNativeExceptions;
    private int independentForwardReads,independentExpiredReads,independentInactiveReads;
    private bool independentPositionChanged;
    private string independentInputBlock="",independentLastWalkFailure="";
    private string independentWalkStatus="Idle",independentWalkFailure="";
    private readonly QuestMovementPause questMovementPause=new();
    private bool independentUserPaused,independentSupportPaused;
    private bool QuestOwnsMovement=>independentQuestId!=0||nativeEventActive||eventAccountActive;
    private bool OwnsGuidedWalk(VRun run)=>OwnsVentureLeg(run.WalkRun,independentNavigationRun,run.Owner,independentCharacter);
    private bool AllowManualSteering=>QuestOwnsMovement || WatchingFleetMovement || GearWalking ||
        ventureRun is {Walking:true,CanGuideWalk:true} run && (run.CleanupWalk || OwnsGuidedWalk(run));
    private bool QuestManualMovementHeld(DateTimeOffset now)=>questMovementPause.Observe(now,FollowMovementKeysHeld());
    private unsafe void IndependentGroundInput(nint controller,float* left,float* forward,float* turn,byte* strafe,byte* flags,byte additive)
    {
        independentForwardHook!.Original(controller,left,forward,turn,strafe,flags,additive);
        independentInputReads++;
        if(controller==0||left==null||forward==null||turn==null||additive!=0)return;
        independentForwardReads++;
        if(AllowManualSteering&&!WalkingInputLease.CanSupplyGround(*left,*forward,*turn)){
            questMovementPause.Observe(DateTimeOffset.UtcNow,true);
            independentLease.Revoke();return;
        }
        var decision=independentLease.Check(DateTimeOffset.UtcNow);
        if(decision==WalkingInputDecision.Expired){independentExpiredReads++;independentInputBlock="Movement pulse expired";return;}
        if(decision==WalkingInputDecision.Inactive){independentInactiveReads++;return;}
        try{
            // Respect the game's native movement gates and any real/other-plugin input.
            var enabled=independentGroundEnabled1!(controller)!=0&&independentGroundEnabled2!(controller)!=0;
            independentGameGateBlocked=!enabled;
            if(!enabled){independentNativeGateRejects++;independentInputBlock="Game movement is temporarily disabled";return;}
            if(!WalkingInputLease.CanSupplyGround(*left,*forward,*turn)){
                independentNativeManualReads++;independentInputBlock="Another movement input has priority";
                independentConflictingAxes=new(*left,*forward,*turn);independentInputYield.Conflict(DateTimeOffset.UtcNow);
                independentLease.Revoke();return;
            }
            // Apply direction relative to the current control mode; never rotate the camera.
            var player=Objects.LocalPlayer;if(player==null||independentHeading is not {} heading)return;
            var cameras=CameraManager.Instance();var camera=cameras==null?null:(FFXIVClientStructs.FFXIV.Client.Game.Camera*)cameras->GetActiveCamera();
            if(camera==null)return;
            var legacy=MarketGameConfig.UiControl.TryGetUInt("MoveMode",out var mode)&&mode==1;
            independentLegacyMode=legacy;
            if(legacy){
                var reference=camera->DirH+MathF.PI;
                independentAxes=WalkingSteering.HeadingAxes(heading,reference,independentSpeed);
                independentFacingOnly=false;independentFacingAt=default;
            }else{
                // Turn visually without suppressing speed or moving along the
                // old facing. Project the checked direction into current controls.
                // All game/manual-input checks above still take priority.
                var now=DateTimeOffset.UtcNow;
                var dt=independentFacingAt==default?1f/60:(float)(now-independentFacingAt).TotalSeconds;
                independentFacingAt=now;
                var facing=WalkingSteering.SmoothHeading(player.Rotation,heading,dt);
                ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)player.Address)->SetRotation(facing);
                independentFacingOnly=false;
                independentAxes=WalkingSteering.HeadingAxes(heading,player.Rotation,independentSpeed);
            }
            independentInputYield.Clear();
            *left=independentAxes.X;*forward=independentAxes.Y;independentInputOverrides++;independentInputBlock="";
        }catch(Exception e){independentNativeExceptions++;independentInputBlock=e.GetType().Name;independentLease.Revoke();}
    }
    private unsafe void EnsureIndependentGroundInput()
    {
        if(independentForwardHook!=null)return;
        // Native ABI/signature references: awgil/ffxiv_navmesh, Movement/OverrideMovement.cs.
        // Independently implemented ground-only adapter; no plugin dependency.
        if(!QuickLootScanner.TryScanText("E8 ?? ?? ?? ?? 84 C0 75 10 38 43 3C",out var gate1)||
           !QuickLootScanner.TryScanText("E8 ?? ?? ?? ?? 84 C0 75 03 88 47 3F",out var gate2))
            throw new InvalidOperationException("Game ground-movement checks are unavailable for this version.");
        independentGroundEnabled1=Marshal.GetDelegateForFunctionPointer<GroundMovementEnabled>(gate1);
        independentGroundEnabled2=Marshal.GetDelegateForFunctionPointer<GroundMovementEnabled>(gate2);
        independentForwardHook=Interop.HookFromSignature<GroundMovementRead>("E8 ?? ?? ?? ?? 80 7B 3E 00 48 8D 3D",IndependentGroundInput);
    }
    private void StopIndependentWalk(string reason="Stopped",bool resetFailure=false)
    {
        rescueAdjustment=null;
        independentRide=false;independentQuestTargetId=0;recordedLeg=null;
        groundDismountSince=groundDismountNext=default;
        shortTargetCandidate = ShortTargetApproach.CandidateCount;
        independentRetryAt = default;
        independentRouteRetries = 0;
        manualJoinAttempts.Clear();
        if(independentSearch!=null)independentLastSearchDiagnostic=independentSearch.DiagnosticSnapshot();
        if(independentSearch!=null||independentPath!=null||independentEntranceForward!=null)
            RecordTravelPrompt("Navigation ended",new{run=independentNavigationRun,reason,planning=independentSearch?.DiagnosticSnapshot()??independentLastSearchDiagnostic,goal=FollowTravelPosition.From(independentGoal),independentInputReads,independentInputOverrides,independentExpiredReads,independentInactiveReads,independentNativeGateRejects,independentNativeManualReads,independentReplans,independentPlanningSeconds,independentWalkStatus,controlMode=independentLegacyMode?"Legacy":"Standard",axes=new{x=independentAxes.X,y=independentAxes.Y},independentHeading,independentFacingOnly});
        if(independentSearch!=null||independentPath!=null||independentEntranceForward!=null)TraceKeyboundRun(independentNavigationRun,"navigation-stopped",reason,"companion-navigation",false);
        independentBacktracking=false;independentInteractionTarget=0;independentEntranceForward=null;independentGroundReadiness.Reset();independentSupportPaused=false;independentFacingAt=default;independentFacingOnly=false;
        StopIndependentFlight();
        ClearCrossing();
        independentManualOpening=false;independentUserPaused=false;independentGameGateBlocked=false;independentGatePauseSince=default;independentHeading=null;independentMoving=false;independentPulseUntil=default;independentLease.Revoke();independentForwardHook?.Disable();
        independentSearch=null;independentPath=null;independentPendingPath=null;independentArrived=false;independentDirectOnly=false;independentWalkStatus=reason;independentWalkFailure="";
        if(resetFailure)independentLastWalkFailure="";
    }
    private VentureRouteRecovery? ActiveVentureRecovery(Vector3 goal)=>
        OwnedVentureQuest is {Recovery:{} retry} visit &&
        retry.Matches(visit.Quest,independentSequence,independentStep,Client.TerritoryType,goal)?retry:null;

    private bool CanRerouteVenture()=>!independentDirectOnly && !independentEscortWaypoint &&
        !independentStepSent && !independentTravelOwned && nativeAethernetTrip==null &&
        OwnedVentureQuest is {Skip:false} && Player.IsLoaded && Player.ContentId==independentCharacter &&
        Client.TerritoryType==independentTerritory && Objects.LocalPlayer!=null;

    private void RerouteVenture(DateTimeOffset now,string reason,bool shortcut=false,bool flight=false)
    {
        var visit=OwnedVentureQuest!;
        var recovery=ActiveVentureRecovery(independentGoal)??new VentureRouteRecovery(visit.Quest,independentSequence,
            independentStep,independentTerritory,independentGoal);
        var start=Objects.LocalPlayer!.Position;
        recovery.Failed(now,start,shortcut,flight);
        visit.Recovery=recovery;
        visit.BlockedWalk=independentNavigationRun;
        visit.BlockedSequence=independentSequence;
        visit.RouteFailure=reason;
        RecordTravelPrompt("Venture route recovery",new{run=independentNavigationRun,visit.Quest,independentSequence,
            independentStep,reason,recovery.Attempts,recovery.Strategy,shortcut,flight,start=FollowTravelPosition.From(start),
            goal=FollowTravelPosition.From(independentGoal)});
        RememberStoppedRoute(reason);
        StopIndependentWalk("Checking an alternative route");
        independentStepSince=now;
        questToolsStatus=$"Trying another route · same objective · attempt {recovery.Attempts+1}";
    }

    private unsafe bool IndependentWalk(Vector3 destination,float range,DateTimeOffset now,bool allowFlight=true,bool preferFlight=false,bool directOnly=false,float directDistance=4,Dalamud.Game.ClientState.Objects.Types.IGameObject? interactionTarget=null,bool geometryOnly=false,bool useInteractionRegion=false,bool objectRangeArrival=false,bool escortWaypoint=false,bool keepMount=false,uint questTargetId=0,VRun? ventureWalk=null)
    {
        if(NavigationArrivalPending(now)){independentWalkStatus=ArrivalWaitStatus;return false;}
        if(Objects.LocalPlayer is not {} self)return false;
        bool ride=QuestMountPolicy.Ride(keepMount,directOnly,escortWaypoint);
        if(ride && Conditions[ConditionFlag.MountOrOrnamentTransition]){
            independentWalkStatus="Waiting for the mount transition";return false;
        }
        if(ride && interactionTarget!=null && Conditions[ConditionFlag.Mounted] &&
            QuestMountPolicy.AtAction(questNavigationPoint!=null,TargetWithinInteractionRange(interactionTarget),
                Conditions[ConditionFlag.InFlight]) && WaitForGroundDismount(now))return false;
        if(interactionTarget!=null&&StopAtInteractionTarget(interactionTarget))return true;
        var interactionRegion=(geometryOnly||useInteractionRegion)&&interactionTarget!=null;
        if(interactionRegion){destination=interactionTarget!.Position;range=InteractionLimit(interactionTarget)-.25f;}
        independentInteractionTarget=interactionTarget?.GameObjectId??0;
        if(FlightActive){if(Vector3.DistanceSquared(flightGoal,destination)<1)return false;StopIndependentWalk("Flight destination changed");}
        if(followStopPending||followStopUnconfirmed||nativeFollowRequested)throw new InvalidOperationException("Waiting for game follow to stop before navigating.");
        if(!GameWalkingCollision.Available()){independentWalkStatus="Waiting for collision geometry to load";return false;}
        if(IndependentOtherTravelBusy())throw new InvalidOperationException("Another travel task is running; local walking was not started.");
        if(independentWalkFailure.Length>0&&Vector3.DistanceSquared(independentGoal,destination)<1)throw new InvalidOperationException(independentWalkFailure);
        if(!objectRangeArrival&&!interactionRegion&&independentArrived&&Vector3.DistanceSquared(independentGoal,destination)<1&&CollisionRouteSearch.Horizontal(self.Position,destination)<=range&&(directOnly||MathF.Abs(self.Position.Y-destination.Y)<1.2f))return true;
        if(independentSearch!=null||independentPath!=null||independentEntranceForward!=null||independentRetryAt!=default){
            if(Vector3.DistanceSquared(independentGoal,destination)<1&&independentTerritory==Client.TerritoryType)return false;
            StopIndependentWalk("Destination changed");
        }
        var distance=Vector3.Distance(self.Position,destination);
        if (!directOnly && !escortWaypoint) PrepareTerritorySurface();
        if(!directOnly && !escortWaypoint && ActiveVentureRecovery(destination) is {} recovery)
        {
            if(!recovery.Ready(now,self.Position)){
                independentWalkStatus=$"Rechecking this route · attempt {recovery.Attempts+1}";return false;
            }
            var rescue=OwnedVentureQuest is {} visit && RescueJournalMatches(visit);
            if(recovery.TryFlight(rescue,Control.CanFly,Conditions[ConditionFlag.InFlight],distance) &&
                StartIndependentFlight(destination,range,now,true,ride)){
                RecordTravelPrompt("Venture alternate flight",new{run=independentNavigationRun,independentQuestId,independentStep});
                return false;
            }
            allowFlight=preferFlight=false;
        }
        var requestedFlight=preferFlight&&allowFlight&&distance>12;
        var airborne=Conditions[ConditionFlag.InFlight];
        if(requestedFlight||FlightNavigationPolicy.Prefer(Control.CanFly,allowFlight,airborne,distance)){
            if(StartIndependentFlight(destination,range,now,requestedFlight,ride))return false;
            if(requestedFlight)throw new InvalidOperationException("Quest flight could not start here. Move to open ground and resume.");
        }
        if(Conditions[ConditionFlag.InFlight])throw new InvalidOperationException("No supported landing corridor at this destination; flight remains under your control.");
        if(!ride && WaitForGroundDismount(now))return false;
        // Geometry can report loaded before support at the teleport landing is queryable.
        // Retry fresh collision reads without sending movement or caching a failed origin.
        if(!directOnly&&!independentCollision.Ground(self.Position,out _)){
            independentWalkStatus="Waiting for walkable ground at the arrival point (up to 10s)";
            if(independentGroundReadiness.MayWait(self.Position,Client.TerritoryType,Player.ContentId,now))return false;
            if(!escortWaypoint && OwnedVentureQuest is {Skip:false} && !independentStepSent){
                independentStepSince=now;
                independentWalkStatus="Rechecking ground at the current position · waiting for a supported start";
                return false;
            }
            throw new InvalidOperationException($"No walkable ground beneath the character after 10s · {independentCollision.GroundFailure} · territory {Client.TerritoryType} · position {self.Position}.");
        }
        independentGroundReadiness.Reset();
        geometryOnly |= escortWaypoint;
        if(!geometryOnly&&!PrepareNavigationMap(now,self.Position,destination))return false;
        independentEscortWaypoint=escortWaypoint;
        independentRide=ride;independentQuestTargetId=questTargetId;
        independentGeometryOnly=geometryOnly;independentInteractionRegion=interactionRegion;independentObjectRangeArrival=objectRangeArrival;
        independentLastSearchDiagnostic=null;independentNavigationRun=Guid.NewGuid().ToString("N");independentInputReads=independentInputOverrides=0;
        if(ventureWalk!=null)ventureWalk.WalkRun=independentNavigationRun;
        independentInputYield.Clear();independentInputPaused=false;
        independentForwardReads=independentExpiredReads=independentInactiveReads=0;independentNativeGateRejects=independentNativeManualReads=independentNativeExceptions=0;
        independentInputBlock=independentLastWalkFailure="";independentPositionChanged=false;independentLastRoutePoints=independentLastExpanded=0;independentPlanningSeconds=0;independentLease.Revoke();
        TraceKeyboundRun(independentNavigationRun,"navigation-started",$"Destination {destination}; range {range}",independentQuestId!=0?"quest:"+independentQuestRun:"event",false);
        independentBacktracking=false;independentFullRoute=false;independentRetreats.Clear();independentBlockedTargets.Clear();independentBlockedTargets.AddRange(independentRecentBlocks.Get(Client.TerritoryType,Player.CurrentWorld.RowId,now));independentRecovery.Reset();independentWalkedPoints.Clear();independentWalkedPoints.Add(self.Position);independentPhaseTimer.Begin(now);
        if(FlameCounterApproach.AvoidEdge(Client.TerritoryType,interactionTarget?.BaseId??0,self.Position,destination))
        {
            var edge=FlameCounterApproach.LandingEdge;
            if(!independentBlockedTargets.Contains(edge))independentBlockedTargets.Add(edge);
            RecordTravelPrompt("Flame counter · avoiding landing edge",new{run=independentNavigationRun,
                npc=interactionTarget?.BaseId,edge=FollowTravelPosition.From(edge)});
        }
        independentNearbyApproach=!geometryOnly&&directDistance>4&&Vector3.Distance(self.Position,destination)<=16;
        independentInteractionTarget=interactionTarget?.GameObjectId??0;
        independentDirectOnly=directOnly;independentGoal=destination;independentRange=range;independentCharacter=Player.ContentId;independentTerritory=Client.TerritoryType;
        independentRouteRetries = 0;
        manualJoinAttempts.Clear();
        independentWalkFailure="";independentArrived=false;independentReplans=0;independentSince=independentPlanningSince=independentProgressAt=now;
        independentPrevious=independentLastProgress=self.Position;
        // Short verified approaches (including the shared three-yalm estate step)
        // do not need an area search or a detour to satisfy preferred wall clearance.
        var monitoredEntry=directOnly && (estateTrip is { TryShortApproach:true } or { RecoveryStep:not null });
        var direct=monitoredEntry||interactionRegion||objectRangeArrival?Array.Empty<Vector3>():directOnly?VerifiedWalkingOpening.Entrance(independentCollision,self.Position,destination):VerifiedWalkingOpening.ShortDirect(independentCollision,self.Position,destination,directDistance);
        if(!directOnly&&!geometryOnly&&interactionTarget==null&&direct.Length>1&&!WalkingClearance.PreservesRoom(self.Position,destination,independentCollision.WallPenalty))direct=[];
        if(direct.Length>1&&Enumerable.Range(1,direct.Length-1).Any(i=>!AvoidStalledTargets.ClearOfBlocked(direct[i-1],direct[i],independentBlockedTargets)))direct=[];
        if(direct.Length>1){
            independentPath=direct;independentWaypoint=1;independentCheckedWaypoint=-1;
            independentPhaseTimer.SetPlanning(false,now);independentWalkStatus="Short approach ready";return false;
        }
        if(directOnly){
            independentEntranceForward=new(self.Position,destination,now);
            independentPhaseTimer.SetPlanning(false,now);
            TraceKeyboundRun(independentNavigationRun,"entrance-forward-attempt",$"Collision model rejected entry; normal game movement from {self.Position} toward {destination}; max 3 yalms, stall limit 1.5s","estate-entry",false);
            independentWalkStatus="Trying the short entrance step · watching actual movement";return false;
        }
        if(!escortWaypoint && StartManualOpening(self.Position)) return false;
        var useRoadOpening=!geometryOnly&&independentRoadRoute is {Points.Length:>1}&&CollisionRouteSearch.Horizontal(self.Position,destination)>=12;
        var stacked=CollisionRouteSearch.HasStackedFloors(independentCollision,self.Position,destination) || (!escortWaypoint && SurfaceMap?.CrossesStackedSurfaces(self.Position,destination,geometryOnly?null:independentRoadRoute?.Points)==true);
        var cached=!stacked&&!useRoadOpening&&!escortWaypoint&&independentBlockedTargets.Count==0?(objectRangeArrival?RecallWorkshopRoute(self.Position,destination,range):!interactionRegion?RecallIndependentRoute(self.Position,destination,range):null):null;
        if(interactionRegion && !stacked && !useRoadOpening && !escortWaypoint && interactionTarget!=null && independentBlockedTargets.Count==0){
            // A route to the NPC may end on the public side of a counter.
            var approach=RecallWorkshopRoute(self.Position,destination,InteractionLimit(interactionTarget));
            if(approach!=null && independentCollision.InteractionVisible(approach[^1],destination))
                cached=approach;
        }
        if(cached!=null){independentPath=cached;independentWaypoint=1;independentCheckedWaypoint=-1;independentPhaseTimer.SetPlanning(false,now);independentWalkStatus="Using a saved route · checking the next section";return false;}
        // The opening is fully checked; the remainder starts at its fixed endpoint.
        var opening=independentBlockedTargets.Count>0||stacked||useRoadOpening||escortWaypoint||interactionRegion||objectRangeArrival?Array.Empty<Vector3>():RecallIndependentPrefix(self.Position,destination)??VerifiedWalkingOpening.Build(independentCollision,self.Position,destination,range);
        if(opening.Length>1){independentPath=opening;independentWaypoint=1;independentCheckedWaypoint=-1;}
        independentSearch=CreateIndependentSearch(opening.Length>1?opening[^1]:self.Position,destination,range);
        shortTargetCandidate = (interactionRegion || objectRangeArrival) && !escortWaypoint &&
            distance <= 16 && opening.Length == 0 ? 0 : ShortTargetApproach.CandidateCount;
        independentWalkStatus=opening.Length>1?"Opening route ready · calculating ahead":"Checking collision geometry and finding a route";return false;
    }
    private bool independentManualOpening;
    private bool WalkingToBarracks=>ventureRun is {Stage:VStage.Wardrobe,Walking:true,CleanupWalk:true,Wardrobe:{Leaving:false}};
    private readonly List<Vector3> manualJoinAttempts=[];
    private bool TryManualJoinWhileWaiting(Vector3 start){
        if(independentEscortWaypoint || independentBacktracking || independentFullRoute ||
            independentSearch==null || !independentManualOpening && independentSearch.Expanded<64 ||
            manualJoinAttempts.Any(p=>Vector3.DistanceSquared(p,start)<4))return false;
        manualJoinAttempts.Add(start);
        if(!StartManualOpening(start,nearby:true))return false;
        // Includes recorded legs as well as partial openings. Navigation
        // resumes from where the player is, not from the search endpoint.
        independentPrevious=independentLastProgress=start;
        independentProgressAt=DateTimeOffset.UtcNow;
        return true;
    }
    private bool StartManualOpening(Vector3 start,bool nearby=false)
    {
        LoadIndependentRoutes();
        recordedLeg=null;
        ClearCrossing();
        if(!independentFullRoute && !independentDirectOnly && !independentEscortWaypoint && !independentBacktracking)
        {
            var actor=(independentInteractionRegion || independentQuestTargetId!=0) && independentInteractionTarget!=0
                ? Objects.FirstOrDefault(o=>o.GameObjectId==independentInteractionTarget && o.IsTargetable):null;
            var limit=actor==null?RecordedQuestWalk.ApproachRange(independentRange,independentQuestTargetId):InteractionLimit(actor);
            var path=WalkingRouteMemory.CompleteManual(independentSavedRoutes!,independentTerritory,start,
                independentGoal,limit,IndependentTraversableConnector,independentBlockedTargets,
                reuseArrivals:OwnedVentureQuest!=null);
            bool guild=false,ramp=false;
            var crossing=ActiveCrossing();
            string? crossingLabel=null;
            if(path==null && crossing!=null){
                path=CrossingLeg(crossing,start,limit);
                if(path!=null)crossingLabel=crossing.Name+" route";
            }
            if(path==null && independentQuestTargetId!=0){
                path=RecordedQuestWalk.GuildApproach(independentQuestId,independentQuestTargetId,independentTerritory,
                    start,independentGoal,limit,IndependentTraversableConnector,independentBlockedTargets);
                guild=path!=null;
            }
            if(path==null && OwnedVentureQuest is {Quest:1433} rescue && RescueJournalMatches(rescue)){
                path=RecordedQuestWalk.RescueApproach(rescue.Quest,independentTerritory,start,independentGoal,
                    IndependentTraversableConnector,independentBlockedTargets);
                ramp=path!=null;
            }
            // An upper approach ends at a checked crossing, outside NPC range.
            // Only the normal live arrival checks can authorize interaction.
            if(path!=null && (path==crossingApproach ||
                (Vector3.DistanceSquared(start,path[^1])>.25f &&
                 (actor==null || InteractionApproachPolicy.WithinDistance(path[^1],actor.Position,limit)) &&
                 (!independentObjectRangeArrival || ObjectApproachReached(path[^1],independentGoal,independentRange)) &&
                 (independentInteractionTarget==0 || independentCollision.InteractionVisible(path[^1],independentGoal)))))
            {
                FollowRecordedLeg(path,crossingLabel??(guild?"Botanists’ Guild route":ramp?"Limsa rescue ramp":"saved walk"));
                return true;
            }
            if((independentQuestId!=0 || WalkingToBarracks) && !independentObjectRangeArrival && crossing==null)
            {
                var section=RecordedQuestWalk.Section(independentSavedRoutes!,independentTerritory,start,
                    independentGoal,IndependentTraversableConnector,independentBlockedTargets);
                if(section!=null){
                    FollowRecordedLeg(section,"saved walking section");
                    return true;
                }
                if(independentQuestId!=0){
                    if(!nearby)ReportRecordedWalkMiss(start,limit);
                    return false;
                }
            }
        }
        if(independentQuestId!=0)return false;
        var points=WalkingRouteMemory.ManualOpening(independentSavedRoutes!,independentTerritory,start,independentGoal,IndependentTraversableConnector,nearby);
        if(points==null)return false;
        independentManualOpening=true;
        independentPath=points;independentWaypoint=1;independentCheckedWaypoint=-1;
        independentSearch=CreateIndependentSearch(points[^1],independentGoal,independentRange);
        shortTargetCandidate=ShortTargetApproach.CandidateCount;
        independentPhaseTimer.SetPlanning(false,DateTimeOffset.UtcNow);
        independentWalkStatus="Following your recorded walk · calculating ahead";
        RecordTravelPrompt("Following manual walking section",new{territory=independentTerritory,points=points.Length,
            start=FollowTravelPosition.From(start),end=FollowTravelPosition.From(points[^1])});
        return true;
    }

    private unsafe void UpdateIndependentWalk(DateTimeOffset now)
    {
        LearnManualWalk(now);
        ObserveManualRoute(now);
        if(NavigationArrivalPending(now)){
            if(FlightActive || independentSearch!=null || independentPath!=null || independentEntranceForward!=null || independentRetryAt!=default)
                StopIndependentWalk(ArrivalWaitStatus,true);
            return;
        }
        if(GameWalkingCollision.Available()&&independentInteractionTarget!=0&&Player.ContentId==independentCharacter&&Client.TerritoryType==independentTerritory&&
            StopAtInteractionTarget(Objects.FirstOrDefault(x=>x.GameObjectId==independentInteractionTarget)))return;
        if(FlightActive){TickIndependentFlight(now);return;}
        if(independentSearch==null&&independentPath==null&&independentEntranceForward==null&&independentRetryAt==default)return;
        var renewed=false;
        independentCollision.BeginLiveDecision();
        try{
            // Keep the previous short lease while preparing its replacement.
            // Every pause/early return revokes it in finally; a delayed update
            // still expires after 180 ms, as before.
            if(independentNativeExceptions>0)throw new InvalidOperationException("Ground movement callback failed: "+independentInputBlock);
            if(IndependentOtherTravelBusy())throw new InvalidOperationException("Another travel task took control; local walking stopped.");
            if(!Player.IsLoaded||Player.ContentId!=independentCharacter||Client.TerritoryType!=independentTerritory)throw new InvalidOperationException("Navigation stopped: character or territory changed.");
            if(independentRide && Conditions[ConditionFlag.InFlight] && !Conditions[ConditionFlag.InCombat] &&
                !Conditions[ConditionFlag.BoundByDuty] && !Conditions[ConditionFlag.BetweenAreas] && !Conditions[ConditionFlag.BetweenAreas51]){
                StopIndependentWalk("Airborne · rechecking the current quest destination");
                return;
            }
            if(rescueAdjustment is {} adjustment && !ValidRescueAdjustment(adjustment,now))
            {
                StopIndependentWalk("Rescue step ended · checking the target again",true);
                return;
            }
            if(Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] ||
                Conditions[ConditionFlag.InCombat] && rescueAdjustment==null || Conditions[ConditionFlag.BoundByDuty] ||
                Conditions[ConditionFlag.InFlight])throw new InvalidOperationException("Ground navigation stopped for loading, combat, duty or airborne movement.");
            if(independentRide && (Conditions[ConditionFlag.MountOrOrnamentTransition] || Conditions[ConditionFlag.Casting])){
                independentWalkStatus="Waiting for the mount or cast";independentProgressAt=now;return;
            }
            if(!independentRide && WaitForGroundDismount(now)){independentProgressAt=now;return;}
            // Chat consumes movement-bound letters: do not treat typing as a walk cancellation.
            if(FollowStopTextEntryActive() && (IndependentMovementWindow() || HelperInCutscene() ||
                Conditions[ConditionFlag.OccupiedInEvent] || Conditions[ConditionFlag.OccupiedInQuestEvent] ||
                Conditions[ConditionFlag.Casting] || WaitingOnTextEntry(now,ChatWait.Walk))){
                independentEntranceForward?.Pause(now);
                independentWalkStatus="Paused · waiting for chat or text entry";
                independentInputBlock=independentWalkStatus;independentProgressAt=now;return;
            }
            if((AllowManualSteering || independentSearch!=null || independentUserPaused) && QuestManualMovementHeld(now)){
                independentEntranceForward?.Pause(now);
                independentUserPaused=true;independentNativeManualReads=0;independentHeading=null;
                independentProgressAt=independentSince=now;independentPhaseTimer.Begin(now);
                independentWalkStatus="Paused for your movement · resumes when released";return;
            }
            if(!AllowManualSteering&&FollowMovementKeysHeld())throw new InvalidOperationException("Navigation stopped by your movement.");
            if(independentInputYield.Expired(now))throw new InvalidOperationException("Navigation paused for 30 seconds because another movement input kept taking priority.");
            if(independentInputYield.Waiting(now)){
                independentEntranceForward?.Pause(now);
                if(!independentInputPaused)RecordTravelPrompt("Navigation yielding to movement input",new{run=independentNavigationRun,left=independentConflictingAxes.X,forward=independentConflictingAxes.Y,turn=independentConflictingAxes.Z});
                independentInputPaused=true;independentHeading=null;independentProgressAt=now;
                independentWalkStatus="Paused for another movement input · checking again shortly";return;
            }
            if(independentUserPaused||independentInputPaused){
                independentUserPaused=false;independentInputPaused=false;
                if(Objects.LocalPlayer is {} moved&&Vector3.Distance(moved.Position,independentPrevious)>.5f){
                    independentBacktracking=false;
                    independentPath=independentPendingPath=null;independentWaypoint=0;independentCheckedWaypoint=-1;
                    independentLastProgress=independentPrevious=moved.Position;independentReplans=0;
                    independentProgressAt=independentPlanningSince=independentSince=now;independentPhaseTimer.Begin(now);
                    FinishLearnedWalk();
                    if(independentInteractionTarget==0 && !independentObjectRangeArrival &&
                        CollisionRouteSearch.Horizontal(moved.Position,independentGoal)<=independentRange &&
                        MathF.Abs(moved.Position.Y-independentGoal.Y)<=1.2f){
                        StopIndependentWalk("Reached the destination manually");independentArrived=true;return;
                    }
                    if(independentEscortWaypoint || !StartManualOpening(moved.Position)){
                        independentManualOpening=false;
                        independentSearch=CreateIndependentSearch(moved.Position,independentGoal,independentRange);
                        independentWalkStatus="Resuming from your position · checking route";
                    }
                }else independentWalkStatus="Resuming checked route after input pause";
            }
            if(now-independentSince>TimeSpan.FromMinutes(15))throw new InvalidOperationException("Navigation exceeded its fifteen-minute total limit.");
            if (independentRetryAt != default)
            {
                if (now < independentRetryAt || !GameWalkingCollision.Available() || Objects.LocalPlayer is not {} player)
                    return;
                // A route solver cannot expand an unsupported origin. Keep
                // the travelled trail and retry live footing before planning.
                if(independentSupportPaused && !independentCollision.Ground(player.Position,out _))
                {
                    if(independentGroundReadiness.MayWait(player.Position,independentTerritory,independentCharacter,now,10))
                    {
                        independentRetryAt=now.AddMilliseconds(250);
                        independentWalkStatus="Waiting for stable ground · saved walk preserved";
                        return;
                    }
                    throw new InvalidOperationException("Ground support remained unavailable for 10 seconds · saved walk preserved · "+independentCollision.GroundFailure);
                }
                if(independentSupportPaused)
                {
                    var blocked=independentRecentBlocks.Get(independentTerritory,Player.CurrentWorld.RowId,now);
                    foreach(var point in blocked)
                        if(!independentBlockedTargets.Contains(point))independentBlockedTargets.Add(point);
                    RecordTravelPrompt("Navigation support restored · replanning",new{run=independentNavigationRun,
                        position=FollowTravelPosition.From(player.Position)});
                }
                independentRetryAt = default;
                independentBacktracking = false;
                independentRetreats.Clear();
                independentRecovery.Reset();
                independentWalkedPoints.Clear();
                independentWalkedPoints.Add(player.Position);
                independentPrevious = independentLastProgress = player.Position;
                independentPath = independentPendingPath = null;
                independentWaypoint = 0;
                independentCheckedWaypoint = -1;
                independentReplans = 0;
                independentGroundReadiness.Reset();
                independentSupportPaused = false;
                independentProgressAt = independentPlanningSince = now;
                independentPhaseTimer.Begin(now);
                independentManualOpening=false;
                if (independentEscortWaypoint || !StartManualOpening(player.Position))
                    independentSearch = CreateIndependentSearch(player.Position, independentGoal, independentRange);
            }
            if(independentSearch!=null&&independentNearbyApproach&&now-independentPlanningSince>TimeSpan.FromSeconds(5))throw new WalkingRouteException($"Nearby approach blocked: no route found within 5 seconds ({independentSearch.Expanded} areas checked). The local approach could not be completed.",true);
            if(independentSearch!=null&&independentReplans>0&&now-independentPlanningSince>TimeSpan.FromSeconds(15))throw new WalkingRouteException("Blocked-route recovery found no alternative within 15 seconds; stopped without continuing to push the corner.");
            if(independentSearch!=null && independentPath==null && independentInputOverrides==0 &&
                independentRouteRetries<MaxRouteRetries && now-independentPlanningSince>TimeSpan.FromSeconds(25) &&
                Objects.LocalPlayer is {} waiting && ElevatedHousingWalk(waiting.Position,independentGoal))
                throw new WalkingRouteException("No walkable connection between housing levels after 25 seconds. Trying another route.",true);
            if(independentSearch!=null&&independentPhaseTimer.Expired(now))throw new WalkingRouteException("Route calculation timed out after 90 seconds.",true);
            if(independentSearch!=null && independentPath==null && now-independentPlanningSince>TimeSpan.FromSeconds(8) &&
                ActiveVentureRecovery(independentGoal)==null && CanRerouteVenture() && Control.CanFly &&
                OwnedVentureQuest is {MountedFlightTried:false} rescueVisit && RescueJournalMatches(rescueVisit) &&
                Vector3.DistanceSquared(Objects.LocalPlayer!.Position,independentGoal)>40*40)
                throw new WalkingRouteException("Rescue path still pending · checking available flight");
            if(!GameWalkingCollision.Available()){independentWalkStatus="Waiting for collision geometry to load";return;}
            if(GroundPauseReason() is {} pauseReason){
                independentEntranceForward?.Pause(now);
                independentWalkStatus=pauseReason;independentInputBlock=independentWalkStatus;independentProgressAt=now;return;
            }
            var self=Objects.LocalPlayer;if(self==null)return;
            // No movement was issued. Don't age a forward step or count the wait as a blocked route.
            if((independentPath!=null||independentEntranceForward!=null)&&MovementInputWaiting(groundMovementRetry,now))return;
            if(independentGameGateBlocked){
                independentEntranceForward?.Pause(now);
                if(independentGatePauseSince==default)independentGatePauseSince=now;
                if(now-independentGatePauseSince>TimeSpan.FromSeconds(60))throw new InvalidOperationException("The game kept movement locked for 60 seconds. Finish the current scene or prompt and restart.");
                independentSpeed=0;independentProgressAt=now;
                // Recheck the native gate with zero movement until the game releases it.
                independentLease.Arm(DateTimeOffset.UtcNow,moving:false);renewed=true;independentMoving=false;
                independentWalkStatus="Paused · game movement locked; waiting for scene or transition";return;
            }
            independentGatePauseSince=default;
            if(crossingApproach!=null && independentPath==crossingApproach &&
                UpdateRecordedCrossing(self.Position,now,ref renewed))return;
            if(independentEntranceForward is {} entrance){
                var progress=entrance.Observe(self.Position,now);
                if(progress==EntranceProgress.Arrived){
                    StopIndependentWalk("Forward entrance segment complete");independentArrived=true;return;
                }
                if(progress==EntranceProgress.Blocked && RecoverBlockedEstateEntry("No forward progress"))return;
                if(progress!=EntranceProgress.Walking)
                    throw new InvalidOperationException($"Entrance forward step stopped: {progress}; position {self.Position}. No circling or repeated push was started.");
                independentHeading=entrance.Heading;independentSpeed=1;
                if(!TryMovementInput(ActivateGroundInput))return;

                independentMoving=true;independentLease.Arm(DateTimeOffset.UtcNow);independentPulseUntil=independentLease.Until;renewed=true;
                independentWalkStatus="Walking forward into the plot · watching actual progress";return;
            }
            // A transient stair/landing support miss must not poison route memory
            // or immediately start a search whose origin is known to be unreadable.
            if(!independentCollision.Ground(self.Position,out _)){
                if(!independentSupportPaused){
                    independentGroundReadiness.Reset();independentSupportPaused=true;
                    RecordTravelPrompt("Navigation support unavailable",new{run=independentNavigationRun,position=FollowTravelPosition.From(self.Position),reason=independentCollision.GroundFailure});
                }
                independentProgressAt=now;
                if(!independentGroundReadiness.MayWait(self.Position,independentTerritory,independentCharacter,now,2)){
                    // An unreadable point under the actor is not proof that
                    // the recorded road is broken. Keep recordings intact.
                    independentRecentBlocks.Add(independentTerritory,Player.CurrentWorld.RowId,self.Position,now);
                    throw new WalkingRouteException("Ground support remained unavailable for 2 seconds: "+independentCollision.GroundFailure);
                }
                independentWalkStatus="Rechecking ground support · movement paused";return;
            }
            if(independentSupportPaused){
                independentSupportPaused=false;independentGroundReadiness.Reset();independentProgressAt=now;
                if(independentSearch?.Error=="No walkable ground beneath the character.")independentSearch=CreateIndependentSearch(self.Position,independentGoal,independentRange);
                RecordTravelPrompt("Navigation support restored",new{run=independentNavigationRun,position=FollowTravelPosition.From(self.Position)});
            }
            if (independentSearch != null && independentPath == null && shortTargetCandidate < ShortTargetApproach.CandidateCount)
            {
                var route = ShortTargetApproach.Find(independentCollision,self.Position,independentGoal,
                    independentRange,shortTargetCandidate++,p=>independentCollision.InteractionVisible(p,independentGoal));
                if (route is {} path &&
                    AvoidStalledTargets.ClearOfBlocked(self.Position,path.Bend,independentBlockedTargets) &&
                    AvoidStalledTargets.ClearOfBlocked(path.Bend,path.End,independentBlockedTargets))
                {
                    independentSearch=null;
                    shortTargetCandidate=ShortTargetApproach.CandidateCount;
                    independentPath=path.Bend==self.Position ? [self.Position,path.End] : [self.Position,path.Bend,path.End];
                    independentWaypoint=1;
                    independentCheckedWaypoint=-1;
                    independentPhaseTimer.SetPlanning(false,now);
                    independentWalkStatus="Following a clear approach to the target";
                }
                else if(shortTargetCandidate < ShortTargetApproach.CandidateCount)
                {
                    independentWalkStatus="Checking nearby approaches to the target";
                    return;
                }
            }
            if(independentSearch!=null){
                using(TimeStage("Navigation: route search"))independentSearch.Advance(milliseconds:independentNearbyApproach?1.5:3,edgeBudget:independentNearbyApproach?48:192);
                independentLastExpanded=independentSearch.Expanded;independentPlanningSeconds=(DateTimeOffset.UtcNow-independentPlanningSince).TotalSeconds;
                independentWalkStatus=independentSearch.PlanningActivity;
                if(independentSearch.Error.Length>0){
                    if(!independentManualOpening || independentPath==null)throw new WalkingRouteException(independentSearch.Error,
                        independentSearch.Error is "No connected walkable route found." or "Local navigation search limit reached.");
                    if(Vector3.DistanceSquared(self.Position,independentPath[^1])<.5f){
                        independentManualOpening=false;
                        independentPath=null;independentSearch=CreateIndependentSearch(self.Position,independentGoal,independentRange);
                        independentPlanningSince=now;return;
                    }
                }
                if(!independentFullRoute&&!independentWaitForCompletion&&independentSearch.TakeVerifiedPrefix() is {} prefix){
                    var combined=independentPath==null?prefix:WalkingSteering.JoinContinuation(independentPath,prefix);
                    if(independentPath!=null&&WalkingSteering.RetracesSection(independentPath,prefix))
                        independentWaitForCompletion=true;
                    if(combined!=null&&!independentWaitForCompletion){
                        if(independentPath==null){independentWaypoint=1;independentCheckedWaypoint=-1;}
                        independentPhaseTimer.SetPlanning(false,now);
                        independentPath=combined;independentProgressAt=now;independentLastProgress=self.Position;
                        RecordTravelPrompt("Navigation verified section ready",new{run=independentNavigationRun,points=prefix.Length,start=FollowTravelPosition.From(prefix[0]),end=FollowTravelPosition.From(prefix[^1]),planningContinues=independentSearch.Path==null});
                    }
                }
                if(independentSearch.Path==null&&independentPath==null){TryManualJoinWhileWaiting(self.Position);return;}
                if(independentSearch.Path!=null){
                TraceKeyboundRun(independentNavigationRun,"route-found",$"{independentSearch.Path.Length} points; {independentSearch.Expanded} nodes checked","companion-navigation",false);
                independentPhaseTimer.SetPlanning(false,DateTimeOffset.UtcNow);
                var found=independentSearch.Path;
                if(independentPath!=null){
                    var joined=WalkingSteering.JoinContinuation(independentPath,found);
                    if(joined!=null){independentPath=joined;independentPendingPath=null;}
                    else independentPendingPath=found;
                }
                else {independentPath=found;independentWaypoint=1;independentCheckedWaypoint=-1;}
                // Save after observed arrival, not merely after planning succeeds.
                independentLastRoutePoints=found.Length;independentLastSearchDiagnostic=independentSearch.DiagnosticSnapshot();independentSearch=null;
                independentLastProgress=self.Position;independentProgressAt=DateTimeOffset.UtcNow;
                }
            }
            if(independentBacktracking){
                if(independentPath!=null&&Vector3.Distance(self.Position,independentPath[^1])<=.45f){
                    independentMoving=false;independentLease.Revoke();independentForwardHook?.Disable();independentBacktracking=false;
                    independentPath=null;independentWalkedPoints.Clear();independentWalkedPoints.Add(self.Position);independentPlanningSince=now;independentPhaseTimer.SetPlanning(true,now);
                    independentSearch=CreateIndependentSearch(self.Position,independentGoal,independentRange);
                    RecordTravelPrompt("Navigation backtrack complete",new{run=independentNavigationRun,position=FollowTravelPosition.From(self.Position)});
                    if ((independentInteractionRegion || independentObjectRangeArrival) && Vector3.DistanceSquared(self.Position,independentGoal)<=16*16)
                        shortTargetCandidate=0;
                    independentWalkStatus="Back on the travelled path · finding an alternative";return;
                }
                if(now>independentBacktrackUntil)throw new WalkingRouteException("Could not back away from the obstruction within 6 seconds; movement stopped.");
            }
            if(nativeHousingTrip is {Stage:10,ShardOnly:0,Approach:{} approach} housing && approach==independentGoal &&
                VisiblePlotApproach(self.Position,housing.Geometry.Result.Placards[housing.Plot-1],4.5f)){
                StopIndependentWalk("Plot entrance in reach · waiting for housing confirmation");return;
            }
            if(!(independentInteractionRegion&&independentInteractionTarget!=0)&&(independentObjectRangeArrival?ObjectApproachReached(self.Position,independentGoal,independentRange):CollisionRouteSearch.Horizontal(self.Position,independentGoal)<=independentRange&&MathF.Abs(self.Position.Y-independentGoal.Y)<=1.2f)){
                independentWalkedPoints.Add(self.Position);RememberIndependentRoute(independentWalkedPoints.ToArray());
                StopIndependentWalk("Arrived · movement released");independentArrived=true;return;
            }
            if(OnRecordedLeg && (independentQuestId!=0 || WalkingToBarracks) && independentPath!=crossingApproach &&
                independentWaypoint>=independentPath!.Length-2 && Vector3.DistanceSquared(self.Position,independentPath[^1])<=.16f)
            {
                // The end of a recording is not an arrival. Rejoin another
                // segment before asking the solver about any missing distance.
                independentPath=recordedLeg=null;independentManualOpening=false;
                independentProgressAt=independentPlanningSince=now;
                if(StartManualOpening(self.Position))return;
                independentSearch=CreateIndependentSearch(self.Position,independentGoal,independentRange);
                independentPhaseTimer.SetPlanning(true,now);
                independentWalkStatus="Checking the remaining approach from the saved walk";
                return;
            }
            if(independentPath is {Length:>1} walking && independentWaypoint>=walking.Length-2 &&
                independentPendingPath is {} onward){
                int join=WalkingSteering.OnwardIndex(self.Position,walking[^1],onward,IndependentTraversableConnector);
                if(join>=0){
                    independentPath=onward;independentPendingPath=null;
                    independentWaypoint=join;independentCheckedWaypoint=-1;
                }
            }
            if(independentPath!=null&&CollisionRouteSearch.Horizontal(self.Position,independentPath[^1])<.3f&&MathF.Abs(self.Position.Y-independentPath[^1].Y)<.5f){
                if(independentPendingPath is {} continuation){
                    independentPendingPath=null;
                    var index=WalkingSteering.RejoinIndex(self.Position,continuation,IndependentTraversableConnector);
                    if(index<0){
                        independentPath=null;independentSearch=CreateIndependentSearch(self.Position,independentGoal,independentRange);
                        independentPlanningSince=now;independentPhaseTimer.SetPlanning(true,now);
                        independentWalkStatus="Reconnecting the route from your position";return;
                    }
                    independentPath=continuation;independentWaypoint=index;independentCheckedWaypoint=-1;
                }
                else if(independentSearch!=null){if(TryManualJoinWhileWaiting(self.Position))return;independentProgressAt=now;independentWalkStatus=independentEscortWaypoint?$"Following Torgal · checking terrain · {CollisionRouteSearch.Horizontal(self.Position,independentGoal):F0} yalms to waypoint":independentSearch.PlanningActivity;independentPhaseTimer.SetPlanning(true,now);return;}
            }
            if(independentPath!=null)using(TimeStage("Navigation: waypoints"))independentWaypoint=WalkingSteering.AdvanceWaypoint(self.Position,independentPath,independentWaypoint,IndependentTraversableConnector,independentPrevious);
            if(independentPath==null||independentWaypoint>=independentPath.Length)throw new WalkingRouteException("Route ended without confirmed arrival.");
            Vector3 target;
            using(TimeStage("Navigation: steering"))target=WalkingSteering.PursuitTarget(self.Position,independentPath,independentWaypoint,IndependentClearConnector,IndependentTraversableConnector);
            if(Vector3.Distance(self.Position,independentLastProgress)>.3f){independentPhaseTimer.Progress(now);independentProgressAt=now;independentLastProgress=self.Position;independentPositionChanged=true;
                if(!independentBacktracking&&(independentWalkedPoints.Count==0||Vector3.Distance(independentWalkedPoints[^1],self.Position)>=.75f)){
                    independentWalkedPoints.Add(self.Position);
                    if(WalkingSteering.RepeatedPass(independentWalkedPoints)){
                        if(independentFullRoute)throw new WalkingRouteException("Repeated the same stretch on the replacement route; movement stopped.");
                        independentFullRoute=true;independentMoving=false;independentLease.Revoke();
                        RecordTravelPrompt("Repeated walking section",new{run=independentNavigationRun,position=FollowTravelPosition.From(self.Position),goal=FollowTravelPosition.From(independentGoal)});
                        ForgetIndependentRoute(self.Position);
                        independentWalkedPoints.Clear();independentWalkedPoints.Add(self.Position);
                        independentPath=independentPendingPath=null;independentCheckedWaypoint=-1;independentHeading=null;
                        independentPlanningSince=now;independentPhaseTimer.SetPlanning(true,now);
                        independentSearch=CreateIndependentSearch(self.Position,independentGoal,independentRange);
                        independentWalkStatus="Repeated section · checking a complete alternative";return;
                    }
                }
            }
            var checkCollision=now>=independentCollisionAt||independentCheckedWaypoint!=independentWaypoint;
            if(checkCollision){
                independentCollisionAt=now.AddMilliseconds(150);independentCheckedWaypoint=independentWaypoint;
            }
            var stalled=independentLease.Stalled(now,independentProgressAt,independentInputOverrides>0);
            var noConnector=Vector3.DistanceSquared(self.Position,target)<.0001f;
            if(noConnector||stalled||!AvoidStalledTargets.ClearOfBlocked(self.Position,target,independentBlockedTargets)||checkCollision&&!independentCollision.Traverse(self.Position,target)){
                independentMoving=false;independentForwardHook?.Disable();
                if(crossingApproach!=null && independentPath==crossingApproach)
                    throw new CrossingBlocked("The checked route to the ledge is obstructed");
                if(independentInputOverrides==0 && stalled)throw new InvalidOperationException($"Movement not delivered · ground reads {independentForwardReads}, game blocked {independentNativeGateRejects}, other input {independentNativeManualReads}, expired {independentExpiredReads}. {independentInputBlock}");
                if(independentBacktracking)throw new WalkingRouteException("The checked backtrack became blocked; movement stopped.");
                if(independentDirectOnly){
                    if(RecoverBlockedEstateEntry("Short path obstructed"))return;
                    throw new InvalidOperationException("The short plot-entry step became blocked; stopped without circling the plot.");
                }
                independentReplans++;
                if(!independentRecovery.Try(self.Position))throw new WalkingRouteException("Route remained blocked after four replans without sufficient progress; stopped.");
                var blockedAt=noConnector?WalkingSteering.BoundedTarget(self.Position,independentPath[independentWaypoint]):stalled?Vector3.Lerp(self.Position,target,MathF.Min(1,.6f/MathF.Max(.01f,Vector3.Distance(self.Position,target)))):independentCollision.LastBlockedAt??target;
                ForgetIndependentRoute(blockedAt);independentPendingPath=null;independentBlockedTargets.Add(blockedAt);
                if(stalled || OnRecordedLeg)independentRecentBlocks.Add(Client.TerritoryType,Player.CurrentWorld.RowId,blockedAt,now);
                RecordNavigationObstruction(self.Position,target,blockedAt,stalled);independentPhaseTimer.SetPlanning(true,now);independentPlanningSince=now;
                independentManualOpening=false;independentProgressAt=now;
                if (!independentEscortWaypoint && StartManualOpening(self.Position)) return;
                independentSearch=CreateIndependentSearch(self.Position,independentGoal,independentRange);independentPath=null;
                TraceKeyboundRun(independentNavigationRun,"route-replan",$"Attempt {independentReplans}; avoiding obstacle {blockedAt}; target {target}; position {self.Position}; stalled {stalled}; no clearance-safe connector {noConnector}; input reads {independentInputReads}, overrides {independentInputOverrides}","companion-navigation",false);
                bool blockedApproach=noConnector && (independentInteractionRegion || independentObjectRangeArrival) &&
                    Vector3.DistanceSquared(self.Position,independentGoal)<=16*16;
                if(blockedApproach)shortTargetCandidate=0;
                if((blockedApproach || stalled && independentReplans>1) && !independentRetreats.Any(p=>Vector3.DistanceSquared(p,self.Position)<=36)){
                    // A checked edge can fail before any movement input stalls. Prefer the actual trail
                    // out of a tight corner, with physical clearance checked in the reverse direction.
                    var retreat=WalkingBacktrack.Build(self.Position,independentWalkedPoints,IndependentTraversableConnector);
                    if(retreat.Length>1){
                        independentRetreats.Add(self.Position);
                        independentSearch=null;independentPath=retreat;independentWaypoint=1;independentCheckedWaypoint=-1;
                        independentBacktracking=true;independentBacktrackUntil=now.AddSeconds(6);independentHeading=null;
                        independentLastProgress=self.Position;independentProgressAt=now;independentPhaseTimer.SetPlanning(false,now);
                        RecordTravelPrompt("Navigation backtrack started",new{run=independentNavigationRun,points=retreat.Select(FollowTravelPosition.From).ToArray()});
                        independentWalkStatus="Backing away along the checked travelled path";return;
                    }
                }
                independentWalkStatus="Path changed or blocked · finding another route";return;
            }
            var cameras=CameraManager.Instance();
            var camera=cameras==null?null:(FFXIVClientStructs.FFXIV.Client.Game.Camera*)cameras->GetActiveCamera();
            if(camera==null)throw new InvalidOperationException("Movement camera unavailable.");
            var legacy=MarketGameConfig.UiControl.TryGetUInt("MoveMode",out var mode)&&mode==1;
            var delta=target-self.Position;var heading=MathF.Atan2(delta.X,delta.Z);
            // Pursuit has already chosen a checked path chord. Smoothing this
            // world heading again drifted off that chord and modulated speed.
            independentHeading=heading;independentSteeringAt=now;
            independentSpeed=independentEscortWaypoint?escortPace:1;
            if(independentRide && Conditions[ConditionFlag.Mounted])
                independentSpeed=Math.Clamp(Vector3.Distance(self.Position,independentPath[^1])/3,.32f,1);
            var reference=legacy?camera->DirH+MathF.PI:self.Rotation;
            independentAxes=WalkingSteering.HeadingAxes(heading,reference,independentSpeed);
            if(!TryMovementInput(ActivateGroundInput))return;
            // Start the lease AFTER collision work and hook setup, not at frame start.

            independentMoving=true;independentLease.Arm(DateTimeOffset.UtcNow);independentPulseUntil=independentLease.Until;renewed=true;
            var movement=independentRide && Conditions[ConditionFlag.Mounted]?"Riding":"Walking";
            if(OnRecordedLeg)movement+=" · "+recordedLegLabel;
            independentWalkStatus=independentPositionChanged?$"{movement} · point {independentWaypoint}/{independentPath.Length-1}":"Ready to move · waiting for movement confirmation";independentPrevious=self.Position;
        }
        catch (CollisionGeometryLoadingException e)
        {
            renewed=false;
            StopIndependentWalk(e.Message,true);
        }
        catch (Exception e) when ((e is WalkingRouteException or CrossingBlocked) && CanRerouteVenture())
        {
            renewed=false;
            RerouteVenture(now,e.Message,shortcut:e is CrossingBlocked);
        }
        catch (WalkingRouteException e) when (!independentDirectOnly && independentRouteRetries < MaxRouteRetries &&
            !(estateTrip is { Mode:3, Stage:2, Door:>0, MovementRetries:0 } && fleetRun?.Step==FleetStep.Workshop &&
              e.Message.Contains("No connected walkable route",StringComparison.Ordinal)))
        {
            renewed = false;
            independentSpeed = 0;
            independentHeading = null;
            independentRouteRetries++;
            var delaySeconds = 1 << independentRouteRetries;
            independentRetryAt = now.AddSeconds(delaySeconds);
            independentWalkStatus = $"Route blocked · retry {independentRouteRetries}/{MaxRouteRetries} in {delaySeconds}s";
            RecordTravelPrompt(independentWalkStatus, new { reason = e.Message, run = independentNavigationRun });
        }
        catch (Exception e)
        {
            renewed = false;
            var reason = e is WalkingRouteException && independentRouteRetries > 0
                ? $"{e.Message} Route retries used: {independentRouteRetries}/{MaxRouteRetries}."
                : e.Message;
            if(e is WalkingRouteException {SearchFailed:true} && independentRouteRetries==MaxRouteRetries &&
                OwnedVentureQuest is {} visit && !independentStepSent)
            {
                visit.RouteFailure=reason;
                visit.BlockedSequence=independentSequence;
                visit.BlockedWalk=independentNavigationRun;
            }
            if(!independentSupportPaused && e is not MovementInputUnavailable)RememberStoppedRoute(reason);
            StopIndependentWalk(reason);
            independentWalkFailure = independentLastWalkFailure = reason;
            Log.Warning(e, "Independent navigation stopped");
        }
        finally{
            independentCollision.EndLiveDecision();
            if(!renewed){independentPulseUntil=default;independentLease.Revoke();independentMoving=false;}
        }
    }
    private string? GroundPauseReason()
    {
        if(VisibleFollowAddon("SystemMenu"))return "Paused · close the system menu";
        if(VisibleFollowAddon("SelectYesno"))return "Paused · waiting for the confirmation window";
        if(QuestConversationVisible())return "Paused · close the conversation";
        if(FollowStopTextEntryActive())return "Paused · waiting for chat or text entry";
        if(HelperInCutscene())return "Paused · waiting for the cutscene";
        if(Conditions[ConditionFlag.Casting])return "Paused · waiting for the cast";
        if(Conditions[ConditionFlag.OccupiedInEvent]||Conditions[ConditionFlag.OccupiedInQuestEvent])
            return "Paused · waiting for the current interaction";
        return null;
    }
    private bool IndependentMovementWindow()=>QuestConversationVisible()||VisibleFollowAddon("SelectYesno")||VisibleFollowAddon("SystemMenu");
    private bool IndependentOtherTravelBusy(){try{return LifestreamBusy();}catch{return false;}}
    private void DisposeIndependentWalk(){FinishLearnedWalk();if(routeWriter!=null)SaveIndependentRoutes(true);StopIndependentWalk("Plugin unloaded");independentForwardHook?.Dispose();independentForwardHook=null;independentFlightHook?.Dispose();independentFlightHook=null;}
}


