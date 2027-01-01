using System.Numerics;
using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class TrailRecovery1068Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int tests=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Trail recovery · "+reason);
            tests++;
        }

        var points=Enumerable.Range(0,26).Select(i=>new Vector3(i*.2f,0,0)).ToArray();
        var current=points[^1];
        WalkingTrail Recorded()
        {
            var trail=new WalkingTrail();
            foreach(var point in points)trail.Observe(point);
            return trail;
        }
        static bool Clear(Vector3 a,Vector3 b)=>true;
        var shortTrail=new WalkingTrail();
        Check(shortTrail.Retreat(current,Clear).Length==0,"no history");
        foreach(var p in points.Take(4))shortTrail.Observe(p);
        Check(shortTrail.Retreat(points[3],Clear).Length==0,"less than .8 yalms travelled");
        var reset=Recorded();
        reset.Reset();
        Check(reset.Retreat(current,Clear).Length==0,"reset drops the previous walk");
        var jumped=Recorded();
        var landing=current+3*Vector3.UnitZ;
        jumped.Observe(landing);
        Check(jumped.Retreat(landing,Clear).Length==0,"do not join a teleport to the old trail");
        int attempts=0;
        Check(Recorded().Retreat(current,(_,_)=>++attempts>1).Length==0,"never skip a blocked first connector");

        var checkedEdges=new HashSet<(Vector3,Vector3)>();
        var path=Recorded().Retreat(current,(a,b)=>{checkedEdges.Add((a,b));return true;});
        Check(path.Length>1 && path[0]==current,"begin at the actual position");
        var distance=current.X-path[^1].X;
        Check(distance is >=1.79f and <=3.4f,"retreat roughly two or three yalms");
        Check(Vector3.Distance(current,path[^1])>.75f,"end outside the exclusion");
        var edges=path.Zip(path.Skip(1)).ToArray();
        Check(edges.All(e=>points.Contains(e.Second) && e.Second.X<e.First.X),"reverse observed samples only");
        Check(edges.All(e=>Vector3.Distance(e.First,e.Second)<=1.3001f),"bounded reverse connectors");
        Check(edges.All(e=>checkedEdges.Contains(e)),"check each connector in the direction of travel");

        // Only the actor position and rejected normal came from the report.
        // Model the floor and the blocked cases independently of live geometry.
        var from=new Vector3(-115.81144f,3.8227055f,-105.7947f);
        var normal=new Vector3(-3.5554566f,4.0887527f,3.759147f);
        var uphill=-Vector3.Normalize(normal with{Y=0});
        var target=from+uphill*.6f+.1f*Vector3.UnitY;
        var floor=new Landing(from);
        static bool Open(Vector3 a,Vector3 b)=>false;
        Check(!floor.Ground(from,out _) && !floor.Ground(from+.1f*Vector3.UnitY,out _),
            "changing the query height does not make the rejected contact walkable");
        Check(WalkingExit.Check(floor,from,target,from,normal,Open),"checked uphill exit from the reported contact");

        // A rear footprint sample on an axis-aligned exit can revisit the
        // contact at the new tread height. It must not mask any other gap.
        var axisNormal=new Vector3(-.785f,.62f,0);
        var end=from+.6f*Vector3.UnitX+.1f*Vector3.UnitY;
        Check(WalkingExit.Check(floor,from,end,from,axisNormal,Open),"axis-aligned footprint revisits the contact");
        Check(!WalkingExit.Check(floor,from,end,from,Vector3.Zero,Open),"empty normal");
        Check(!WalkingExit.Check(floor,from,end,from,new(float.NaN,.62f,0),Open),"nonfinite normal");
        Check(!WalkingExit.Check(floor,from,end,from,-Vector3.UnitX,Open),"vertical wall");
        Check(!WalkingExit.Check(floor,from,end,from,axisNormal with{Y=-.62f},Open),"downward face");
        Check(!WalkingExit.Check(floor,from,end,from+.5f*Vector3.UnitZ,axisNormal,Open),"contact away from feet");
        Check(!WalkingExit.Check(floor,from,end,from-Vector3.UnitY,axisNormal,Open),"contact on a different floor");
        Check(!WalkingExit.Check(floor,from,end,from,axisNormal,(_,_)=>true),"obstruction");
        Check(!WalkingExit.Check(new Landing(from,p=>MathF.Abs(p.X-end.X)<.01f),from,end,from,axisNormal,Open),
            "unsupported endpoint");
        Check(!WalkingExit.Check(new Landing(from,p=>p.X-from.X is >.15f and <.45f),from,end,from,axisNormal,Open),
            "missing floor before a supported endpoint");
        Check(!WalkingExit.Check(new Landing(from,p=>p.Z>from.Z+.45f),from,end,from,axisNormal,Open),
            "missing lateral floor despite a clear center line");
        Check(!WalkingExit.Check(floor,from,end+Vector3.UnitX,from,axisNormal,Open),"overlong first step");
        var lease=new WalkingInputLease();
        lease.ArmRetreat(DateTimeOffset.UnixEpoch);
        Check(lease.Check(DateTimeOffset.UnixEpoch.AddMilliseconds(74))==WalkingInputDecision.Allowed &&
            lease.Check(DateTimeOffset.UnixEpoch.AddMilliseconds(75))==WalkingInputDecision.Expired,
            "a missed update cannot sustain a reverse input");
        Check(WalkingTrail.Reached(Vector3.Zero,Vector3.UnitX,new(1.13f,0,0)) &&
            !WalkingTrail.Reached(Vector3.Zero,Vector3.UnitX,new(.8f,0,0)) &&
            !WalkingTrail.Reached(Vector3.Zero,Vector3.UnitX,new(1,1,0)),"reverse point reach and passed test");
        Check(WalkingTrail.CanTry(current,[]) && !WalkingTrail.CanTry(current,[current]) &&
            !WalkingTrail.CanTry(current,[current-3*Vector3.UnitX]) &&
            WalkingTrail.CanTry(current,[current-7*Vector3.UnitX]),"no repeated retreat at one corner");
        Check(!WalkingTrail.CanTry(current,Enumerable.Repeat(current-8*Vector3.UnitX,8).ToArray()),"finite recovery budget");
        var tight=Recorded().Retreat(current,(_,b)=>b.X>=3.7f);
        Check(tight.Length>1 && tight[^1].X>=3.7f && tight[^1].X<4.2f,"use only the checked part of a blocked trail");
        Check(WalkingBacktrack.Build(current,[current,current-.55f*Vector3.UnitX,current],Clear).Length==0,
            "a hairpin does not count as an escape");
        // Exercise the real replacement planner with the same goal. The
        // original straight connection would immediately enter the exclusion.
        var flat=new Landing(new Vector3(100,-.1f,100));
        var goal=new Vector3(9,0,0);
        var guard=new AvoidStalledTargets(flat,[current]);
        Check(!guard.Traverse(path[^1],current),"the failed spot stays excluded");
        var search=new CollisionRouteSearch(guard,path[^1],goal,.55f,.5f);
        for(int i=0;i<1000 && !search.Finished;i++)search.Advance(30,256);
        var detour=search.Path??[];
        Check(detour.Length>=2 && CollisionRouteSearch.Horizontal(detour[^1],goal)<=.56f,
            "same destination reachable after reversal");
        Check(detour.Any(p=>MathF.Abs(p.Z)>=.65f) &&
            detour.Zip(detour.Skip(1)).All(e=>AvoidStalledTargets.ClearOfBlocked(e.First,e.Second,[current])),
            "replacement goes around the failed section");
        var recent=new RecentWalkingBlocks();
        recent.Add(130,410,current,DateTimeOffset.UnixEpoch);
        Check(recent.Get(130,410,DateTimeOffset.UnixEpoch.AddSeconds(1)).Length==1 &&
            recent.Get(132,410,DateTimeOffset.UnixEpoch).Length==0 &&
            recent.Get(130,410,DateTimeOffset.UnixEpoch.AddMinutes(6)).Length==0,"temporary obstacle expires");
        Console.WriteLine($"PASS Trail recovery 1068 · {tests} checks");
    }

    private sealed class Landing(Vector3 contact,Func<Vector3,bool>? missing=null):IWalkingCollision
    {
        public bool Ground(Vector3 near,out Vector3 ground)
        {
            ground=near with{Y=contact.Y+.1f};
            var offset=near-contact;
            return offset.X*offset.X+offset.Z*offset.Z>.000001f && missing?.Invoke(near)!=true;
        }
        public bool Traverse(Vector3 from,Vector3 to)=>
            WalkingGroundTraversal.Check(this,from,to,(_,_)=>false,out _);
    }
}
