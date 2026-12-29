using Dalamud.Game.ClientState.Conditions;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private WorkshopJourney? workshopJourney;
    private DateTimeOffset workshopJourneyDeadline;

    private void BeginWorkshopJourney(WorkshopQueueSave queue, int batchCount)
    {
        var world = Player.CurrentWorld.RowId;
        if (world == 0 || world != Player.HomeWorld.RowId || queue.House.Length != 0 && queue.World != world)
            throw new InvalidOperationException("Return to your home world to run this FC workshop queue.");
        if (WorkshopInProgress || FrameConflict() || estateTrip != null || estateHomeReturn != null ||
            nativeHousingTrip != null || deliveryRun.Length != 0 || fleetTour != null ||
            Conditions[ConditionFlag.OccupiedSummoningBell] || VisibleFollowAddon("FreeCompanyChest"))
            throw new InvalidOperationException("Finish the active routine or close the storage window first.");

        workshopJourney = new(queue, world, FrameCompany(), batchCount);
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
                // The regular start path binds the exact workshop, checks pending receipts
                // and approaches the fabrication station. Never start a second trip here.
                workshopJourney = null;
                workshopRunning = false;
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
