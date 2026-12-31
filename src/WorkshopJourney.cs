using Dalamud.Game.ClientState.Conditions;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private WorkshopJourney? workshopJourney;
    private DateTimeOffset workshopJourneyDeadline;

    private sealed record WorkshopHomeResume(NativeWorldTrip Trip,WorkshopHomeGuard Guard,
        WorkshopQueueSave Queue,WorkshopBatchCheckpoint? Saved,bool StopAtEnd,bool RecoverAll);
    private WorkshopHomeResume? workshopHomeResume;

    private void BeginWorkshopHome(WorkshopQueueSave queue,WorkshopBatchCheckpoint? saved,uint home,ulong company,
        bool stopAtEnd,bool recoverAll)
    {
        var guard=new WorkshopHomeGuard(queue,home,company);
        if(!guard.Matches(queue,Player.ContentId,home,company) ||
            saved!=null && (!saved.Matches(queue,Player.ContentId,home,company) || saved.VerifyFrames))
            throw new InvalidOperationException("Check the original FC, home world and saved workshop batch before travelling.");
        if(!StartNativeWorldTravel(home,"workshop-resume") || nativeWorldTrip is not {} trip)
            throw new InvalidOperationException("Workshop return · "+nativeTravelStatus);
        workshopHomeResume=new(trip,guard,queue,saved,stopAtEnd,recoverAll);
        workshopJourneyDeadline=default;
        workshopActive=queue;workshopRunning=workshopQueueRun=true;
        workshopStatus="Returning home to resume "+queue.Name;
        RecordTravelPrompt("Workshop resume returning home",new{home,company,queue.Name,queue.Completed});
    }

    private void TickWorkshopHome(WorkshopHomeResume request,DateTimeOffset now)
    {
        var trip=request.Trip;
        if(!config.EnableWorkshop || !config.EnableRetriever || nativeWorldTrip!=null && nativeWorldTrip!=trip)
        {StopWorkshop("Workshop return cancelled. Queue preserved.");return;}
        // Native travel owns loading, DC logout, character selection and its own timeout.
        if(nativeWorldTrip==trip){workshopStatus="Workshop return · "+nativeTravelStatus;return;}
        if(!trip.Arrived){StopWorkshop("Workshop return stopped · "+nativeTravelStatus);return;}
        if(workshopJourneyDeadline==default)workshopJourneyDeadline=now.AddMinutes(2);
        if(now>=workshopJourneyDeadline){StopWorkshop("Home FC or inventory not ready. Queue preserved.");return;}
        workshopStatus="Home · verifying workshop owner, FC and inventory";
        if(!Player.IsLoaded || Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51])return;
        if(Player.ContentId!=trip.Character || Player.CurrentWorld.RowId!=trip.Home || Player.HomeWorld.RowId!=trip.Home)
        {StopWorkshop("Workshop return character or world changed. Queue preserved.");return;}
        var company=FrameCompany();
        if(company==0 || !FleetBagsLoaded() || StorageOperationsPending() || retrievalCatalog==null ||
            HelperInCutscene() || now<characterReadyAt)return;
        var current=config.WorkshopQueues.FirstOrDefault(q=>q.Character==Player.ContentId);
        if(!request.Guard.Matches(current,Player.ContentId,trip.Home,company))
        {StopWorkshop("FC or queue changed on the way home. Check the saved batch.");return;}
        // Run every normal preflight a second time against the live owner and queue.
        workshopHomeResume=null;workshopRunning=workshopQueueRun=false;
        ResumeWorkshopBatch(request.Queue,request.Saved,null,request.StopAtEnd,request.RecoverAll);
    }

    private void BeginWorkshopJourney(WorkshopQueueSave queue, int batchCount, bool splitReturn=false)
    {
        var world = Player.CurrentWorld.RowId;
        if (world == 0 || world != Player.HomeWorld.RowId || queue.House.Length != 0 && queue.World != world)
            throw new InvalidOperationException("Return to your home world to run this FC workshop queue.");
        if (WorkshopInProgress || FrameConflict() || estateTrip != null || estateHomeReturn != null ||
            nativeHousingTrip != null || deliveryRun.Length != 0 || fleetTour != null ||
            Conditions[ConditionFlag.OccupiedSummoningBell] || VisibleFollowAddon("FreeCompanyChest"))
            throw new InvalidOperationException("Finish the active routine or close the storage window first.");

        workshopJourney = new(queue, world, FrameCompany(), batchCount){SplitReturn=splitReturn};
        workshopJourneyDeadline = DateTimeOffset.UtcNow.AddMinutes(6);
        workshopActive = queue;
        workshopSingleDelivery = false;
        workshopRunning = workshopQueueRun = true;
        workshopNext = default;
        workshopStatus = "Preparing to travel to the FC workshop";
    }

    private void TickWorkshopJourney(WorkshopJourney journey, DateTimeOffset now)
    {
        if (!config.EnableWorkshop || !config.EnableRetriever || now > workshopJourneyDeadline)
        {
            StopWorkshop(now > workshopJourneyDeadline ? "FC workshop travel timed out. Queue preserved." :
                "Workshop automation or Organizer disabled. Queue preserved.");
            return;
        }
        if (Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51]) return;
        var ownTrip = estateTrip?.WorkshopRun == journey;
        if (!Player.IsLoaded || Player.CurrentWorld.RowId != Player.HomeWorld.RowId ||
            !journey.Matches(config.WorkshopQueues.FirstOrDefault(q => q.Character == Player.ContentId),
                Player.ContentId, Player.CurrentWorld.RowId, FrameCompany()) ||
            Conditions[ConditionFlag.InCombat] || Conditions[ConditionFlag.BoundByDuty] ||
            FrameConflict() || nativeHousingTrip != null || estateHomeReturn != null ||
            estateTrip != null && !ownTrip || deliveryRun.Length != 0 || fleetTour != null)
        {
            StopWorkshop("Workshop travel stopped. Check the active character, FC, queue and other routines.");
            return;
        }

        var ready = !ownTrip && WorkshopHouse().Length != 0 && OwnFleetWorkshop() &&
            FleetBagsLoaded() && !HelperInCutscene() && !StorageOperationsPending();
        switch (journey.Step(ownTrip, ready))
        {
            case WorkshopJourneyStep.Depart:
                if (ArtisanDepartureWait(now) is {} wait) { workshopStatus = wait; return; }
                if (VisibleFollowAddon("Request") || VisibleFollowAddon("SelectYesno"))
                {
                    StopWorkshop("Close the open request or confirmation before travelling.");
                    return;
                }
                PauseWorkshop(true);
                StartEstateTravelCommand(EstateTravelCommand.Parse("ws")!.Value);
                if (estateTrip == null) { StopWorkshop("Workshop travel · " + estateTravelStatus); return; }
                estateTrip.WorkshopRun = journey;
                journey.Depart();
                workshopStatus = "Workshop · " + estateTravelStatus;
                return;
            case WorkshopJourneyStep.Wait:
                workshopStatus = ownTrip ? "Workshop · " + estateTravelStatus : "Verifying the FC workshop and inventory";
                return;
            case WorkshopJourneyStep.Stop:
                StopWorkshop("Workshop travel · " + estateTravelStatus);
                return;
            case WorkshopJourneyStep.Resume:
                if(journey.Queue.House.Length>0 && journey.Queue.House!=WorkshopHouse())
                {StopWorkshop("This is not the saved FC workshop. Check the queue before resuming.");return;}
                // The regular start path binds the exact workshop, checks pending receipts
                // and approaches the fabrication station. Never start a second trip here.
                workshopJourney = null;
                workshopRunning = false;
                if(journey.SplitReturn)
                {
                    // A gathering trip is never permission to run the entire queue.
                    ReleaseWorkshopRun("Inside the FC workshop · checking gathered materials");
                    if(workshopSplit is {} split && ReferenceEquals(split.Queue,journey.Queue))
                    {
                        split.Waiting=true;
                        split.Ready=now.AddSeconds(2);
                    }
                    return;
                }
                if(workshopCycle is {Stage:BatchStage.TurnIn} interrupted)
                {
                    ContinueWorkshopTurnIn(interrupted);
                    return;
                }
                if(workshopCycle is {Stage:BatchStage.Travel} cycle)
                {
                    workshopQueueRun=false;
                    cycle.Review(now);
                    return;
                }
                StartWorkshop(true, batchCount: journey.BatchCount);
                return;
        }
    }
}
