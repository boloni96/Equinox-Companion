using System.Numerics;
using System.Runtime.CompilerServices;
using EquinoxCompanion;
internal static class MistCorridor474Tests
{
    [ModuleInitializer] internal static void Run(){
        var start=new Vector3(-689.0164f,18.000723f,-619.28986f);var goal=new Vector3(-662.0299f,24.998558f,-653.74646f);
        var guide=NavigationStreetCorridors.Guide(339,start,goal)??throw new Exception("Reported Mist approach must select the street corridor.");
        if(!guide.Any(p=>p.Y<17)||!guide.Any(p=>p.Z<-669))throw new Exception("The upper street requires the downhill and staircase detour.");
        if(NavigationStreetCorridors.Guide(341,start,goal)!=null||NavigationStreetCorridors.Guide(339,start+new Vector3(0,15,0),goal)!=null||NavigationStreetCorridors.Guide(339,start,goal+new Vector3(30,0,0))!=null)throw new Exception("Corridor must not apply to another district, floor or plot area.");
        var geometry=new CorridorFloor(guide);
        var search=new CollisionRouteSearch(geometry,guide[0],goal,.4f,streetGuide:guide);
        for(var i=0;i<2000&&!search.Finished;i++)search.Advance(100,2000);
        if(search.Path==null||search.DiagnosticSnapshot().RoadSeedPoints<140||search.Expanded>10)throw new Exception("The verified street should avoid broad grid expansion.");
        for(var i=1;i<search.Path.Length;i++)if(!geometry.Traverse(search.Path[i-1],search.Path[i]))throw new Exception("Street hint produced an unchecked edge.");
        var blocked=new CollisionRouteSearch(new Blocked(),guide[0],goal,.4f,streetGuide:guide);
        for(var i=0;i<1000&&!blocked.Finished;i++)blocked.Advance(100,2000);
        if(blocked.Path!=null)throw new Exception("A known corridor cannot bypass physical blockage.");
        Console.WriteLine($"474 Mist street corridor passed: {search.DiagnosticSnapshot().RoadSeedPoints} checked points, {search.Expanded} grid nodes (synthetic geometry).");
        DeliveryStreets();
    }
    private static void DeliveryStreets(){
        var terrace=new Vector3(-744.0712f,24,-557.3729f);
        var lower=new Vector3(-717.35f,6,-693.28f);
        var placard=new Vector3(-765.5294f,4.728532f,-628.9403f);
        var recipient=new Vector3(-757.2024f,5,-622.1677f);
        var wrongFloor=Vector3.UnitY*5;
        if(!NavigationStreetCorridors.LowerStreetShard(339,51,placard,1966092,lower) ||
            NavigationStreetCorridors.LowerStreetShard(339,51,placard,1966093,terrace) ||
            NavigationStreetCorridors.LowerStreetShard(339,51,placard,1966092,lower+wrongFloor) ||
            NavigationStreetCorridors.LowerStreetShard(339,51,placard+wrongFloor,1966092,lower) ||
            NavigationStreetCorridors.LowerStreetShard(339,21,placard,1966092,lower) ||
            NavigationStreetCorridors.LowerStreetShard(641,51,placard,1966092,lower))
            throw new Exception("The lower shard requires the matching Mist subdivision, plot and floor.");
        if(!NavigationStreetCorridors.OnUpperTerrace(339,terrace,recipient) ||
            NavigationStreetCorridors.OnUpperTerrace(339,lower,recipient) ||
            NavigationStreetCorridors.OnUpperTerrace(339,terrace,recipient+wrongFloor) ||
            NavigationStreetCorridors.OnUpperTerrace(641,terrace,recipient) ||
            NavigationStreetCorridors.Guide(339,terrace,recipient)!=null)
            throw new Exception("Only the reported terrace needs another shard hop to this meeting.");
        var bridge=new Vector3(64.37013f,10.02f,114.8109f);
        var stairs=new Vector3(96.69678f,16.07648f,93.2486f);
        if(!NavigationStreetCorridors.NeedsHousingDetour(641,bridge,stairs) ||
            !NavigationStreetCorridors.NeedsHousingDetour(339,lower,recipient) ||
            NavigationStreetCorridors.NeedsHousingDetour(339,placard,recipient) ||
            NavigationStreetCorridors.NeedsHousingDetour(641,lower,recipient))
            throw new Exception("Switch search strategies only on the longer housing approaches.");
        if(NavigationStreetCorridors.Guide(641,bridge,stairs+wrongFloor)!=null ||
            NavigationStreetCorridors.Guide(641,bridge+wrongFloor,stairs)!=null)
            throw new Exception("A matching map coordinate on a different level is not a street connection.");
        CheckStreet(339,lower,new(-766.42725f,4.11958f,-625.1451f),false);
        CheckStreet(339,lower,recipient,true);
        CheckStreet(641,bridge,new(101.09576f,16.072f,91.43427f),false);
        CheckStreet(641,bridge,stairs,true);
        Console.WriteLine("886 delivery streets passed for Mist 51 and Shirogane 9, including layered approaches and blocked paths.");
    }
    private static void CheckStreet(uint territory,Vector3 start,Vector3 goal,bool trade){
        var guide=NavigationStreetCorridors.Guide(territory,start,goal)??throw new Exception($"Missing housing street in {territory}.");
        if(territory==641 && (!guide.Any(p=>p.X>112.5f) || !guide.Any(p=>p.Z<88 && p.Y>=16)))
            throw new Exception("The Shirogane route must go around the wall and up the stairs.");
        var geometry=new CorridorFloor(guide,.15f);
        var reach=trade?1.75f:.4f;
        Func<Vector3,bool>? arrival=trade?p=>Vector3.Distance(p,goal)<=reach:null;
        CollisionRouteSearch Search(IWalkingCollision map)=>new(map,guide[0],goal,reach,streetGuide:guide,
            layeredCrossing:true,arrival:arrival);
        var search=Search(geometry);
        for(var i=0;i<2000&&!search.Finished;i++){
            search.Advance(50,1);
            if(!search.Finished && search.TakeVerifiedPrefix()!=null)throw new Exception("Incomplete layered street published.");
        }
        if(search.Path is not {Length:>1} path || search.Expanded!=0 || Vector3.Distance(path[^1],goal)>reach+.05f)
            throw new Exception($"Street failed to reach {territory} meeting on the checked floor.");
        for(var i=1;i<path.Length;i++)if(!geometry.Traverse(path[i-1],path[i]))throw new Exception("Unverified street segment.");
        var blocked=Search(new Blocked());
        for(var i=0;i<100&&!blocked.Finished;i++)blocked.Advance(50,100);
        if(blocked.Path!=null || blocked.TakeVerifiedPrefix()!=null)throw new Exception("Obstructed street produced movement.");
    }
    private sealed class CorridorFloor(Vector3[] guide,float width=.05f):IWalkingCollision {
        public bool Ground(Vector3 p,out Vector3 floor){
            floor=default;var best=float.MaxValue;
            for(var i=1;i<guide.Length;i++){
                var a=guide[i-1];var b=guide[i];var edge=new Vector2(b.X-a.X,b.Z-a.Z);var v=new Vector2(p.X-a.X,p.Z-a.Z);
                var t=edge.LengthSquared()<.00001f?0:Math.Clamp(Vector2.Dot(v,edge)/edge.LengthSquared(),0,1);
                var q=Vector3.Lerp(a,b,t);var distance=CollisionRouteSearch.Horizontal(p,q);
                if(distance>=best)continue;best=distance;floor=new(p.X,q.Y,p.Z);
            }
            return best<width&&MathF.Abs(floor.Y-p.Y)<.7f;
        }
        public bool Traverse(Vector3 a,Vector3 b)=>Vector3.Distance(a,b)<=.75f&&Ground(b,out var floor)&&MathF.Abs(floor.Y-b.Y)<.01f;
    }
    private sealed class Blocked:IWalkingCollision {
        public bool Ground(Vector3 p,out Vector3 floor){floor=p;return true;}
        public bool Traverse(Vector3 a,Vector3 b)=>false;
    }
}
