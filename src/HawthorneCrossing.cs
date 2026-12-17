using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private Vector3[]? hawthorneApproach;
    private DateTimeOffset hawthorneJumpAt;
    private sealed class HawthorneBlocked(string message):InvalidOperationException(message) { }

    private bool HawthorneRouteActive()=>OwnedVentureQuest is {} visit &&
        visit.RescueStep==independentStep && visit.Enemy==12 &&
        HawthorneRescue.Matches(visit.Quest,independentSequence,independentTerritory,independentGoal);

    private Vector3[]? HawthorneLeg(Vector3 start)
    {
        // Resume on the lower trail directly if we are already past the ledge.
        var exit=WalkingRouteMemory.CompleteManual([HawthorneRescue.Exit],152,start,independentGoal,
            independentRange,IndependentTraversableConnector,independentBlockedTargets);
        if(exit!=null || HawthorneRescue.OnLowerTrail(start) || OwnedVentureQuest is not {JumpSent:false} ||
            ActiveVentureRecovery(independentGoal)?.AvoidShortcut==true)return exit;
        if(HawthorneRescue.AtLaunch(start))return hawthorneApproach=[start,HawthorneRescue.Launch];
        return hawthorneApproach=WalkingRouteMemory.CompleteManual([HawthorneRescue.Approach],152,start,
            HawthorneRescue.Launch,.1f,IndependentTraversableConnector,independentBlockedTargets);
    }

    private void VerifyHawthorneJump(Vector3 start)
    {
        var end=HawthorneRescue.ExpectedLanding(start);
        if(!independentCollision.Ground(start,out var floor) || MathF.Abs(floor.Y-start.Y)>.3f)
            throw new HawthorneBlocked("Takeoff surface unavailable");
        if(!independentCollision.Ground(end,out var landing) || MathF.Abs(landing.Y-end.Y)>.4f ||
            !IndependentTraversableConnector(landing-Vector3.UnitX,landing) ||
            !IndependentTraversableConnector(landing,landing+Vector3.UnitX*1.5f))
            throw new HawthorneBlocked("Landing or onward trail blocked");
        // Translate the recorded arc to the actual launch point. No fixed
        // world-space samples from the old, later takeoff.
        var sweep=new GameFlightCollision();
        var segment=0;
        foreach(var next in HawthorneRescue.Arc(start,landing)){
            segment++;
            if(!AvoidStalledTargets.ClearOfBlocked(start,next,independentBlockedTargets))
                throw new HawthorneBlocked("Previous obstruction on the jump arc");
            if(!sweep.Clear(start,next))
                throw new HawthorneBlocked($"Jump clearance failed at segment {segment} · {sweep.LastProbe}");
            start=next;
        }
    }

    private unsafe bool UpdateHawthorneCrossing(Vector3 p,DateTimeOffset now,ref bool renewed)
    {
        if(hawthorneJumpAt==default && !HawthorneRescue.AtLaunch(p))return false;
        if(!HawthorneRouteActive() || OwnedVentureQuest is not {} visit || !RescueJournalMatches(visit) ||
            Conditions[ConditionFlag.Unconscious] || Conditions[ConditionFlag.InFlight] || Conditions[ConditionFlag.InDutyQueue] ||
            visit.Skip || QuestToolsOtherOperation(true))
            throw new InvalidOperationException("Hawthorne shortcut stopped because the quest or player state changed.");
        if(hawthorneJumpAt==default)
        {
            // This measured arc is for a jump on foot. Ride to the launch
            // and recheck the surface after the transition completes.
            if(WaitForGroundDismount(now)){independentProgressAt=now;return true;}
            var actions=ActionManager.Instance();
            if(visit.JumpSent || actions==null || actions->ActionQueued || actions->AnimationLock>0 ||
                actions->GetActionStatus(ActionType.GeneralAction,2)!=0)
                throw new HawthorneBlocked("Jump action unavailable");
            VerifyHawthorneJump(p);
            if(!TryMovementInput(ActivateGroundInput))return true;
            if(!actions->UseAction(ActionType.GeneralAction,2))
                throw new HawthorneBlocked("The game declined the Hawthorne jump");
            visit.JumpSent=true;
            hawthorneJumpAt=now;
            RecordTravelPrompt("Hawthorne jump requested",new{run=independentNavigationRun,
                start=FollowTravelPosition.From(p),landing=FollowTravelPosition.From(HawthorneRescue.ExpectedLanding(p))});
        }
        else if(!HawthorneRescue.InCrossing(p,now-hawthorneJumpAt))
            throw new HawthorneBlocked("Hawthorne landing unconfirmed");
        else if(HawthorneRescue.AtLanding(p) && independentCollision.Ground(p,out var ground) && MathF.Abs(p.Y-ground.Y)<.15f)
        {
            RecordTravelPrompt("Hawthorne landing confirmed",new{run=independentNavigationRun});
            independentWalkedPoints.Clear();independentWalkedPoints.Add(p);
            independentPrevious=independentLastProgress=p;
            independentProgressAt=now;
            independentPath=null;
            if(!StartManualOpening(p))
                throw new HawthorneBlocked("The lower Hawthorne trail is blocked");
            return true;
        }
        else if(now-hawthorneJumpAt>TimeSpan.FromMilliseconds(420) && p.X<HawthorneRescue.Launch.X+1)
            throw new HawthorneBlocked("Hawthorne jump was blocked");

        // Keep the existing revocable movement lease. Normal input, chat, combat,
        // loss of the quest, or a missed frame still returns control to the player.
        independentHeading=MathF.Atan2(1,.02f);independentSpeed=1;
        independentMoving=true;independentLease.Arm(DateTimeOffset.UtcNow);independentPulseUntil=independentLease.Until;
        renewed=true;independentWalkStatus="Crossing the Hawthorne ledge · verifying landing";
        return true;
    }
}
