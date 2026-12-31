using Dalamud.Game.ClientState.Conditions;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // The live run retains its original owner, return destination, approved
    // class plan and counters. Only the named Always ON fleet may run now.
    private sealed record VentureFleetPause(FleetWatch Watch,string ReturnId,
        Dictionary<string,VentureGearRules> Rules,Dictionary<string,int> Starters);
    private bool WaitingForVentureFleet=>ventureRun is {Stage:VStage.WaitFleet,Pause:{} pause} &&
        pause.Watch==fleetWatch && pause.Watch.Pairing==config.PairingKey;

    private bool MayPauseForFleet(VRun run)=>!run.Request.Joint && !run.Request.AtBell &&
        run.Request.Action is SupplyAction.Prepare or SupplyAction.Scan or SupplyAction.GcRequests &&
        fleetWatch is {} watch && watch.PersonId==run.Request.Person && watch.Pairing==config.PairingKey;

    private Dictionary<string,int> QueuedStarters(VRun run)
    {
        var ids=run.Stops.Select(c=>c.Id).ToHashSet();
        return VS.Prepare.Where(p=>{
            int split=p.Key.LastIndexOf('/');
            return split>0 && ids.Contains(p.Key[..split]);
        }).ToDictionary(p=>p.Key,p=>p.Value);
    }

    private void PauseVenturesForFleet(VRun run,SharedCharacter current,DateTimeOffset now)
    {
        // Called only after the bell and all transaction windows have closed.
        // Never hold a reservation, a vendor callback or a gil balance across login.
        var watch=fleetWatch!;
        run.Pause=new(watch,current.Id,run.Stops.ToDictionary(c=>c.Id,c=>GearRules(c.Id)),QueuedStarters(run));
        SetYesAlreadyPause(ref ventureDialoguePause,"EquinoxCompanion.Ventures",false);
        run.Go(VStage.WaitFleet,now,180);
        watch.NextCheck=default;
        ventureStatus=run.Returning?"Venture round complete · checking submarines before returning to "+run.Origin.Name:
            $"Paused for submarines · resuming on {run.Target.Name} · {run.Stops.Count} remaining";
        VentureNote(current.Name,ventureStatus);
    }

    private void TickVentureFleetPause(VRun run,DateTimeOffset now)
    {
        // Failed starts must not strand a normal run on its last alt. Only
        // return from the verified owner, never take over a different login.
        if(AutoVentureTour(run.Request) && run.Pause is {} held && held.Watch.Pairing==config.PairingKey &&
            Player.IsLoaded && Player.ContentId==run.Owner && CurrentSharedCharacter() is {} owner &&
            config.SharedRoster?.People.FirstOrDefault(p=>p.Id==run.Request.Person) is {} roster &&
            AutoVisitHistory.CanReturnAfterFailedStart(roster,run.Origin,owner,Player.ContentId,held.ReturnId,
                active:held.Watch.Run!=null || fleetTour!=null || fleetRun!=null || assignedLogin!=null,
                failed:!WaitingForVentureFleet || now>=run.Deadline || run.FleetStartFailed ||
                    held.Watch.Preparing && voyageStart==null))
        {
            if(held.Watch.Preparing && held.Watch==fleetWatch)
            {
                voyageStart=null;
                held.Watch.Preparing=false;
                if(gatheringPausedFor==held.Watch)gatheringPausedFor=null;
            }
            held.Watch.Warning.Reset();
            run.FleetStartFailed=true;
            run.Pause=null;
            run.Returning=run.Stops.Count==0;
            run.LastSkip="Submarine handoff unavailable";
            SaveVentureProgress(run,now);
            VentureNote(owner.Name,run.LastSkip+(run.Returning?" · returning to "+run.Origin.Name:
                " · continuing with "+run.Target.Name));
            run.Go(VStage.Prepare,now,120);
            return;
        }
        if(!WaitingForVentureFleet || run.Pause is not {} pause)
        {StopVentures("Submarine run stopped or changed. Restart the remaining "+run.Title+" when ready.");return;}
        if(pause.Watch.Run!=null || fleetTour!=null || fleetRun!=null)
        {
            // A real tour may take much longer than the normal bell timeout.
            run.Deadline=now.AddMinutes(3);
            return;
        }
        if(now>=run.Deadline)
        {StopVentures("Submarine return unconfirmed · restart "+run.Title+".");return;}
        if(!Player.IsLoaded || character!=Player.ContentId || now<characterReadyAt || assignedLogin!=null ||
            Conditions[ConditionFlag.LoggingOut] || Conditions[ConditionFlag.BetweenAreas] ||
            Conditions[ConditionFlag.BetweenAreas51] || CurrentSharedCharacter() is not {} current)return;
        if(run.Owner!=Player.ContentId || current.ContentId!=Player.ContentId.ToString() || current.Id!=pause.ReturnId)
        {StopVentures("Submarines did not return to the expected character. "+run.Title+" stopped.");return;}
        if(FleetPriorityState(now,false)!=false || !ventureSynced || VentureDuty() || OtherRetainerAdventureWork() ||
            CurrentIndicatorWork(false)!=null || WorkflowWait(now)!=null)return;

        var person=config.SharedRoster?.People.FirstOrDefault(p=>p.Id==run.Request.Person);
        var starters=QueuedStarters(run);
        if(person==null || run.Stops.Any(c=>!person.Characters.Any(live=>AutoVisitHistory.SameLogin(c,live))) ||
            AutoVentureTour(run.Request) && !AutoVisitHistory.CanContinue(person,run.Origin,current,Player.ContentId) ||
            run.Request.Action==SupplyAction.Prepare && (
                starters.Count!=pause.Starters.Count || starters.Any(p=>pause.Starters.GetValueOrDefault(p.Key)!=p.Value) ||
                run.Stops.Any(c=>pause.Rules[c.Id]!=GearRules(c.Id)) ||
                run.RecheckGear && VS.Review.Contains(run.Target.Id)))
        {StopVentures("Roster, gear settings, class choices or transaction holds changed. Review "+run.Title+".");return;}

        run.Pause=null;
        ventureStatus=run.Target.Name+(run.RecheckGear?" · back from submarines · rechecking gear and gil at the bell":
            " · back from submarines · continuing "+run.Title);
        run.RecheckGear=false;
        VentureNote(run.Target.Name,ventureStatus);
        run.Go(VStage.Prepare,now,120);
    }
}
