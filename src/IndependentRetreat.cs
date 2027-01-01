using System.Numerics;
using Dalamud.Game.ClientState.Conditions;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private readonly WalkingTrail walkingTrail=new();
    private bool retreatLeavingContact;
    private int progressInputCount;

    // These routes have their own movement/arrival contracts. Do not reverse
    // over a recorded jump, a plot entry, an escort action or a mounted leg.
    private bool OrdinaryGroundLeg=>!independentDirectOnly && !independentEscortWaypoint &&
        crossingApproach==null && independentEntranceForward==null && rescueAdjustment==null &&
        !Conditions[ConditionFlag.Mounted] && !Conditions[ConditionFlag.MountOrOrnamentTransition] &&
        !Conditions[ConditionFlag.Jumping];

    private bool TryTrailRetreat(Vector3 here,Vector3 blocked,DateTimeOffset now,string reason,bool contact=false)
    {
        if(independentBacktracking || !OrdinaryGroundLeg || independentInputOverrides==0 ||
            !WalkingTrail.CanTry(here,independentRetreats) || !WalkingTrail.Finite(blocked))return false;
        bool Clear(Vector3 from,Vector3 to)
        {
            if(!AvoidStalledTargets.ClearOfBlocked(from,to,independentBlockedTargets) ||
                !AvoidStalledTargets.ClearOfBlocked(from,to,[blocked]))return false;
            if(contact && from==here)return independentCollision.CheckDeparture(from,to);
            return independentCollision.Traverse(from,to);
        }
        var reverse=walkingTrail.Retreat(here,Clear);
        if(reverse.Length<2)return false;

        independentLease.Revoke();
        independentSpeed=0;
        independentMoving=false;
        independentHeading=null;
        independentRetreats.Add(here);
        independentRecentBlocks.Add(independentTerritory,Player.CurrentWorld.RowId,blocked,now);
        if(!independentBlockedTargets.Contains(blocked))independentBlockedTargets.Add(blocked);
        // Drop the old solution before moving, including any calculated tail.
        // Keep the owner, goal, interaction and original caller's deadline.
        if(independentSearch!=null)independentLastSearchDiagnostic=independentSearch.DiagnosticSnapshot();
        independentSearch=null;
        independentPendingPath=recordedLeg=null;
        independentManualOpening=false;
        independentPath=reverse;
        independentWaypoint=1;
        independentCheckedWaypoint=-1;
        independentBacktracking=true;
        retreatLeavingContact=contact;
        independentBacktrackUntil=now.AddSeconds(6);
        independentProgressAt=now;
        independentPrevious=independentLastProgress=here;
        independentPhaseTimer.SetPlanning(false,now);
        RecordTravelPrompt("Navigation backtrack started",new{run=independentNavigationRun,reason,contact,
            blocked=FollowTravelPosition.From(blocked),goal=FollowTravelPosition.From(independentGoal),
            points=reverse.Select(FollowTravelPosition.From).ToArray()});
        independentWalkStatus="Backing up along the checked path";
        return true;
    }

    private void ReplanAfterRetreat(Vector3 here,DateTimeOffset now,string outcome)
    {
        independentLease.Revoke();
        independentMoving=false;
        independentHeading=null;
        independentSpeed=0;
        independentBacktracking=retreatLeavingContact=independentSupportPaused=false;
        independentGroundReadiness.Reset();
        independentPath=independentPendingPath=null;
        independentWaypoint=0;
        independentCheckedWaypoint=-1;
        independentWalkedPoints.Clear();
        independentWalkedPoints.Add(here);
        walkingTrail.Reset();
        walkingTrail.Observe(here);
        independentLastProgress=independentPrevious=here;
        progressInputCount=independentInputOverrides;
        independentProgressAt=independentPlanningSince=now;
        independentPhaseTimer.SetPlanning(true,now);
        independentReplans++;
        // Construct only after registering the obstruction. Never rejoin the
        // old manual section before the search has considered the new block.
        independentSearch=CreateIndependentSearch(here,independentGoal,independentRange);
        shortTargetCandidate=(independentInteractionRegion || independentObjectRangeArrival) &&
            Vector3.DistanceSquared(here,independentGoal)<=16*16 ? 0 : ShortTargetApproach.CandidateCount;
        RecordTravelPrompt("Navigation backtrack complete",new{run=independentNavigationRun,outcome,
            position=FollowTravelPosition.From(here),goal=FollowTravelPosition.From(independentGoal)});
        independentWalkStatus="Checking another route to the same destination";
    }

    // Called after normal pause, movement ownership and cancellation checks.
    // No forward lookahead, corner skipping or side detours on a reverse leg.
    private bool TickTrailRetreat(Vector3 here,DateTimeOffset now)
    {
        var path=independentPath!;
        if(!OrdinaryGroundLeg || path==null || independentWaypoint<1)
            throw new WalkingRouteException("Ground movement changed during the retreat.");
        bool supported=independentCollision.Ground(here,out _);
        if(supported)
        {
            retreatLeavingContact=independentSupportPaused=false;
            independentGroundReadiness.Reset();
        }
        while(independentWaypoint<path.Length &&
            WalkingTrail.Reached(path[independentWaypoint-1],path[independentWaypoint],here))independentWaypoint++;
        bool done=independentWaypoint>=path.Length;
        bool expired=now>=independentBacktrackUntil;
        bool stalled=independentLease.Stalled(now,independentProgressAt,true);
        if(done || expired || stalled)
        {
            if(!supported)throw new WalkingRouteException("Could not regain stable footing. Movement stopped.");
            ReplanAfterRetreat(here,now,done?"clear":expired?"time limit":"retreat stalled");
            return false;
        }
        var next=path[independentWaypoint];
        bool clear=CollisionRouteSearch.Horizontal(here,next)<=1.3f &&
            AvoidStalledTargets.ClearOfBlocked(here,next,independentBlockedTargets) &&
            (supported ? independentCollision.Traverse(here,next) :
                retreatLeavingContact && independentWaypoint==1 &&
                Vector3.DistanceSquared(here,path[0])<=.25f*.25f && independentCollision.CheckDeparture(here,next));
        if(!clear)
        {
            if(!supported)throw new WalkingRouteException("The first step back lost support. Movement stopped.");
            ReplanAfterRetreat(here,now,"reverse path changed");
            return false;
        }
        if(Vector3.DistanceSquared(here,independentLastProgress)>.1f*.1f)
        {
            independentLastProgress=here;
            independentProgressAt=now;
            independentPhaseTimer.Progress(now);
        }
        var delta=next-here;
        independentHeading=MathF.Atan2(delta.X,delta.Z);
        independentSpeed=Math.Clamp(CollisionRouteSearch.Horizontal(here,next),.20f,.48f);
        independentSteeringAt=now;
        if(!TryMovementInput(ActivateGroundInput))return false;
        independentMoving=true;
        independentLease.ArmRetreat(DateTimeOffset.UtcNow);
        independentPulseUntil=independentLease.Until;
        independentPrevious=here;
        independentWalkStatus=$"Backing up along the checked path · {independentWaypoint}/{path.Length-1}";
        return true;
    }
}
