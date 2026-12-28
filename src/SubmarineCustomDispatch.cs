using Lumina.Excel.Sheets;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using B=EquinoxCompanion.SubmarineBuildSearch;
using P=EquinoxCompanion.SubmarineProgression;
using V=EquinoxCompanion.SubmarineVoyagePolicy;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private const string CustomStampPrefix="custom/";
    private const string CustomPlanPrefix="Plan · ";

    private bool CustomOrder(string fc,ShiftSub sub)=>sub.Boat.Mode.StartsWith(CustomPlanPrefix,StringComparison.Ordinal) &&
        sub.Boat.Registration!=0 && sub.Boat.Rank>0 && X.Valid(sub.Parts) &&
        WorkshopTarget(fc,sub.Boat)==null && LiveHandoff(fc,sub.Name,sub.Boat.Mode)==sub.Boat.Mode;

    private Dictionary<uint,uint> CustomTargets(string mode)=>
        config.VoyagePlanLootTargets.GetValueOrDefault(TargetKey(mode[CustomPlanPrefix.Length..]))??[];

    // A plan can be edited without changing its name. Invalidate both an
    // outstanding chest comparison and the first fit on any such edit.
    private string CustomStamp(string fc,ShiftSub[] crew)=>CustomStampPrefix+
        System.Text.Json.JsonSerializer.Serialize(new {
            fc,config.VoyageSyncScope,config.AutoFitSubmarineUpgrades,config.RestockSubmarinesFromChest,
            strategy=config.VoyageOrders.GetValueOrDefault(P.Key(fc)),
            vessels=crew.Select(s=>new {
                s.Name,s.Boat.Slot,s.Boat.Registration,s.Boat.Rank,s.Boat.Mode,s.Parts,
                target=config.VoyageOrders.GetValueOrDefault(X.TargetKey(fc,s.Boat)),
                points=ResolveVoyagePlan(s.Boat.Mode),
                goals=s.Boat.Mode.StartsWith(CustomPlanPrefix,StringComparison.Ordinal)?
                    CustomTargets(s.Boat.Mode).OrderBy(p=>p.Key).ToArray():null
            })
        });

    private A.Request[] CustomRequests(ShiftSub[] crew,int home,A.Stock stock)
    {
        var defs=JobDefinitions().Parts;
        var ranks=DataManager.GetExcelSheet<SubmarineRank>();
        var sectors=DataManager.GetExcelSheet<SubmarineExploration>();
        var requests=new List<A.Request>();
        foreach(var s in crew.Where(s=>(home&(1<<s.Boat.Slot))!=0)){
            var b=s.Boat;
            var points=ResolveVoyagePlan(b.Mode);
            var targets=CustomTargets(b.Mode);
            var stops=points.Select(id=>fleetLoot!.FirstOrDefault(row=>row.Sector==id)).ToArray();
            if(stops.Any(row=>row==null || row.Breakpoints.Length!=5) ||
                !ranks.TryGetRow((uint)b.Rank,out var rank))continue;
            var goals=stops.Select(row=>new A.LootStop(row!.Breakpoints.ToArray(),
                targets.Where(t=>t.Value==row.Sector).Select(t=>row.Tier(t.Key)).ToArray())).ToArray();
            var level=new B.Level(b.Rank,rank.Capacity,rank.SpeedBonus,rank.RangeBonus,
                rank.SurveillanceBonus,rank.RetrievalBonus,rank.FavorBonus);
            var vessel=new A.Vessel(b.Slot,level,s.Parts.ToArray());
            var map=Sector(points[0]).Map.RowId;
            var port=sectors.First(p=>p.StartingPoint && p.Map.RowId==map);
            var sites=points.Select(Sector).Prepend(port).Select(p=>new A.Site(p.RowId,map,
                new(p.X,p.Y,p.Z),p.SurveyDistance,p.SurveyDurationmin,p.RankReq,p.StartingPoint?0:p.ExpReward)).ToArray();
            requests.Add(new(new(defs,sites,[]),vessel,vessel,stock,false,false){SoloOrder=b.Mode,Custom=goals});
        }
        return requests.ToArray();
    }

    private bool PrepareCustomParts(FleetRun run,DateTimeOffset now,IReadOnlyList<string> choices,Action<FleetStep,string> step)
    {
        if(!config.AutoFitSubmarineUpgrades || !OwnFleetWorkshop() || !IsVoyagePanel(Targets.Target) ||
            CurrentSharedCharacter()?.FcId!=run.Fc)return false;
        var crew=WorkshopShift(run.Fc);
        long utc=now.ToUnixTimeSeconds();
        int home=0;
        foreach(var s in crew){
            if(run.Only!=null && run.Only!=s.Name || s.Return<0 || s.Return>utc ||
                run.Attempted.Contains(s.Name) || run.UpgradeChecked.Contains(s.Name) ||
                !InFleetRound(run,s.Name,s.Return,now) || !CustomOrder(run.Fc,s) ||
                !choices.Any(c=>V.IsVesselEntry(c,s.Name)))continue;
            if(V.PendingReport(s.Return,utc,run.Collected.Contains(s.Name))){
                run.WeeklyReports.Add(s.Name);
                continue;
            }
            var stops=ResolveVoyagePlan(s.Boat.Mode);
            if(stops.Length is <1 or >5 || !AvailableRoute(stops,s.Boat.Rank)){
                run.UpgradeChecked.Add(s.Name);
                LogVoyage(s.Name,"Custom plan · Check saved sectors, rank and FC unlocks before fitting.");
                continue;
            }
            home|=1<<s.Boat.Slot;
        }
        if(home==0 || run.WeeklyReports.Count>0)return false;
        if(!FleetBagsLoaded() || StorageOperationsPending())return true;
        return CompareJobParts(run,now,crew,home,CustomStamp(run.Fc,crew),step,
            stock=>CustomRequests(crew,home,stock),null);
    }
}
