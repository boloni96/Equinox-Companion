namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private static bool AutoVentureTour(VRequest request)=>
        request.Action==SupplyAction.Normal && !request.AtBell && !request.Joint;

    private bool CanDeferAutoVentures(VRun run)=>AutoVentureTour(run.Request) &&
        fleetWatch is {} watch && watch.Pairing==config.PairingKey && watch.PersonId==run.Request.Person;

    private VRun? PausedAutoVentures=>WaitingForVentureFleet && ventureRun is {} run &&
        CanDeferAutoVentures(run)?run:null;

    // Only after a real tour owns the original login and visit history can we
    // free the route for that tour's single-character bell visits. A failed
    // start still needs its old route to get home. Keep scoped runs parked.
    private void CompleteWatchedRound(FleetTour tour,SharedPerson person)
    {
        if(PausedAutoVentures is not {} run || run.Pause is not {} pause ||
            pause.Watch.Run!=tour || run.Visits!=tour.Visits || run.Origin!=tour.Starter ||
            !Player.IsLoaded || Player.ContentId!=run.Owner || CurrentSharedCharacter() is not {} current ||
            !AutoVisitHistory.CanHandOffRound(person,run.Origin,current,run.Owner,pause.ReturnId,
                ventureWatcher,run.Returning,run.Stops.Count,run.Request.Watch?null:run.Request.Characters))return;
        SaveVentureProgress(run,DateTimeOffset.UtcNow,finished:true);
        StopVentures(VentureCounts(run)+(run.Posted>0?$" · {run.Posted} listed":"")+
            VentureBellPolicy.UnlockSummary(run.UnlockNeeded)+(run.LastSkip==""?"":" · "+run.LastSkip)+
            " · continuing with submarines");
    }

    private bool CanRevisit(AutoVisitHistory visits,string id,DateTimeOffset now)=>
        visits.CanVisit(id,VSnapshot(id),now.ToUnixTimeSeconds(),r=>VOrder(VK(id,r)).Enabled);

    // Use the same permission, retry, grouping and verification rules as the
    // initial selection. A manual run keeps its original character selection.
    private SharedCharacter[] NextVentureStops(SharedPerson person,SharedCharacter current,SharedCharacter home,
        AutoVisitHistory visits,DateTimeOffset now,VRun? run=null)
    {
        var directory=VentureProfiles();
        bool watch=run==null || run.Request.Watch;
        bool includeMaterials=workshopHelp!=null && CanShopAhead();
        var ready=new List<SharedCharacter>();
        foreach(var c in person.Characters)
        {
            if(!watch && !run!.Request.Characters.Contains(c.Id))continue;
            if(run?.Deferred.ContainsKey(c.Id)==true && VS.Review.Contains(c.Id))continue;
            if(c.Id!=current.Id && GardenServiceAccount(c)<0 || !CanRevisit(visits,c.Id,now))continue;
            var pending=VentureChecks(directory,c.Id,now,watch);
            if(!VentureDue(c.Id,now,watch && c.Id!=current.Id,true,pending.Length>0,
                materialStops:run?.MaterialStops,includeMaterials:includeMaterials))continue;
            ready.Add(c);
            if(run!=null && pending.Length>0)run.Verify[c.Id]=pending;
        }
        return AutoVisitHistory.OrderStops(ready,current.Id,home.Id);
    }

    // Called only after the bell, storage and supply actions have finished,
    // before committing a character switch back to the original login.
    private bool ContinueBeforeHome(VRun run,SharedCharacter current,DateTimeOffset now)
    {
        if(!AutoVentureTour(run.Request) || run.FleetStartFailed || run.Request.Watch && ventureWatcher!=run.Request.Person ||
            config.SharedRoster?.People.FirstOrDefault(p=>p.Id==run.Request.Person) is not {} person ||
            !AutoVisitHistory.CanContinue(person,run.Origin,current,Player.ContentId))return false;

        if(CanDeferAutoVentures(run))
        {
            var priority=FleetPriorityState(now,false);
            if(priority==null && now-run.Started<TimeSpan.FromSeconds(15))
            {
                ventureStatus="Rechecking submarine timers before returning";
                return true;
            }
            if(priority==true)
            {
                PauseVenturesForFleet(run,current,now);
                return true;
            }
        }
        if(!ventureSynced)
        {
            if(ventureExchange==null || now-run.Started>=TimeSpan.FromSeconds(15))return false;
            ventureStatus="Checking paired venture plans before returning";
            return true;
        }
        var added=NextVentureStops(person,current,run.Origin,run.Visits,now,run);
        if(added.Length==0)return false;
        foreach(var stop in added)run.Stops.Enqueue(stop);
        foreach(var stop in added)run.Deferred.Remove(stop.Id);
        SaveVentureProgress(run,now);
        run.Count+=added.Length;
        run.Returning=false;
        run.Go(VStage.Prepare,now,120);
        VentureNote(current.Name,$"Rechecked venture timers · {added.Length} ready · continuing to {run.Target.Name}");
        return true;
    }

    private bool ContinueAfterFleet(FleetTour tour,DateTimeOffset now)
    {
        if(tour.Starter is not {} home || !Player.IsLoaded || assignedLogin!=null || titleLoginProbe.Active ||
            CurrentSharedCharacter() is not {} current ||
            config.SharedRoster?.People.FirstOrDefault(p=>p.Id==tour.Person) is not {} person ||
            !AutoVisitHistory.CanContinue(person,home,current,Player.ContentId))return false;

        // Only a normal Auto Ventures tour can resume on the last operator.
        // Preparation, scans and GC runs must still restore their exact owner.
        if(PausedAutoVentures is {} run && fleetWatch?.Run==tour && run.Pause is {} pause &&
            run.Visits==tour.Visits && run.Origin.Id==home.Id)
        {
            run.Owner=Player.ContentId;
            run.Pause=pause with {ReturnId=current.Id};
            LogVoyage("",$"Continuing Auto Ventures from {current.Name} · original character {home.Name}");
            FinishTour(tour);
            return true;
        }
        if(VentureBusy || tour.VenturesRequested || ventureWatcher!=tour.Person ||
            !VoyagesPaired || gcAfterTrade!=null || gatherStorageTrip!=null)return false;
        var ready=NextVentureStops(person,current,home,tour.Visits,now);
        if(ready.Length==0)return false;

        // Keep the fleet responsible for returning home until paired plans
        // have synced and BeginVentureRoute has accepted at least one stop.
        tour.VenturesRequested=true;
        RequestVentures(person,ready,watch:true,afterFleet:tour);
        if(ventureRequest?.AfterFleet!=tour)return false;
        tour.Deadline=now.AddSeconds(40);
        fleetMessage="Checking paired ventures before returning to "+home.Name;
        return true;
    }
}
