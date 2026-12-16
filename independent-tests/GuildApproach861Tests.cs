using System.Numerics;
using EquinoxCompanion;

internal static class GuildApproach861Tests
{
    // Run from Program after module initialization so worker tasks can enter
    // the assembly to supply the same background floor guide as the client.
    internal static void Run()
    {
        // Heights and rejected face directions at the upper street in Ul'dah.
        Vector3 start=new(31.050781f,12.056557f,112.2346f),goal=new(3.555298f,7.59996f,153.2157f);
        Vector3 edge=new(28.05f,10,146.23f),face=new(.29297647f,.31708717f,-.2997004f);
        Vector3 Flat(Vector3 p)=>p with {Y=10};
        foreach(var normal in new[]{face,new Vector3(-face.X,face.Y,-face.Z)})
        {
            if(WalkingSupportNormal.Walkable(normal) ||
                !WalkingSupportSeam.SmallBevel(edge,edge with {Y=10.056277f},normal,p=>Flat(p)) ||
                WalkingSupportSeam.SmallBevel(edge,edge,normal,p=>p.X<edge.X?null:Flat(p)) ||
                WalkingSupportSeam.SmallBevel(edge,edge,normal,p=>p with{Y=p.X<edge.X?10:9.5f}) ||
                WalkingSupportSeam.SmallBevel(edge,edge with {Y=10.14f},normal,p=>Flat(p)) ||
                WalkingSupportSeam.SmallBevel(edge,edge,-normal,p=>Flat(p)) ||
                WalkingSupportSeam.SmallBevel(edge,edge,Vector3.UnitX,p=>Flat(p)))
                throw new Exception("A short bevel requires two nearby, level, walkable supports.");
        }

        // Sample the reported map bends on a synthetic descent. A solid corner
        // intersects the centerline near the lower entrance. Only the outside
        // of the bend is open. No partial path may escape a layered search.
        var street=new Street();
        Vector3[] route=[start,new(31,0,119),new(35,0,123),new(37,0,127),new(35,0,133),new(35,0,139),
            new(29,0,145),new(23,0,151),new(17,0,157),new(11,0,163),new(9,0,163),new(7,0,163),
            new(5,0,163),new(3,0,163),new(1,0,161),new(1,0,157),new(1,0,153),goal];
        var guide=route.Select(Street.Floor).ToArray();
        var original=new WalkingRoadSeed(street,start,guide,true,true);
        for(int i=0;i<1000&&!original.Finished;i++)original.Step();
        if(original.BlockedPoint==null)throw new Exception("Test street must reproduce the blocked corner.");
        var repaired=new WalkingRoadSeed(street,start,guide,true,true,repairCorners:true);
        for(int i=0;i<1000&&!repaired.Finished;i++)repaired.Step();
        if(!repaired.Finished || repaired.BlockedPoint!=null || Vector3.Distance(repaired.End,goal)>1)
            throw new Exception($"Checked corner did not rejoin the descending street at {repaired.End}: {repaired.StopReason}");
        bool Arrived(Vector3 p)=>Vector3.Distance(p,goal)<3;
        var search=new CollisionRouteSearch(street,start,goal,3,arrival:Arrived,layeredCrossing:true,
            geometryGuide:_=>guide);
        var deadline=DateTime.UtcNow.AddSeconds(5);
        while(!search.Finished && DateTime.UtcNow<deadline)
        {
            search.Advance(10,1);
            if(search.TakeVerifiedPrefix()!=null)throw new Exception("Released an unfinished layered detour.");
            if(search.Expanded>10)throw new Exception($"The short bend should be resolved before a grid search. {search.DiagnosticSnapshot().RoadSeedStop}");
            if(search.DiagnosticSnapshot().RoadSeedPoints==0)Thread.Sleep(1);
        }
        if(search.Path is not {Length:>1} path || !Arrived(path[^1]) || !path.Any(p=>p.Z>164.4f) ||
            path.Zip(path.Skip(1)).Any(pair=>!street.Traverse(pair.First,pair.Second)))
            throw new Exception("Guild approach must rejoin beyond the obstruction on verified ground.");
        var sealedStreet=new WalkingRoadSeed(new Street(true),start,guide,true,true,repairCorners:true);
        for(int i=0;i<2000&&!sealedStreet.Finished;i++)sealedStreet.Step();
        if(sealedStreet.BlockedPoint==null || sealedStreet.End.X<6.7f)
            throw new Exception("A sealed crossing must fail without publishing a speculative bypass.");
        Console.WriteLine("PASS guild approach · bracketed paving, layered detour, blocked crossing");
        BotanicalEntrance();
    }

