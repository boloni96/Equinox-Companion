using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private Vector3[]? hawthorneApproach;
    private DateTimeOffset hawthorneJumpAt;

    private bool HawthorneRouteActive()=>OwnedVentureQuest is {} visit &&
        visit.RescueStep==independentStep && visit.Enemy==12 &&
        HawthorneRescue.Matches(visit.Quest,independentSequence,independentTerritory,independentGoal);

    private Vector3[]? HawthorneLeg(Vector3 start)
    {
        // Resume on the lower trail directly if we are already past the ledge.
        var exit=WalkingRouteMemory.CompleteManual([HawthorneRescue.Exit],152,start,independentGoal,
            independentRange,IndependentTraversableConnector,independentBlockedTargets);
        if(exit!=null || OwnedVentureQuest is not {JumpSent:false})return exit;
        if(HawthorneRescue.AtLaunch(start))return hawthorneApproach=[start,HawthorneRescue.Launch];
        return hawthorneApproach=WalkingRouteMemory.CompleteManual([HawthorneRescue.Approach],152,start,
            HawthorneRescue.Launch,.1f,IndependentTraversableConnector,independentBlockedTargets);
    }

    private bool HawthorneLandingClear(Vector3 start)
    {
        var end=HawthorneRescue.Landing;
        if(!independentCollision.Ground(start,out var floor) || MathF.Abs(floor.Y-start.Y)>.3f ||
            !independentCollision.Ground(end,out var landing) || MathF.Abs(landing.Y-end.Y)>.4f ||
            !IndependentTraversableConnector(landing,landing+Vector3.UnitX*1.5f))return false;
        // Test the observed arc in short sections, including headroom and width.
        var sweep=new GameFlightCollision();
        Vector3[] bends=[new(-172.4f,4,291.7f),new(-171,4.6f,291.72f),new(-169.5f,3.4f,291.75f),
            new(-168,0.5f,291.77f),new(-166.6f,-4.08f,291.8f),landing];
        foreach(var next in bends){
            if(!AvoidStalledTargets.ClearOfBlocked(start,next,independentBlockedTargets) || !sweep.Clear(start,next))return false;
            start=next;
        }
        return true;
    }

    private unsafe bool UpdateHawthorneCrossing(Vector3 p,DateTimeOffset now,ref bool renewed)
    {
        if(hawthorneJumpAt==default && !HawthorneRescue.AtLaunch(p))return false;
        if(!HawthorneRouteActive() || OwnedVentureQuest is not {} visit || !RescueJournalMatches(visit) ||
            Conditions[ConditionFlag.Unconscious] || Conditions[ConditionFlag.Mounted] || Conditions[ConditionFlag.InDutyQueue] ||
            visit.Skip || QuestToolsOtherOperation(true))
            throw new InvalidOperationException("Hawthorne shortcut stopped because the quest or player state changed.");
        if(hawthorneJumpAt==default)
        {
            var actions=ActionManager.Instance();
            if(visit.JumpSent || actions==null || actions->ActionQueued || actions->AnimationLock>0 ||
                actions->GetActionStatus(ActionType.GeneralAction,2)!=0 || !HawthorneLandingClear(p))
                throw new InvalidOperationException("Could not verify the Hawthorne jump and landing. Cross manually and retry Helper.");
            if(!TryMovementInput(ActivateGroundInput))return true;
            if(!actions->UseAction(ActionType.GeneralAction,2))
                throw new InvalidOperationException("The game declined the Hawthorne jump. Cross manually and retry Helper.");
            visit.JumpSent=true;
            hawthorneJumpAt=now;
            RecordTravelPrompt("Hawthorne jump requested",new{run=independentNavigationRun});
        }
        else if(!HawthorneRescue.InCrossing(p,now-hawthorneJumpAt))
            throw new InvalidOperationException("Hawthorne landing unconfirmed. Check your position and retry Helper.");
        else if(HawthorneRescue.AtLanding(p) && independentCollision.Ground(p,out var ground) && MathF.Abs(p.Y-ground.Y)<.15f)
        {
            RecordTravelPrompt("Hawthorne landing confirmed",new{run=independentNavigationRun});
            independentWalkedPoints.Clear();independentWalkedPoints.Add(p);
            independentPrevious=independentLastProgress=p;
            independentProgressAt=now;
            independentPath=null;
            if(!StartManualOpening(p))
                throw new InvalidOperationException("The lower Hawthorne trail is blocked. Check your position and retry Helper.");
            return true;
        }
        else if(now-hawthorneJumpAt>TimeSpan.FromMilliseconds(420) && p.X<HawthorneRescue.Launch.X+1)
            throw new InvalidOperationException("Hawthorne jump was blocked. Check your position and retry Helper.");

        // Keep the existing revocable movement lease. Normal input, chat, combat,
        // loss of the quest, or a missed frame still returns control to the player.
        independentHeading=MathF.Atan2(1,.02f);independentSpeed=1;
        independentMoving=true;independentLease.Arm(DateTimeOffset.UtcNow);independentPulseUntil=independentLease.Until;
        renewed=true;independentWalkStatus="Crossing the Hawthorne ledge · verifying landing";
        return true;
    }
}
