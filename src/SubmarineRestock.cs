using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private unsafe (int Fuel,int Kits,int Count) FleetRoundCost(FleetRun run,DateTimeOffset now)
    {
        var workshop=HousingManager.Instance()->WorkshopTerritory;
        var costs=new List<(int Fuel,int[] Parts)>();
        var definitions=DataManager.GetExcelSheet<SubmarinePart>();
        var sectors=DataManager.GetExcelSheet<SubmarineExploration>();
        for(int slot=0;slot<workshop->Submersible.Data.Length;slot++)
        {
            ref var vessel=ref workshop->Submersible.Data[slot];
            if(!SubmarineVoyagePolicy.Ready(vessel.RegisterTime,vessel.ReturnTime,now.ToUnixTimeSeconds()))continue;
            var name=vessel.NameString;
            if(string.IsNullOrWhiteSpace(name) || run.Only!=null && name!=run.Only ||
               run.Attempted.Contains(name) && name!=run.Vessel)continue;
            var mode=Order(run.Fc,name);
            if(mode=="Off")continue;
            ushort[] parts=[vessel.HullId,vessel.SternId,vessel.BowId,vessel.BridgeId];
            var kits=parts.Select(id=>id!=0 && definitions.TryGetRow(id,out var part)?(int)part.RepairMaterials:0).ToArray();
            var route=ResolveVoyagePlan(mode);
            if(mode=="Redeploy")
                route=vessel.CurrentExplorationPoints.ToArray().Where(id=>id>0).Select(id=>(uint)id).ToArray();
            else if(mode is ("Level up" or "Level up + unlock") && vessel.RankId>0 && kits.All(n=>n>0))
            {
                var stats=FleetStats(vessel.RankId,parts);
                var options=BuildFleetSuggestions(vessel.RankId,mode,parts);
                route=SuggestFleetRoute(options,stats.Speed,stats.Range,100000,mode=="Level up + unlock");
            }
            int fuel=route.Sum(id=>sectors.TryGetRow(id,out var sector)?(int)sector.CeruleumTankReq:0);
            costs.Add((fuel,kits));
        }
        var goals=SubmarineVoyagePolicy.RoundSupplyGoals(costs,config.SubmarineFuelReserve,config.SubmarineRepairReserve);
        return (goals.Fuel,goals.Kits,costs.Count);
    }

    private string FleetRestockNote(FleetRun run,uint item)
    {
        if(run.RestockUnavailable.Contains(item))return "FC chest restock fell short · see earlier restock log";
        return config.RestockSubmarinesFromChest ? "FC chest withdrawal unconfirmed" : "FC chest not checked · restocking disabled";
    }

    private bool BeginFleetRestock(FleetRun run, DateTimeOffset now, uint item = 0, int needed = 0)
    {
        if(item!=0 && (!config.RestockSubmarinesFromChest || run.RestockUnavailable.Contains(item) || RetrievalHeld(item)>=needed))return false;
        var round=FleetRoundCost(run,now);
        if(item==0 && round.Count==0)return false;
        run.SupplyPlanned=true;
        run.RestockGoals.Clear();
        void Add(uint id, int reserve)
        {
            int goal = Math.Max(Math.Clamp(reserve, 1, 100000), id == item ? needed : 0);
            if (!run.RestockUnavailable.Contains(id) && RetrievalHeld(id) < goal) run.RestockGoals[id] = goal;
        }
        if(config.RestockSubmarinesFromChest)
        {
            Add(10155,round.Fuel);
            Add(10373,round.Kits);
        }
        if(run.RestockGoals.Count>0)
            LogVoyage(run.Vessel,$"Fleet supplies · {round.Count} ready · bag targets {round.Fuel} tanks, {round.Kits} kits for all parts");
        var supplies=run.RestockGoals;
        if(RewardDepositPolicy(run).Always && PrepareRewardSpace(run,run.Incoming,now,sweep:true))
        {
            run.PendingSupplies=supplies.Count>0 ? supplies : null;
            return true;
        }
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
        if (workshopWalking) { StopIndependentWalk("FC chest restock ended"); workshopWalking = false; }
        if(run.Depositing)
        {
            bool complete=run.ChestPhaseComplete && run.RestockStarted && !chestRunning;
            run.Depositing=false;
            LogVoyage(run.Vessel,"FC chest loot · "+reason);
            if(complete && FleetBagsLoaded())
            {
                // Leave the chest open between quality passes and supply withdrawal.
                run.RestockStarted=false;
                if(PrepareRewardSpace(run,run.Incoming,now,sweep:true))return;
                if(run.PendingSupplies is {Count:>0} pending && config.RestockSubmarinesFromChest)
                {
                    run.RestockGoals=pending;
                    run.PendingSupplies=null;
                    run.Deadline=now.AddMinutes(5);
                    fleetMessage="Withdrawing supplies for the fleet";
                    return;
                }
            }
            run.PendingSupplies=null;
            ReleaseFleetChest(run);
            if(run.FinalDeposit)
            {
                EndFleet($"Finished · {run.Sent} dispatched · FC chest · {reason}");
                return;
            }
            run.Step=FleetStep.Panel;
            run.Deadline=now.AddSeconds(50);
            fleetNext=now.AddSeconds(1);
            fleetMessage="Returning to the voyage control panel";
            return;
        }
        ReleaseFleetChest(run);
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