    private static void BotanicalEntrance()
    {
        // Reproduce the second report's late clearance rejection. The next
        // guide cells also have no headroom, so a fixed bend cannot rejoin.
        Vector3 start=new(-307.644f,7.06f,-174.6244f), goal=new(-238.056f,8,-142.931f);
        Vector3[] guide=[start,new(-281,7,-183),new(-259,7,-177),new(-246.23f,7,-154.23f),
            new(-246,7,-154),new(-246,7,-149),new(-246,8,-146),goal];
        var floor=new Entrance();
        bool Reached(Vector3 p)=>Vector3.Distance(p,goal)<2.7f;
        var search=new CollisionRouteSearch(floor,start,goal,2.7f,bidirectional:false,arrival:Reached,
            layeredCrossing:true,geometryGuide:blocked=>blocked.Length==0?guide:null);
        var deadline=DateTime.UtcNow.AddSeconds(5);
        while(!search.Finished && DateTime.UtcNow<deadline)
        {
            search.Advance(10,12);
            if(search.TakeVerifiedPrefix()!=null)throw new Exception("Leaked a blocked guild approach.");
            System.Threading.Thread.Yield();
        }
        if(search.Path is not {Length:>100} path || !Reached(path[^1]) || search.Expanded>22 ||
            path.Zip(path.Skip(1)).Any(pair=>!floor.Traverse(pair.First,pair.Second)))
            throw new Exception("Find a side passage from the checked approach without retracing the whole city.");
        Console.WriteLine("PASS guild approach · reuse a checked street after a late headroom rejection");
    }

    private sealed class Entrance:IWalkingCollision
    {
        public bool Ground(Vector3 p,out Vector3 ground)
        {
            ground=p with {Y=7.06f+Math.Clamp((p.Z+154)*.08f,0,.94f)};
            return MathF.Abs(ground.Y-p.Y)<.7f;
        }
        public bool Traverse(Vector3 from,Vector3 to)
        {
            if(Vector3.Distance(from,to)>2.92f)return false;
            for(int i=0;i<=12;i++){
                var p=Vector3.Lerp(from,to,i/12f);
                if(p.Z>=-154.1f && p.X<=-244.9f)return false;
            }
            return true;
        }
    }

    private sealed class Street(bool closed=false):IWalkingCollision
    {
        internal static Vector3 Floor(Vector3 p)=>p with
        {
            Y=12-Math.Clamp((p.Z-118)*.25f,0,2)-Math.Clamp((29-p.X)*.1f,0,2.5f)
        };
        public bool Ground(Vector3 near,out Vector3 ground)
        {
            ground=Floor(near);
            return MathF.Abs(near.Y-ground.Y)<=.7f;
        }
        public bool Traverse(Vector3 from,Vector3 to)
        {
            if(Vector3.Distance(from,to)>2.9f || MathF.Abs(from.Y-to.Y)>.45f)return false;
            for(int i=0;i<=12;i++)
            {
                var p=Vector3.Lerp(from,to,i/12f);
                if(p.X is >=4.4f and <=6.7f && (closed || p.Z<=164.4f))return false;
            }
            return true;
        }
    }
}
