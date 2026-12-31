using P=EquinoxCompanion.SubmarineProgression;
using X=EquinoxCompanion.SubmarineExchange;
using L=EquinoxCompanion.SubmarineLevelKits;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record UpgradeNeed(ShiftSub Sub,ushort[] Target,VoyageFit[] Moves,bool Assigned,bool Leveling,string Settings)
    {
        public uint[] Items=>Moves.Select(m=>WeeklyItem(m.To)).ToArray();
    }

    private sealed class UpgradeVisit(UpgradeNeed[] needs)
    {
        public readonly UpgradeNeed[] Needs=needs;
        public readonly List<ChestStack> Stock=[];
        public int Read;
        public bool Scanning=true;
        public JobChest? Jobs;
        public string? SpareStamp;
    }

    private X.Target? WorkshopTarget(string fc,P.Boat boat)=>
        X.Decode(config.VoyageOrders.GetValueOrDefault(X.TargetKey(fc,boat)));

    private string AutoFitStatus(RosterSub sub)
    {
        if(sub.SavedTraining)return !config.AutoFitSubmarineUpgrades?"EXP refit off":
            "Auto · EXP/day after saved rewards and gil · "+(config.RestockSubmarinesFromChest?"bags + FC chest":"bags only");
        if(sub.Boat.Mode.StartsWith(CustomPlanPrefix,StringComparison.Ordinal) &&
            sub.Rotation?.Active!=true && WorkshopTarget(sub.Row.Fc,sub.Boat)==null)
            return !config.AutoFitSubmarineUpgrades?"Custom plan · Auto-fit off":
                "Auto-fit for loot on return · "+(config.RestockSubmarinesFromChest?"bags + saved FC parts":"bags only");
        if(L.Automatic(LevelPreference(sub.Row.Fc)) && sub.Rotation?.Settings is {Weekly:true,ShareParts:true} &&
            config.AutoFitSubmarineUpgrades && P.Enabled(sub.Boat) &&
            (WorkshopTarget(sub.Row.Fc,sub.Boat) is not {} target || target.Rank>sub.Boat.Rank)){
            var order=sub.Rotation.Order(sub.Boat);
            if(P.Leveling(order) && sub.Boat.Rank<CurrentSubCap())return "Auto · EXP/day on return";
            if(order is P.Best or P.OJ && sub.Boat.Rank>=P.Start)return "Auto · gil/day on return";
        }
        if(WorkshopTarget(sub.Row.Fc,sub.Boat) is not {Once:true} && LevelPreference(sub.Row.Fc) is {} pref && L.Training(sub.Rotation,sub.Boat,CurrentSubCap()))
            return LevelKitStatus(pref,sub.Parts);
        var rule=WorkshopTarget(sub.Row.Fc,sub.Boat);
        if(rule==null && !sub.NeedsUpgrade)return "";
        var parts=rule?.Parts??P.GilKit();
        if(parts.SequenceEqual(sub.Parts))return "";
        var build=P.Code(parts);
        if(!config.AutoFitSubmarineUpgrades || !P.Enabled(sub.Boat))return "Auto-fit off · "+build;
        if(rule!=null && rule.Rank>sub.Row.Rank)return $"Fit {build} at R{rule.Rank}";
        return $"Check {build} on return · "+(config.RestockSubmarinesFromChest?"bags + FC chest":"bags only");
    }

    private string FitSettings(string fc,P.Boat b)=>string.Join("|",LevelSetting(fc),
        config.VoyageOrders.GetValueOrDefault(P.Key(fc)),config.VoyageOrders.GetValueOrDefault(X.TargetKey(fc,b)),
        Handoff(fc)?.WeekIndex(DateTimeOffset.UtcNow.ToUnixTimeSeconds()));

    private UpgradeNeed? NeededUpgrade(string fc,ShiftSub sub)
    {
        var b=sub.Boat;
        var assigned=WorkshopTarget(fc,b);
        // R77 does not turn a saved leveling order in a mixed fleet into
        // an automatic gil-kit request. The independent EXP pass owns it.
        if(assigned==null && P.Leveling(b.Mode) && Handoff(fc)==null &&
            SavedLevelOrder(fc,sub,WorkshopShift(fc)))return null;
        bool leveling=false;
        if(assigned is not {Once:true} && LevelPreference(fc) is {} pref && Handoff(fc) is {} weekly){
            var crew=WorkshopShift(fc);
            var boats=crew.Select(c=>c.Boat).ToArray();
            long utc=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            int cap=CurrentSubCap();
            var settings=L.Anchor(weekly,boats,cap,pref,i=>crew[i].Parts,utc);
            var plan=P.PlanFleet(boats,settings,cap,utc);
            if(L.Automatic(pref)){
                // A one-boat fit may spend the only loose copy needed by the
                // other pair or by a verified handoff. Compare all four first.
                if(assigned==null && PrioritizeGil(fc) && fleetRun is {Only:null,FromOpenRoute:false} &&
                    P.StartingFarmers(boats,settings,utc)!=0)return null;
                if(assigned==null && PrioritizeGil(fc) && plan.Active && plan.Ready>=2 &&
                    P.JobShift(boats,settings,cap,utc)?.InPair(b.Slot)==true)return null;
                if(assigned==null && plan.Work?.InPair(b.Slot)==true && (plan.Ready>=2 || b.Fit))return null;
            }else{
                // Never dismantle the outgoing farmer's kit while its partner
                // needs it. Re-read both ships after the exchange and XP report.
                if(plan.Work is {} shift){
                    foreach(var (a,d) in shift.Pairs)
                        if((b.Slot==a || b.Slot==d) && WeeklyOptions(crew[a],crew[d],pref,true).Length>0)return null;
                }
                if(L.Training(plan,b,cap)){
                    if(pref.Length==0 || pref.SequenceEqual(sub.Parts))return null;
                    if(!LevelReach(b.Rank,pref))return null;
                    assigned=new(P.Start,pref);
                    leveling=true;
                }
            }
        }
        var build=X.Upgrade(b,sub.Parts,assigned,Handoff(fc)!=null,parts=>OjBuildStatus(b.Rank,parts));
        if(build==null)return null;
        var moves=X.RefitMoves(b.Slot,sub.Parts,build,parts=>CanFitWeekly(b.Rank,parts));
        if(moves.Length==0 || moves.Any(m=>WeeklyItem(m.From)==0 || WeeklyItem(m.To)==0))return null;
        return new(sub,build,moves,assigned!=null,leveling,FitSettings(fc,b));
    }

    // Check the most recent survey first, including older records that
    // predate binding observations. A first visit can establish missing data.
    private bool CheckBoundParts(FleetRun run,DateTimeOffset now,IEnumerable<uint> items)
    {
        if(!config.RestockSubmarinesFromChest)return false;
        SubmarinePartVisits.Survey? known=null;
        WeeklySparePlan.Pages? partialPages=null;
        bool Possible(uint item){
            if(!fleetPartItems.Value.TryGetValue(item,out var id))return false;
            if(run.Jobs.Available is {} live)
                return live.Any(s=>s.Item==item && !s.CanDeposit && SubmarinePartCopies.Single(s));
            known??=KnownUpgradeParts(run,now);
            if(known!=null)return known.MayHaveBound(id);
            if(CurrentSharedCharacter() is not {} actor || actor.FcId!=run.Fc)return false;
            partialPages??=RecordedSparePages();
            var access=DisplayFleetAccess(actor);
            var scope=partialPages.Scope(run.Fc,actor.World,access.ChestMask,now,config.FleetChestPages);
            int mask=scope.Mask??31;
            bool unknown=false;
            for(int tab=0;tab<5;tab++){
                if((mask&(1<<tab))==0)continue;
                string key=$"fc:{run.Fc}:{20000+tab}";
                var (at,stacks)=partialPages.Latest(key);
                var local=config.FleetChestPages.GetValueOrDefault(key);
                if(local?.PartsPending is {} pending && at<=pending){unknown=true;continue;}
                if(local?.Parts is {} parts && local.At>=at){
                    if(parts.Contains(item) && local.BoundParts?.Contains(item)!=false)return true;
                }else if(stacks==null)unknown=true;
                else if(stacks.Any(s=>s.ItemId==item && !s.Hq && s.Bound!=false))return true;
            }
            return unknown && !run.Jobs.Parts.JustChecked(now);
        }
        return SubmarinePartCopies.PreferVisit(items,FrameBags(),Possible);
    }

    private bool RecheckUpgrade(FleetRun run)
    {
        if(!config.AutoFitSubmarineUpgrades || run.UpgradeChecked.Contains(run.Vessel))return false;
        var crew=WorkshopShift(run.Fc);
        var sub=crew.FirstOrDefault(s=>s.Name==run.Vessel && s.Boat.Slot==run.VesselSlot);
        return sub!=null && (NeededUpgrade(run.Fc,sub)!=null ||
            OwnFleetWorkshop() && IsVoyagePanel(Targets.Target) && CurrentSharedCharacter()?.FcId==run.Fc &&
            (CustomOrder(run.Fc,sub) || run.Only==null && SavedLevelOrder(run.Fc,sub,crew)));
    }

    // Called only from the live submersible list, after interrupted operations
    // and before any new weekly borrowing. Collect XP before committing stock.
    private bool PrepareUpgrades(FleetRun run,DateTimeOffset now,IReadOnlyList<string> choices,
        Action<FleetStep,string> step)
    {
        if(!config.AutoFitSubmarineUpgrades || !OwnFleetWorkshop() || !IsVoyagePanel(Targets.Target) ||
            CurrentSharedCharacter()?.FcId!=run.Fc)return false;
        var utc=now.ToUnixTimeSeconds();
        var needs=new List<UpgradeNeed>();
        foreach(var sub in WorkshopShift(run.Fc)){
            if(sub.Return<0 || sub.Return>utc || run.Only!=null && run.Only!=sub.Name ||
                run.Attempted.Contains(sub.Name) || run.UpgradeChecked.Contains(sub.Name) ||
                !InFleetRound(run,sub.Name,sub.Return,now) ||
                !choices.Any(c=>SubmarineVoyagePolicy.IsVesselEntry(c,sub.Name)) ||
                NeededUpgrade(run.Fc,sub) is not {} need)continue;
            if(SubmarineVoyagePolicy.PendingReport(sub.Return,utc,run.Collected.Contains(sub.Name))){
                run.WeeklyReports.Add(sub.Name);
                continue;
            }
            needs.Add(need);
        }
        if(run.WeeklyReports.Count>0 || needs.Count==0)return false;
        if(!FleetBagsLoaded() || StorageOperationsPending())return true;
        // Prefer assigned builds, then the fewest changes. Re-read inventory
        // after each installation so one physical part can only be used once.
        int shift=Handoff(run.Fc)?.Target(utc)??0;
        var ordered=needs.OrderByDescending(n=>n.Assigned)
            .ThenByDescending(n=>(shift & (1<<n.Sub.Boat.Slot))!=0)
            .ThenBy(n=>n.Moves.Length).ThenBy(n=>n.Sub.Boat.Slot).ToArray();
        var scan=ordered.Where(n=>!run.UpgradeScanned.Contains(n.Sub.Name)).ToArray();
        bool checkCopies=scan.Length>0 && CheckBoundParts(run,now,scan.SelectMany(n=>n.Items));
        foreach(var need in ordered){
            if(checkCopies)break;
            var sub=need.Sub;
            var counts=need.Moves.SelectMany(m=>new[]{m.From,m.To}).Distinct().ToDictionary(id=>id,WeeklyHeld);
            if(need.Moves.Any(m=>counts[m.To]<1))continue;
            run.ProposedExchange=new(run.Owner,sub.Boat.Slot,-1,sub.Boat.Registration,0,sub.Name,"",
                sub.Parts,[],need.Moves,counts,Refit:true);
            string message=(need.Leveling?"2+2 leveling · ":"Auto-fit · ")+$"{P.Code(sub.Parts)} → {P.Code(need.Target)} · {need.Moves.Length} parts";
            LogVoyage(sub.Name,message);
            step(FleetStep.RotateParts,sub.Name+" · "+message);
            return true;
        }
        if(config.RestockSubmarinesFromChest){
            if(scan.Length>0){
                var saved=KnownUpgradeParts(run,now);
                if(saved==null ? run.Jobs.Parts.JustChecked(now) :
                   !saved.CanComplete(scan.Select(n=>n.Items),item=>RetrievalHeld(item),fleetPartItems.Value)){
                    LogVoyage("","Auto-fit · Skipped FC chest visit · no complete upgrade in bags and checked tabs");
                    scan=[];
                }
            }
            if(scan.Length>0){
                if(!EventExchangeHasSpace(scan.Sum(n=>n.Moves.Count(m=>WeeklyHeld(m.To)<1))) &&
                    RewardDepositPolicy(run).Always && PrepareRewardSpace(run,run.Incoming,now,sweep:true))return true;
                foreach(var need in scan)run.UpgradeScanned.Add(need.Sub.Name);
                run.Upgrades=new(scan);
                run.RestockGoals=[];
                run.Step=FleetStep.Restock;
                run.Deadline=now.AddMinutes(5);
                fleetMessage="Checking FC chest for complete submarine upgrades";
                LogVoyage("",fleetMessage+" · "+string.Join(", ",scan.Select(n=>n.Sub.Name)));
                return true;
            }
        }
        foreach(var n in ordered){
            run.UpgradeChecked.Add(n.Sub.Name);
            var missing=n.Moves.Where(m=>WeeklyHeld(m.To)<1).Select(m=>SearchItemName(WeeklyItem(m.To)));
            var reason=config.RestockSubmarinesFromChest?"":" · FC chest restocking off";
            LogVoyage(n.Sub.Name,$"Auto-fit deferred · {P.Code(n.Target)} needs {string.Join(", ",missing)}{reason}");
        }
        return false;
    }

    private bool UpgradeVisitCurrent(string fc,UpgradeVisit visit)
    {
        if(!config.RestockSubmarinesFromChest)return false;
        if(visit.SpareStamp is {} stamp)return SameSpareShift(fc,stamp);
        if(!config.AutoFitSubmarineUpgrades)return false;
        if(visit.Jobs is {} jobs)return SameJobs(fc,jobs.Stamp);
        foreach(var need in visit.Needs){
            if(Order(fc,need.Sub.Name)!=need.Sub.Boat.Mode || FitSettings(fc,need.Sub.Boat)!=need.Settings)return false;
            if(need.Leveling){
                if(LevelPreference(fc) is not {} set || !set.SequenceEqual(need.Target))return false;
                continue;
            }
            var target=WorkshopTarget(fc,need.Sub.Boat);
            if(need.Assigned!=(target!=null) ||
                target!=null && (target.Rank>need.Sub.Boat.Rank || !target.Parts.SequenceEqual(need.Target)))return false;
        }
        return true;
    }

    // The first pass is entirely read-only. Count settled, withdrawal-enabled
    // pages from this chest session only, including pages that became empty.
    private void StartUpgradeWithdrawal(FleetRun run,UpgradeVisit visit,DateTimeOffset now)
    {
        visit.Scanning=false;
        if(!FleetBagsLoaded() || StorageOperationsPending() || !UpgradeVisitCurrent(run.Fc,visit) ||
            CurrentSharedCharacter()?.FcId!=run.Fc || Player.ContentId!=run.Owner){
            StopChest("Upgrade check cancelled · inventory or FC changed.");return;
        }
        run.Jobs.Parts.Finish(now,visit.Read,visit.Stock.Select(s=>s.Item),WeeklyItem);
        if(visit.SpareStamp!=null)run.Jobs.Available=visit.Stock.ToArray();
        if(visit.SpareStamp!=null){StopChest("2+2 · Checked accessible FC chest tabs for spares.");return;}
        if(visit.Jobs is {} jobs){StartJobShopping(run,visit,jobs,now);return;}
        var bags=new uint[]{0,1,2,3}.SelectMany(ReadChestContainer).ToArray();
        var sets=visit.Needs.Select(n=>n.Items);
        chestGoals=X.RefitGoals(sets,bags,visit.Stock);
        run.RestockGoals=new(chestGoals);
        if(chestGoals.Count==0){
            StopChest("No complete upgrade available with current bag space and chest access.");return;
        }
        BeginPartWithdrawal(run,visit.Stock,bags,now);
    }

    private void BeginPartWithdrawal(FleetRun run,IEnumerable<ChestStack> stock,ChestStack[] bags,DateTimeOffset now)
    {
        var sources=SubmarinePartCopies.Sources(chestGoals,stock,bags);
        run.PartSources=sources;
        chestPages=sources.Select(s=>s.Container).Distinct().Order().ToArray();
        if(chestPages.Length==0){StopChest("No accessible parts needed.");return;}
        chestPageIndex=0;
        BeginChestPage(now);
        chestStatus="Withdrawing missing submarine parts";
    }

    private void FinishUpgradeVisit(FleetRun run,DateTimeOffset now,string reason)
    {
        ReleaseFleetChest(run);
        LogVoyage("","FC chest · Submarine upgrades · "+reason);
        run.Upgrades=null;
        run.RestockGoals=[];
        run.SupplyPlanned=run.RoutePrepared=false;
        run.Point=0;
        run.LastDistance="";
        run.Step=FleetStep.Panel;
        run.Deadline=now.AddSeconds(50);
        fleetNext=now.AddSeconds(1);
        fleetMessage="Rechecking fitted parts and bag inventory at the voyage panel";
    }
}
