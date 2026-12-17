using System.Numerics;
using System.Text.Json;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private List<RememberedWalkingRoute>? independentSavedRoutes;
    private static readonly JsonSerializerOptions WalkingMemoryJson=new(){IncludeFields=true};
    private string WalkingMemoryPath=>Path.Combine(Pi.GetPluginConfigDirectory(),"walking-routes-v2.json");
    private void LoadIndependentRoutes(){
        if(independentSavedRoutes!=null)return;independentSavedRoutes=[];
        try{
            if(!File.Exists(WalkingMemoryPath)||new FileInfo(WalkingMemoryPath).Length>4000000)return;
            independentSavedRoutes=(JsonSerializer.Deserialize<List<RememberedWalkingRoute>>(File.ReadAllText(WalkingMemoryPath),WalkingMemoryJson)??[])
                .Where(r=>r.Points is {Length:>=2 and <=2048}&&r.Points.All(p=>float.IsFinite(p.X)&&float.IsFinite(p.Y)&&float.IsFinite(p.Z))).TakeLast(256).ToList();
        }catch(Exception e){Log.Debug(e,"Saved walking routes unavailable");}
    }
    private Vector3[]? RecallIndependentRoute(Vector3 position,Vector3 goal,float range){
        LoadIndependentRoutes();var route=WalkingRouteMemory.Join(independentSavedRoutes!,Client.TerritoryType,position,goal,range,independentCollision.Traverse)??WalkingRouteNetwork.Find(independentSavedRoutes!,Client.TerritoryType,position,goal,range,independentCollision.Traverse);
        if(route!=null)TraceKeyboundRun(independentNavigationRun,"route-reused",$"{route.Length} saved points · live checks remain enabled","companion-navigation",false);
        if(route==null)RecordTravelPrompt("Navigation cache miss",new{run=independentNavigationRun,territory=Client.TerritoryType,
            savedRoutes=independentSavedRoutes!.Count,territoryRoutes=independentSavedRoutes.Count(r=>r.Territory==Client.TerritoryType),
            start=FollowTravelPosition.From(position),goal=FollowTravelPosition.From(goal),reason="No complete route with matching destination and a valid start/end connector"});
        return route;
    }
    private Vector3[]? RecallWorkshopRoute(Vector3 start,Vector3 goal,float range){
        LoadIndependentRoutes();return WorkshopRouteReuse.Find(independentSavedRoutes!,Client.TerritoryType,start,goal,range,IndependentTraversableConnector);
    }
    private LatestSnapshotWriter<RememberedWalkingRoute[]>? routeWriter;
    private void SaveIndependentRoutes(bool flush=false){
        if(independentSavedRoutes==null)return;
        var path=WalkingMemoryPath;
        routeWriter??=new(snapshot=>{
            var temporary=path+".tmp";
            File.WriteAllText(temporary,JsonSerializer.Serialize(snapshot,WalkingMemoryJson));
            File.Move(temporary,path,true);
        });
        var routes=independentSavedRoutes.ToArray();
        if(flush){
            try{routeWriter.Flush(routes);}catch(Exception e){Log.Debug(e,"Could not save walking routes");}
        }else routeWriter.Enqueue(routes);
    }
    private void RememberIndependentRoute(Vector3[] points){
        StoreWalk(new(independentTerritory,independentGoal,independentRange,points));
    }
    private void FollowRecordedLeg(Vector3[] path,string label)
    {
        independentSearch=null;independentPendingPath=null;independentManualOpening=true;
        independentPath=recordedLeg=path;recordedLegLabel=label;
        independentWaypoint=1;independentCheckedWaypoint=-1;independentLastRoutePoints=path.Length;
        independentLastExpanded=0;independentPlanningSeconds=0;
        shortTargetCandidate=ShortTargetApproach.CandidateCount;
        independentPhaseTimer.SetPlanning(false,DateTimeOffset.UtcNow);
        independentWalkStatus="Following "+label;
        RecordTravelPrompt(independentWalkStatus,new{run=independentNavigationRun,territory=independentTerritory,
            points=path.Length,quest=independentQuestId,independentQuestTargetId,
            start=FollowTravelPosition.From(path[0]),end=FollowTravelPosition.From(path[^1]),
            goal=FollowTravelPosition.From(independentGoal),retry=ActiveVentureRecovery(independentGoal)?.Attempts??0});
    }
    private void ReportRecordedWalkMiss(Vector3 start,float range)
    {
        var walks=independentSavedRoutes!.Where(r=>r.Manual && !r.Airborne && r.Territory==independentTerritory).ToArray();
        var matches=walks.Where(r=>r.IntendedGoal is not {} g || Vector3.DistanceSquared(g,independentGoal)<=4).ToArray();
        float nearest=matches.SelectMany(r=>r.Points).Select(p=>Vector3.Distance(p,start)).DefaultIfEmpty(-1).Min();
        float end=matches.Select(r=>Vector3.Distance(r.Points[^1],independentGoal)).DefaultIfEmpty(-1).Min();
        RecordTravelPrompt("Saved walk lookup",new{run=independentNavigationRun,territory=independentTerritory,
            quest=independentQuestId,independentQuestTargetId,recordings=walks.Length,matching=matches.Length,
            nearest,end,range,blocked=independentBlockedTargets.Count,start=FollowTravelPosition.From(start),
            goal=FollowTravelPosition.From(independentGoal),
            reason=walks.Length==0?"No manual ground recordings here":matches.Length==0?"Different destination":
                nearest>10?"No recording within reach":"No safe forward connection to a recorded section"});
    }
    private void StoreWalk(RememberedWalkingRoute route){
        if(route.Points.Length is <2 or >2048)return;LoadIndependentRoutes();
        independentSavedRoutes!.RemoveAll(r=>r.Airborne==route.Airborne&&r.Manual==route.Manual&&r.Territory==route.Territory&&
            r.IntendedGoal==route.IntendedGoal && Vector3.Distance(r.Goal,route.Goal)<.1f&&Vector3.Distance(r.Points[0],route.Points[0])<2);
        independentSavedRoutes.Add(route);
        WalkingRouteMemory.Trim(independentSavedRoutes);
        if(route.Manual && route.IntendedGoal is {} intent)
            RecordTravelPrompt("Manual route recorded",new{route.Territory,points=route.Points.Length,route.Airborne,
                start=FollowTravelPosition.From(route.Points[0]),end=FollowTravelPosition.From(route.Points[^1]),
                goal=FollowTravelPosition.From(intent),retained=independentSavedRoutes.Contains(route)});
        SaveIndependentRoutes();
    }
    private Vector3[]? RecallIndependentPrefix(Vector3 position,Vector3 goal){
        LoadIndependentRoutes();
        var path=WalkingRouteMemory.Prefix(independentSavedRoutes!,independentTerritory,position,goal,IndependentTraversableConnector);
        if(path!=null)RecordTravelPrompt("Navigation cached section",new{run=independentNavigationRun,points=path.Length,end=FollowTravelPosition.From(path[^1]),remaining=Vector3.Distance(path[^1],goal)});
        return path;
    }
    private void ForgetIndependentRoute(Vector3 blocked){
        LoadIndependentRoutes();
        var retained=new List<RememberedWalkingRoute>();
        foreach(var route in independentSavedRoutes!){
            if(!route.Airborne&&route.Territory==independentTerritory&&route.Points.Any(p=>Vector3.Distance(p,blocked)<3))retained.AddRange(WalkingRouteMemory.Cut(route,blocked));
            else retained.Add(route);
        }
        // Preserve actual progress, ending before the failed approach. Never
        // persist a speculative planned path as a successfully travelled route.
        var travelled=independentWalkedPoints.Take(Math.Max(0,independentWalkedPoints.Count-2)).ToArray();
        if(travelled.Length>=2)retained.Add(new(independentTerritory,travelled[^1],.25f,travelled));
        WalkingRouteMemory.Trim(retained);
        independentSavedRoutes=retained;
        SaveIndependentRoutes();
        RecordTravelPrompt("Navigation cache section invalidated",new{run=independentNavigationRun,blocked=FollowTravelPosition.From(blocked),retainedRoutes=independentSavedRoutes.Count,observedPointsSaved=travelled.Length});
    }
}
