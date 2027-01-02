using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private unsafe (int Fuel,int Kits,int Count,bool Collect) FleetRoundCost(FleetRun run,DateTimeOffset now)
    {
        var workshop=HousingManager.Instance()->WorkshopTerritory;
        var costs=new List<(int Fuel,int[] Parts)>();
        var definitions=DataManager.GetExcelSheet<SubmarinePart>();
        var sectors=DataManager.GetExcelSheet<SubmarineExploration>();
        bool collect=false;
        void Include(string name,long returns,uint rank,ushort[] parts,uint[] previous)
        {
            if(!InFleetRound(run,name,returns,now))return;
            if(returns<0 || returns>now.ToUnixTimeSeconds() || string.IsNullOrWhiteSpace(name) ||
               run.Only!=null && name!=run.Only || run.Attempted.Contains(name) && name!=run.Vessel)return;
            var savedOrder=Order(run.Fc,name);
            var mode=LiveHandoff(run.Fc,name,savedOrder);
            if(mode=="Off")return;
            collect |= SubmarineVoyagePolicy.PendingReport(returns,now.ToUnixTimeSeconds(),run.Collected.Contains(name));
            var kits=parts.Select(id=>id!=0 && definitions.TryGetRow(id,out var part)?(int)part.RepairMaterials:0).ToArray();
            var route=ResolveVoyagePlan(mode);
            if(mode=="Redeploy")
                route=previous;
            else if(mode.StartsWith(CustomPlanPrefix,StringComparison.Ordinal) && rank>0 &&
                parts.Length==4 && kits.Length==4 && kits.All(n=>n>0) && !AvailableRoute(route,(int)rank))
            {
                var stats=FleetStats(rank,parts);
                if(LiveDiscovery(route,(int)rank,stats.Speed,stats.Range) is {} step){
                    if(rank>=step.NeedRank)route=[step.Stop];
                    else route=SuggestFleetRoute(BuildFleetSuggestions(rank,"Level up",parts),stats.Speed,stats.Range,100000,false);
                }
            }
            else if(mode is ("Level up" or "Level up + unlock") && rank>0 && kits.All(n=>n>0))
            {
                var stats=FleetStats(rank,parts);
                var options=BuildFleetSuggestions(rank,mode,parts);
                route=SuggestFleetRoute(options,stats.Speed,stats.Range,100000,mode=="Level up + unlock");
            }
            int fuel=route.Sum(id=>sectors.TryGetRow(id,out var sector)?(int)sector.CeruleumTankReq:0);
            costs.Add((fuel,kits));
        }
        foreach(ref var vessel in workshop->Submersible.Data)
        {
            if(vessel.RegisterTime==0 || string.IsNullOrWhiteSpace(vessel.NameString))continue;
            Include(vessel.NameString,vessel.ReturnTime,vessel.RankId,
                [vessel.HullId,vessel.SternId,vessel.BowId,vessel.BridgeId],
                vessel.CurrentExplorationPoints.ToArray().Where(id=>id>0).Select(id=>(uint)id).ToArray());
        }
        var goals=SubmarineVoyagePolicy.RoundSupplyGoals(costs,config.SubmarineFuelReserve,config.SubmarineRepairReserve);
        return (goals.Fuel,goals.Kits,costs.Count,collect);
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
        run.RoundSize=run.Sent+round.Count;
        if(item==0 && round.Count==0)return false;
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
        // A stocked fleet can collect and deploy each boat immediately. Leave
        // its loot for Closing unless the next report needs bag space.
        var visit=SubmarineVoyagePolicy.SupplyVisit(run.RestockGoals.Count,item==0 && round.Collect);
        run.SupplyPlanned=visit!=SubmarineVoyagePolicy.ChestVisit.AfterReports;
        if(visit!=SubmarineVoyagePolicy.ChestVisit.Now)return false;

        LogVoyage(run.Vessel,$"Fleet supplies · {round.Count} ready · bag targets {round.Fuel} tanks, {round.Kits} kits for all parts");
        var supplies=run.RestockGoals;
        if(RewardDepositPolicy(run).Always && PrepareRewardSpace(run,run.Incoming,now,sweep:true))
        {
            run.PendingSupplies=supplies;
            return true;
        }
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
        if(run.PartSources?.Any(s=>s.Item!=SubmarineKits.Credit && !s.CanDeposit)==true){
            ReleaseFleetChest(run);
            EndFleet("Bound part pickup unconfirmed. Check the FC chest before fitting. "+reason);
            return;
        }
        run.PartSources=null;
        RefreshFleetBudget(now);
        if (workshopWalking) { StopIndependentWalk("FC chest restock ended"); workshopWalking = false; }
        if(run.RegistrationTrip is {} pickup){
            FinishRegistrationPickup(run,pickup,now,reason);return;
        }
        if(run.SpareTrip is {} trip){
            FinishSpareTrip(run,now,trip,reason);return;
        }
        if(run.Upgrades!=null){
            FinishUpgradeVisit(run,now,reason);
            return;
        }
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
                EndFleet($"Finished · {run.Sent} dispatched · FC chest · {reason}",completed:complete);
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
        if(run.RegistrationTrip!=null && !RegistrationPickupAllowed(run)){
            FinishFleetRestock(run,now,"Registration, operator or workshop changed");return;
        }
        if (run.Upgrades is {SpareStamp:null} && !config.AutoFitSubmarineUpgrades)
        { FinishFleetRestock(run, now, "Automatic upgrades disabled"); return; }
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
            // Returns keep the exact loan pages. Other fleet work only visits
            // unlocked tabs. The chest still checks each live permission.
            int tabs=FleetScanTabs(run,now);
            var pages=run.SpareTrip?.Remaining.Select(l=>l.Page).Distinct().ToArray()??
                Enumerable.Range(20000,tabs).Select(i=>(uint)i).ToArray();
            if(run.RegistrationTrip is {} pickup){
                int mask=0;
                for(int i=0;i<tabs;i++)if(ChestAccess(20000u+(uint)i)==3)mask|=1<<i;
                if(!pickup.Ready(mask,now)){fleetMessage="Checking FC chest withdrawal rights";return;}
                if(mask==0){FinishFleetRestock(run,now,"No FC tab with confirmed withdrawal access");return;}
            }
            if(run.SpareTrip!=null && pages.Any(page=>ChestAccess(page)!=3)){
                FinishFleetRestock(run,now,"Original FC tab requires full access.");return;
            }
            StartChest(run.Depositing || run.SpareTrip is {Returning:true}?4:0, explicitGoals:run.RestockGoals, explicitPages:pages, explicitQuality:run.Depositing?run.DepositQuality:run.RegistrationTrip!=null?RetrievalQuality.NqOnly:RetrievalQuality.Any);
            if (!chestRunning) { FinishFleetRestock(run, now, retrievalError); return; }
            if(run.RegistrationTrip is {} started)started.Expected=chestPages.Length;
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
