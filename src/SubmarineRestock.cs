using FFXIVClientStructs.FFXIV.Client.UI.Info;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private bool BeginFleetRestock(FleetRun run, DateTimeOffset now, uint item = 0, int needed = 0)
    {
        if (!config.RestockSubmarinesFromChest || (item != 0 && (run.RestockUnavailable.Contains(item) || RetrievalHeld(item) >= needed))) return false;
        run.RestockGoals.Clear();
        void Add(uint id, int reserve)
        {
            int goal = Math.Max(Math.Clamp(reserve, 1, 100000), id == item ? needed : 0);
            if (!run.RestockUnavailable.Contains(id) && RetrievalHeld(id) < goal) run.RestockGoals[id] = goal;
        }
        Add(10155, config.SubmarineFuelReserve);
        Add(10373, config.SubmarineRepairReserve);
        if (run.RestockGoals.Count == 0) return false;
        run.Step = FleetStep.Restock;
        run.Deadline = now.AddMinutes(5);
        fleetMessage = "Restocking from the workshop FC chest";
        return true;
    }

    private unsafe void ReleaseFleetChest(FleetRun run)
    {
        if (run.RestockStarted && fleetChestTransfer && chestRunning) StopChest("Submarine restock stopped.");
        if (run.RestockOpened && !chestRunning && SellerAddon("FreeCompanyChest") != null) CloseSellerAddon("FreeCompanyChest");
        run.RestockOpened = run.RestockStarted = false;
    }

    private void FinishFleetRestock(FleetRun run, DateTimeOffset now, string reason)
    {
        RefreshFleetBudget(now);
        ReleaseFleetChest(run);
        if (workshopWalking) { StopIndependentWalk("FC chest restock ended"); workshopWalking = false; }
        if(run.Depositing){
            run.Depositing=false;
            if(run.SweepingLoot){
                run.SweepingLoot=false;
                LogVoyage(run.Vessel,"FC chest loot · "+reason);
                if(FleetBagsLoaded() && RewardDepositPolicy(run).Always && PrepareRewardSpace(run,run.Incoming,now,sweep:true))return;
                run.Step=FleetStep.Panel;run.Deadline=now.AddSeconds(50);fleetNext=now.AddSeconds(1);return;
            }
            if(!FleetBagsLoaded()){
                SkipFleetVessel(run,"Insufficient bag space after FC chest deposit · "+reason);
                return;
            }
            LogVoyage(run.Vessel,(EventExchangeHasSpace(run.RequiredSlots)?"Bag space verified":"Checking remaining voyage rewards and space")+" · "+reason);
            run.Step=FleetStep.Panel;run.Deadline=now.AddSeconds(50);fleetNext=now.AddSeconds(1);
            fleetMessage="Returning to collect "+run.Vessel;
            return;
        }
        var counts = new List<string>();
        bool missing = false;
        foreach (var (id, goal) in run.RestockGoals)
        {
            int held = RetrievalHeld(id);
            if (held < goal) { missing = true; run.RestockUnavailable.Add(id); }
            counts.Add($"{(id == 10155 ? "Tanks" : "Repair kits")} {held}/{goal}");
        }
        LogVoyage(run.Vessel, (missing ? "Skipped remaining restock" : "FC chest restocked") + " · " + string.Join(", ", counts) + " · " + reason);
        run.RoutePrepared = false;
        run.Point = 0;
        run.LastDistance = "";
        run.Step = FleetStep.Panel;
        run.Deadline = now.AddSeconds(50);
        fleetNext = now.AddSeconds(1);
        fleetMessage = "Returning to the voyage control panel";
    }

    private unsafe void TickFleetRestock(FleetRun run, DateTimeOffset now)
    {
        var fc = InfoProxyFreeCompany.Instance();
        if (fc == null || !ulong.TryParse(run.Fc, out var expected) || fc->Id != expected || Player.CurrentWorld.RowId != Player.HomeWorld.RowId)
        { EndFleet("FC identity changed."); return; }
        if (run.Depositing ? !RewardDepositPolicy(run).Allow : !config.RestockSubmarinesFromChest)
        { FinishFleetRestock(run, now, "FC chest restocking disabled"); return; }
        if (run.RestockStarted)
        {
            if (fleetChestTransfer && chestRunning) { fleetMessage = "FC chest · " + chestStatus; return; }
            FinishFleetRestock(run, now, chestStatus);
            return;
        }
        if (chestRunning || localStorageRunning || workshopCombinedStage != 0)
        { FinishFleetRestock(run, now, "Another storage operation is active"); return; }
        if(run.Depositing && SellerAddon("AirShipExplorationResult")!=null){
            CloseSellerAddon("AirShipExplorationResult");fleetNext=now.AddSeconds(1);return;
        }
        if (!CloseFleetMenus(now)) return;
        if (SellerAddon("FreeCompanyChest") != null)
        {
            retrievalError = "";
            StartChest(run.Depositing?4:0, explicitGoals:run.RestockGoals, explicitPages:[20000,20001,20002,20003,20004], explicitQuality:run.Depositing?run.DepositQuality:RetrievalQuality.Any);
            if (!chestRunning) { FinishFleetRestock(run, now, retrievalError); return; }
            fleetChestTransfer = run.RestockOpened = run.RestockStarted = true;
            return;
        }
        var player = Objects.LocalPlayer;
        if (player == null) return;
        if(WorkflowTransitionBusy(now))return;
        var chest = FindWorkshopChest(player.Position);
        if (chest == null) { FinishFleetRestock(run, now, "No company chest found in this workshop"); return; }
        if (!ApproachWorkshopTarget(chest, 4, now)) return;
        if (HousingInteract(chest)) { run.RestockOpened = true; fleetNext = now.AddSeconds(2); }
    }
}
