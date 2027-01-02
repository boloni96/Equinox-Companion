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
    private sealed record SavedWait(long Return,long Until,string Partner,string Order,string Other,long Released=0,string Paths="");
    private string WaitPaths(string first,string second)=>
        string.Join(",",ResolveVoyagePlan(first))+"/"+string.Join(",",ResolveVoyagePlan(second));
    private readonly Dictionary<(string Fc,string Name),SavedWait> savedVoyageWaits=[];

    private bool CustomOrder(string fc,ShiftSub sub)=>sub.Boat.Mode.StartsWith(CustomPlanPrefix,StringComparison.Ordinal) &&
        sub.Boat.Registration!=0 && sub.Boat.Rank>0 && X.Valid(sub.Parts) &&
        WorkshopTarget(fc,sub.Boat)==null && LiveHandoff(fc,sub.Name,sub.Boat.Mode)==sub.Boat.Mode;

    private static bool SavedFarmer(P.Boat b)=>b.Mode.StartsWith(CustomPlanPrefix,StringComparison.Ordinal) ||
        b.Rank>=P.Start && b.Mode is P.Best or P.OJ;

    private bool SavedLevelOrder(string fc,ShiftSub sub,ShiftSub[] crew)=>
        P.Leveling(sub.Boat.Mode) && sub.Boat.Registration!=0 && sub.Boat.Rank>0 &&
        sub.Boat.Rank<CurrentSubCap() && X.Valid(sub.Parts) && WorkshopTarget(fc,sub.Boat)==null &&
        Handoff(fc)==null && crew.Any(s=>s.Boat.Mode.StartsWith(CustomPlanPrefix,StringComparison.Ordinal));

    private bool SavedFitCurrent(string fc,ShiftSub a,ShiftSub? b,ShiftSub[] crew)
    {
        if(P.Leveling(a.Boat.Mode))return b==null && SavedLevelOrder(fc,a,crew);
        bool Valid(ShiftSub boat)=>CustomOrder(fc,boat) &&
            AvailableRoute(ResolveVoyagePlan(boat.Boat.Mode),boat.Boat.Rank);
        return Valid(a) && (b==null || WorkshopTarget(fc,b.Boat)==null && (P.Leveling(b.Boat.Mode) || Valid(b)));
    }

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

    private A.Request[] CustomRequests(FleetRun run,ShiftSub[] crew,int home,int candidates,A.Stock stock,bool share)
    {
        var defs=JobDefinitions().Parts;
        var ranks=DataManager.GetExcelSheet<SubmarineRank>();
        var sectors=DataManager.GetExcelSheet<SubmarineExploration>();
        var requests=new List<A.Request>();
        var orders=new Dictionary<int,string>();
        bool training=share && crew.Any(s=>(home&(1<<s.Boat.Slot))!=0 && SavedLevelOrder(run.Fc,s,crew));
        // Include ships at sea and those already serviced as reservation
        // inputs only. Neither group becomes a new exchange candidate.
        foreach(var s in crew.Where(s=>(candidates&(1<<s.Boat.Slot))!=0 ||
            training && SavedFarmer(s.Boat)).OrderBy(s=>s.Return)){
            var b=s.Boat;
            if(s.Return<0 || b.Registration==0 || b.Rank<=0 || !X.Valid(s.Parts) || WorkshopTarget(run.Fc,b)!=null)continue;
            if(P.Leveling(b.Mode) || b.Mode is P.Best or P.OJ){orders[b.Slot]=b.Mode;continue;}
            var points=ResolveVoyagePlan(b.Mode);
            if(points.Length is <1 or >5 || !AvailableRoute(points,b.Rank))continue;
            if(RouteRewardGoals(points,CustomTargets(b.Mode)) is not {} goals ||
                !ranks.TryGetRow((uint)b.Rank,out var rank))continue;
            var level=new B.Level(b.Rank,rank.Capacity,rank.SpeedBonus,rank.RangeBonus,
                rank.SurveillanceBonus,rank.RetrievalBonus,rank.FavorBonus);
            var vessel=new A.Vessel(b.Slot,level,s.Parts.ToArray());
            var map=Sector(points[0]).Map.RowId;
            var port=sectors.First(p=>p.StartingPoint && p.Map.RowId==map);
            var sites=points.Select(Sector).Prepend(port).Select(p=>new A.Site(p.RowId,map,
                new(p.X,p.Y,p.Z),p.SurveyDistance,p.SurveyDurationmin,p.RankReq,p.StartingPoint?0:p.ExpReward)).ToArray();
            requests.Add(new(new(defs,sites,[]),vessel,vessel,stock,false,false){SoloOrder=b.Mode,Custom=goals});
        }
        if(orders.Count>0){
            var slots=orders.Keys.Select(slot=>(slot,slot)).ToArray();
            requests.AddRange(DispatchJobs(run,crew.Where(s=>orders.ContainsKey(s.Boat.Slot)).ToArray(),
                default,new P.Shift(0,slots){SoloOrders=orders},stock));
        }
        bool Rechecking(A.Request q)=>run.Jobs.Recheck.Contains(crew.First(s=>s.Boat.Slot==q.Level.Slot).Name);
        bool Candidate(A.Request q)=>(candidates&(1<<q.Level.Slot))!=0;
        var primary=requests.Where(q=>Candidate(q) && q.Custom!=null && (home&(1<<q.Level.Slot))!=0)
            .OrderByDescending(Rechecking)
            .Select(q=>q with{Partners=share?requests.Where(p=>p!=q && Candidate(p) && !p.SoloGil &&
                (!Rechecking(q) || (home&(1<<p.Level.Slot))!=0)).ToArray():[]}).ToList();
        if(!training)return primary.ToArray();
        var farms=requests.Where(r=>r.Custom!=null || r.SoloGil).ToArray();
        if(farms.Length!=crew.Count(s=>SavedFarmer(s.Boat)))return primary.ToArray();
        var vessels=requests.Select(r=>r.Level).ToArray();
        foreach(var q in requests.Where(q=>q.Custom==null && !q.SoloGil && Candidate(q) &&
            (home&(1<<q.Level.Slot))!=0 && q.Level.Rank.Rank<CurrentSubCap()))
            primary.Add(q with{Partners=farms,Fleet=vessels,ProtectStarterKits=false});
        return primary.ToArray();
    }

    private bool PrepareCustomParts(FleetRun run,DateTimeOffset now,IReadOnlyList<string> choices,Action<FleetStep,string> step)
    {
        if((!config.AutoFitSubmarineUpgrades && savedVoyageWaits.Count==0 && run.Jobs.SavedDeferred.Count==0) ||
            !OwnFleetWorkshop() || !IsVoyagePanel(Targets.Target) ||
            CurrentSharedCharacter()?.FcId!=run.Fc)return false;
        var crew=WorkshopShift(run.Fc);
        long utc=now.ToUnixTimeSeconds();
        int home=0;
        bool share=config.AutoFitSubmarineUpgrades && run.Only==null && !run.FromOpenRoute && Handoff(run.Fc)==null;
        foreach(var early in crew){
            if(run.Only!=null && run.Only!=early.Name)continue;
            var key=(run.Fc,early.Name);
            if(!savedVoyageWaits.TryGetValue(key,out var wait) && !run.Jobs.SavedDeferred.Contains(early.Name))continue;
            if(share && wait is {Released:0} && early.Return==wait.Return && early.Boat.Mode==wait.Order &&
                CustomOrder(run.Fc,early) && wait.Until>utc && wait.Paths==WaitPaths(wait.Order,wait.Other) &&
                ResolveVoyagePlan(early.Boat.Mode) is {Length:>=1 and <=5} route && AvailableRoute(route,early.Boat.Rank) &&
                crew.Any(s=>s.Name==wait.Partner && s.Return==wait.Until && s.Boat.Mode==wait.Other &&
                    WorkshopTarget(run.Fc,s.Boat)==null)){
                run.Jobs.SavedDeferred.Add(early.Name);
                run.Attempted.Add(early.Name);
                continue;
            }
            savedVoyageWaits.Remove(key);
            if(run.Jobs.SavedDeferred.Remove(early.Name))run.Attempted.Remove(early.Name);
            run.UpgradeChecked.Remove(early.Name);
            run.WeeklyNames.Add(early.Name);
            run.Jobs.Recheck.Add(early.Name);
            run.Jobs.Scanned=false;
            run.Jobs.Available=null;
        }
        if(!config.AutoFitSubmarineUpgrades)return false;
        foreach(var s in crew){
            if(run.Only!=null && run.Only!=s.Name || s.Return<0 || s.Return>utc ||
                run.Attempted.Contains(s.Name) || run.UpgradeChecked.Contains(s.Name) ||
                !InFleetRound(run,s.Name,s.Return,now) ||
                !(CustomOrder(run.Fc,s) || share && SavedLevelOrder(run.Fc,s,crew)) ||
                !choices.Any(c=>V.IsVesselEntry(c,s.Name)))continue;
            if(V.PendingReport(s.Return,utc,run.Collected.Contains(s.Name))){
                run.WeeklyReports.Add(s.Name);
                continue;
            }
            if(P.Leveling(s.Boat.Mode)){home|=1<<s.Boat.Slot;continue;}
            var stops=ResolveVoyagePlan(s.Boat.Mode);
            if(stops.Length is <1 or >5 || !AvailableRoute(stops,s.Boat.Rank)){
                run.UpgradeChecked.Add(s.Name);
                LogVoyage(s.Name,"Custom plan · Deferring the refit while checking rank and sector access for departure.");
                continue;
            }
            home|=1<<s.Boat.Slot;
        }
        if(home==0 || run.WeeklyReports.Count>0)return false;
        if(!FleetBagsLoaded() || StorageOperationsPending())return true;
        int candidates=home;
        if(share)foreach(var s in crew){
            if(s.Return<0 || run.Attempted.Contains(s.Name) || run.UpgradeChecked.Contains(s.Name) ||
                !P.Enabled(s.Boat) || s.Boat.Registration==0 || s.Boat.Rank<=0 || !X.Valid(s.Parts) ||
                WorkshopTarget(run.Fc,s.Boat)!=null || !P.Leveling(s.Boat.Mode) && !CustomOrder(run.Fc,s) ||
                savedVoyageWaits.Any(p=>p.Key.Fc==run.Fc && p.Value.Partner==s.Name && p.Value.Until>utc))continue;
            if(s.Return<=utc){
                if(!choices.Any(c=>V.IsVesselEntry(c,s.Name)) || !InFleetRound(run,s.Name,s.Return,now))continue;
                if(V.PendingReport(s.Return,utc,run.Collected.Contains(s.Name))){
                    run.WeeklyReports.Add(s.Name);continue;
                }
                home|=1<<s.Boat.Slot;
            }
            candidates|=1<<s.Boat.Slot;
        }
        if(run.WeeklyReports.Count>0)return false;
        return CompareJobParts(run,now,crew,home,CustomStamp(run.Fc,crew),step,
            stock=>CustomRequests(run,crew,home,candidates,stock,share),null);
    }
}
