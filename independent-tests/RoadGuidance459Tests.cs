using System.Numerics;
using System.Runtime.CompilerServices;
using EquinoxCompanion;
internal static class RoadGuidance459Tests
{
    [ModuleInitializer] internal static void Run()
    {
        // Observed game map colours: road vs parchment, water and plot fill.
        if(!NavigationRoadMap.RoadColour(214,200,154,255)||NavigationRoadMap.RoadColour(206,190,123,255)||NavigationRoadMap.RoadColour(100,150,180,255)||NavigationRoadMap.RoadColour(214,200,154,0))throw new Exception("Game road colour confidence failed.");
        const int size=256;var data=new byte[size*size*4];
        for(var y=0;y<size;y++)for(var x=0;x<size;x++){
            var i=(y*size+x)*4;var road=x>=120&&x<136;
            data[i]=road?(byte)214:(byte)100;data[i+1]=road?(byte)200:(byte)100;data[i+2]=road?(byte)154:(byte)100;data[i+3]=255;
        }
        var map=NavigationRoadMap.FromRgba(data,size,size,200,700,700)??throw new Exception("Expected recognized road mask.");
        using var atlas=new MemoryStream();
        using(var writer=new BinaryWriter(atlas,System.Text.Encoding.UTF8,true))map.Write(writer);
        atlas.Position=0;
        var restored=NavigationRoadMap.Read(new BinaryReader(atlas),200,700,700)??throw new Exception("Missing prepared road map");
        var origin=new Vector3(-700,0,-730);var destination=new Vector3(-700,0,-670);
        var route=restored.BuildRoute(origin,destination)??throw new Exception("Prepared road route missing");
        if(!route.Points.SequenceEqual(map.BuildRoute(origin,destination)!.Points))throw new Exception("Restored road alignment changed");
        var bridge=new CollisionRouteSearch(new OpenFloor(),origin,destination,1,roads:route,layeredCrossing:true);
        for(var tick=0;tick<500 && !bridge.Finished;tick++)bridge.Advance(50,512);
        var diagnostic=bridge.DiagnosticSnapshot();
        if(bridge.Path==null || !diagnostic.RoadGuided || diagnostic.RoadSeedPoints!=0)
            throw new Exception("A layered crossing needs road guidance while finding a physically connected path.");
        var resumedStart=new Vector3(-700,0,-716);
        var resumed=new CollisionRouteSearch(new OpenFloor(),resumedStart,destination,1,roads:route,
            layeredCrossing:true,geometryGuide:_=>null);
        var deadline=DateTime.UtcNow.AddSeconds(5);
        while(!resumed.Finished && DateTime.UtcNow<deadline){
            resumed.Advance(10,16);
            Thread.Sleep(1);
        }
        if(resumed.Path is not {} resumedPath || resumedPath[0]!=resumedStart ||
            resumedPath.Any(p=>p.Z<resumedStart.Z) || resumed.DiagnosticSnapshot().RoadSeedPoints<2)
            throw new Exception("Resume the road from the recorded walk endpoint when a floor guide is missing.");
        var missingDeck=new BlockedBridge();
        var broken=new CollisionRouteSearch(missingDeck,resumedStart,destination,1,roads:route,
            bidirectional:false,layeredCrossing:true,geometryGuide:_=>null);
        deadline=DateTime.UtcNow.AddSeconds(5);
        while(!broken.Finished && DateTime.UtcNow<deadline){
            broken.Advance(10,64);
            if(broken.TakeVerifiedPrefix()!=null)
                throw new Exception("Do not walk into an unconnected corner while checking a layered route.");
            Thread.Sleep(1);
        }
        if(!broken.Finished || broken.Path!=null)
            throw new Exception("A connected map line cannot authorize crossing a missing bridge deck.");
        using var unexpected=new ManualResetEventSlim();
        var walker=new CollisionRouteSearch(new OpenFloor(),origin,destination,1,roads:route,
            geometryGuide:_=>{unexpected.Set();return null;});
        for(var tick=0;tick<100 && !walker.Finished;tick++)walker.Advance(10,512);
        if(walker.Path==null || unexpected.Wait(50))throw new Exception("Ready road displaced by floor planner");
        if(map.Penalty(new(-700,0,-700))>=map.Penalty(new(-600,0,-700)))throw new Exception("Subdivision offset must align road guidance with game coordinates.");
        if(map.Penalty(new(99999,0,99999))!=0)throw new Exception("Map boundaries cannot wrap into another road.");
        if(NavigationRoadMap.FromRgba(new byte[4],256,256,200,0,0)!=null)throw new Exception("Invalid texture must fall back to geometry.");
        var path=new[]{Vector3.Zero,new Vector3(2,0,0),new Vector3(2,0,2)};
        if(WalkingSteering.PursuitTarget(Vector3.Zero,path,1,(_,_)=>false)!=Vector3.Zero)throw new Exception("Blocked corner cannot return an unchecked fallback movement.");
        if(WalkingClearance.PreservesRoom(Vector3.Zero,new(2,0,0),p=>p.X is >.4f and <1.6f?1:0))throw new Exception("Shortcut cannot discard open-road clearance.");
        if(!WalkingClearance.PreservesRoom(Vector3.Zero,new(2,0,0),_=>1))throw new Exception("Narrow gate must remain eligible when physically clear.");
        var blocked=new AvoidStalledTargets(new OpenFloor(),[new(3,0,0)]);
        if(blocked.WallPenalty(new(2,0,0))<=blocked.WallPenalty(new(-1,0,0)))throw new Exception("Recovery must prefer clearance around observed stalls.");
        Console.WriteLine("Map coordinate alignment, road preferences, invalid-map fallback and corner steering passed.");
    }
    private sealed class BlockedBridge:IWalkingCollision{
        public bool Ground(Vector3 p,out Vector3 floor){floor=p with{Y=0};return MathF.Abs(p.X+700)<=1 && p.Z>=-716 && p.Z<=-670 && (p.Z<-703 || p.Z>-698);}
        public bool Traverse(Vector3 a,Vector3 b)=>Ground(a,out _) && Ground(b,out _) && MathF.Abs(a.Z-b.Z)<3;
    }
    private sealed class OpenFloor:IWalkingCollision {public bool Ground(Vector3 p,out Vector3 floor){floor=p;return true;}public bool Traverse(Vector3 a,Vector3 b)=>true;}
}
