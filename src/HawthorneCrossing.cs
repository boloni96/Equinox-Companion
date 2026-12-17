using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private Vector3[]? crossingApproach;
    private RecordedCrossing? crossingRoute;
    private DateTimeOffset crossingAt;
    private sealed class CrossingBlocked(string message):InvalidOperationException(message) { }

    private void ClearCrossing()
    {
        crossingApproach=null;crossingRoute=null;crossingAt=default;
    }

    private unsafe RecordedCrossing? ActiveCrossing()
    {
        if(OwnedVentureQuest is not {Skip:false} visit || independentStepSent || !Player.IsLoaded ||
            Player.ContentId!=independentQuestCharacter || Player.CurrentWorld.RowId!=Player.HomeWorld.RowId ||
            Client.TerritoryType!=independentTerritory)return null;
        var route=RecordedCrossing.For(visit.Quest,independentSequence,independentStep,independentTerritory,
            independentQuestTargetId,independentGoal);
        if(route==null)return null;
        if(route==RecordedCrossing.Hawthorne)return visit.Enemy==12 && RescueJournalMatches(visit)?route:null;
        var journal=QuestManager.Instance();
        return visit.OfferNpc==1008950 && visit.OfferTerritory==132 && journal!=null &&
            !journal->IsQuestAccepted(visit.Quest) && !QuestManager.IsQuestComplete(visit.Quest)?route:null;
    }

    private Vector3[]? CrossingLeg(RecordedCrossing route,Vector3 start,float limit)
    {
        // A manual crossing or a restart on the lower level needs only the exit.
        var exit=WalkingRouteMemory.CompleteManual([route.Exit],route.Territory,start,independentGoal,
            limit,IndependentTraversableConnector,independentBlockedTargets);
        if(exit!=null || route.OnLowerTrail(start) || OwnedVentureQuest is not {} visit ||
            (route.Jump?visit.PlazaJumpSent:visit.HawthorneDropStarted) ||
            ActiveVentureRecovery(independentGoal)?.AvoidShortcut==true)return exit;
        Vector3[]? approach=route.AtEntry(start)?[start,route.Entry]:
            WalkingRouteMemory.CompleteManual([route.Approach],route.Territory,start,
                route.Entry,.1f,IndependentTraversableConnector,independentBlockedTargets);
        if(approach!=null){crossingApproach=approach;crossingRoute=route;}
        return approach;
    }

    private void VerifyCrossing(RecordedCrossing route,Vector3 p)
    {
        if(!independentCollision.Ground(p,out var floor) || MathF.Abs(floor.Y-p.Y)>.3f)
            throw new CrossingBlocked(route.Name+" · entry surface unavailable");
        if(!independentCollision.Ground(route.Landing,out var landing) || MathF.Abs(landing.Y-route.Landing.Y)>.4f ||
            !IndependentTraversableConnector(landing,route.Exit.Points[1]))
            throw new CrossingBlocked(route.Name+" · landing or onward trail blocked");
        int segment=route.BlockedSegment(p,independentCollision.Blocked,independentBlockedTargets);
        if(segment>=0)throw new CrossingBlocked($"{route.Name} · recorded passage blocked at segment {segment}");
    }

    private unsafe bool UpdateRecordedCrossing(Vector3 p,DateTimeOffset now,ref bool renewed)
    {
        if(crossingRoute is not {} route || crossingAt==default && !route.AtEntry(p))return false;
        if(ActiveCrossing()!=route || OwnedVentureQuest is not {} visit ||
            Conditions[ConditionFlag.Unconscious] || Conditions[ConditionFlag.InFlight] ||
            Conditions[ConditionFlag.InDutyQueue] || QuestToolsOtherOperation(true))
            throw new InvalidOperationException(route.Name+" · quest or player state changed.");
        if(crossingAt==default)
        {
            // Only the city recording includes an on-foot jump.
            if(route.Jump && WaitForGroundDismount(now)){independentProgressAt=now;return true;}
            if(route.Jump?visit.PlazaJumpSent:visit.HawthorneDropStarted)
                throw new CrossingBlocked(route.Name+" · crossing already attempted");
            VerifyCrossing(route,p);
            if(!TryMovementInput(ActivateGroundInput))return true;
            crossingAt=now;
            if(!route.Jump)visit.HawthorneDropStarted=true;
            RecordTravelPrompt("Venture crossing started",new{run=independentNavigationRun,route.Name,route.Jump,
                start=FollowTravelPosition.From(p),landing=FollowTravelPosition.From(route.Landing)});
        }
        else if(!route.InBounds(p,now-crossingAt))
            throw new CrossingBlocked(route.Name+" · left the recorded passage or landing unconfirmed");
        else if(route.AtLanding(p) && independentCollision.Ground(p,out var ground) && MathF.Abs(p.Y-ground.Y)<.2f)
        {
            RecordTravelPrompt("Venture landing confirmed",new{run=independentNavigationRun,route.Name,at=FollowTravelPosition.From(p)});
            independentWalkedPoints.Clear();independentWalkedPoints.Add(p);
            independentPrevious=independentLastProgress=p;
            independentProgressAt=independentPlanningSince=now;
            independentPath=null;
            if(!StartManualOpening(p))
            {
                independentManualOpening=false;
                if(route.Jump)shortTargetCandidate=0;
                independentSearch=CreateIndependentSearch(p,independentGoal,independentRange);
                independentPhaseTimer.Begin(now);
            }
            return true;
        }
        else if(now-crossingAt>TimeSpan.FromMilliseconds(550) && CollisionRouteSearch.Horizontal(p,route.Entry)<1)
            throw new CrossingBlocked(route.Name+" · no movement from entry");

        if(route.Jump && !visit.PlazaJumpSent)
        {
            if(route.MissedJump(p))throw new CrossingBlocked(route.Name+" · missed takeoff");
            if(route.JumpWindow(p))
            {
                var actions=ActionManager.Instance();
                if(actions==null || actions->ActionQueued || actions->AnimationLock>0 ||
                    actions->GetActionStatus(ActionType.GeneralAction,2)!=0)
                {
                    independentWalkStatus="Checking jump availability";
                    return true;
                }
                if(!actions->UseAction(ActionType.GeneralAction,2))
                    throw new CrossingBlocked(route.Name+" · game declined jump");
                visit.PlazaJumpSent=true;
                RecordTravelPrompt("Venture plaza jump requested",new{run=independentNavigationRun,at=FollowTravelPosition.From(p)});
            }
        }

        var aim=route.Aim(p);
        independentHeading=MathF.Atan2(aim.X-p.X,aim.Z-p.Z);independentSpeed=1;
        independentMoving=true;independentLease.Arm(DateTimeOffset.UtcNow);independentPulseUntil=independentLease.Until;
        renewed=true;independentWalkStatus=route.Name+" · following the recorded descent";
        return true;
    }
}
