using System.Numerics;
using EquinoxCompanion;

internal static class TerritoryGeometryTests
{
    public static void Run()
    {
        var map=new TerritorySurfaceMap();
        void Strip(int x,int z,int width,int length,int y,int rise=0)
        {
            Vector3 a=new(x,y,z), b=new(x+width,y,z), c=new(x+width,y+rise,z+length), d=new(x,y+rise,z+length);
            map.AddTriangle(a,b,c); map.AddTriangle(c,d,a);
        }
        Strip(40,40,12,12,6);
        var diagonal=map.FloorGuide(new(40,6,40),new(52,6,52));
        if(diagonal==null || diagonal.Any(p=>p.X!=p.Z || p.Y!=6))
            throw new Exception("Open diagonal bridge should follow its heading.");
        var obstacle=new Vector3(46,6,46);
        var alternate=map.FloorGuide(new(40,6,40),new(52,6,52),blocked:[obstacle]);
        if(alternate==null || alternate.Any(p=>Vector3.Distance(p,obstacle)<2.25f))
            throw new Exception("A rejected corner must produce a different floor guide.");
        var below=map.FloorGuide(new(40,6,40),new(52,6,52),blocked:[obstacle-6*Vector3.UnitY]);
        if(below==null || !below.SequenceEqual(diagonal))
            throw new Exception("A lower-floor obstruction changed the bridge route.");
        Vector3 start=Vector3.Zero, end=new(7,0,0);
        bool CanCoast(Vector3 position,int ms)=>FlightNavigationPolicy.CanContinueChecked(position,start,end,TimeSpan.FromMilliseconds(ms));
        if(!CanCoast(new(3,0,0),120) || CanCoast(new(6.5f,0,0),120) ||
            CanCoast(new(3,0,1),120) || CanCoast(new(3,0,0),500))
            throw new Exception("Terrain streaming must respect the last live flight sweep.");
        var atLimit=new Vector3(213,49.49f,144);
        if(FlightNavigationPolicy.WithinCeiling(atLimit,atLimit+Vector3.UnitY,atLimit.Y) ||
            !FlightNavigationPolicy.WithinCeiling(atLimit,atLimit+Vector3.UnitX*6,atLimit.Y) ||
            !FlightNavigationPolicy.WithinCeiling(atLimit,atLimit-Vector3.UnitY*2,atLimit.Y) ||
            FlightNavigationPolicy.LandingApproach(atLimit-Vector3.UnitY,atLimit.Y).Y!=atLimit.Y)
            throw new Exception("A reported ceiling permits level flight and descent and caps the landing approach.");
        var climb=FlightNavigationPolicy.InputAxes(0,new(0,5,0),true);
        var descent=FlightNavigationPolicy.InputAxes(0,new(0,-1.5f,0),false);
        if(climb.Z!=1 || MathF.Abs(climb.Y-MathF.PI/2)>.001f || descent.Z!=.5f || descent.Y>=0)
            throw new Exception("Pitch controls climb and descent while drive controls speed.");
        if(!FlightNavigationPolicy.StalledClimb(new(213.25f,49.49f,143.97f),new(213.25f,54.71f,143.97f)) ||
            FlightNavigationPolicy.StalledClimb(start,end) || FlightNavigationPolicy.StalledClimb(end,end-Vector3.UnitY*4))
            throw new Exception("Only stalled vertical climbs should favor level cruise.");
        var flightProgress=new FlightWaypointProgress();
        if(!flightProgress.Advanced(new(4,0,0),start) || flightProgress.Advanced(new(0,0,4),start) ||
            flightProgress.Advanced(new(-4,0,0),start) || !flightProgress.Advanced(new(-3,0,0),start) ||
            !flightProgress.Advanced(new(-3,0,0),end))
            throw new Exception("Circling at constant range must not count as waypoint progress.");
        Strip(60,60,2,2,6); Strip(62,62,2,2,6); Strip(60,60,4,4,0);
        var bend=map.FloorGuide(new(62,6,60),new(64,6,62));
        if(bend==null || !bend.Contains(new Vector3(62,6,62)))
            throw new Exception("Do not clip a deck corner over a lower floor.");
        Strip(20,0,4,24,6); // Upper bridge with a perpendicular street beneath its middle.
        Strip(12,10,20,4,0);
        var north=new Vector3(22,6,0);var south=new Vector3(22,6,24);
        var west=new Vector3(12,0,12);var east=new Vector3(32,0,12);
        foreach(var (a,b) in new[]{(north,south),(south,north),(west,east),(east,west)}){
            if(!map.CrossesStackedSurfaces(a,b,null))throw new Exception("Missed mid-route bridge");
            var crossing=map.FloorGuide(a,b);
            if(crossing==null || crossing.Any(p=>p.Y!=a.Y))throw new Exception("Bridge route changed levels");
        }
        if(map.CrossesStackedSurfaces(north,new(22,6,6),null))throw new Exception("Plain road tagged as overlapping");
        if(!map.CrossesStackedSurfaces(north,new(22,6,6),new[]{south}))throw new Exception("Missed bridge on a turning road");
        Strip(0,0,4,8,0); Strip(0,0,4,4,6);
        Vector3 ground=new(2,0,2), upper=new(2,6,2);
        if(map.Top(ground)!=6 || map.FloorGuide(ground,upper)!=null) throw new Exception("Stacked decks require a connection");
        Strip(4,6,4,2,0); Strip(6,-2,2,8,6,-6); Strip(0,-2,8,2,6);
        var guide=map.FloorGuide(ground,upper);
        if(guide==null || !guide.Any(p=>p.X>=6 && p.Y is >0 and <6)) throw new Exception("Missing ramp detour");
        map.AddTriangle(new(3,0,0),new(3,3,0),new(3,0,4));
        if(!map.CrossesWall(new(2,1,1),new(4,1,1)) || map.CrossesWall(new(2,7,1),new(4,7,1)))
            throw new Exception("Wall separation by height");
        using var bytes=new MemoryStream();
        using(var writer=new BinaryWriter(bytes,System.Text.Encoding.UTF8,true)) map.Write(writer);
        bytes.Position=0;
        if(TerritorySurfaceMap.Read(new BinaryReader(bytes)).FloorGuide(ground,upper)==null) throw new Exception("Lost floor connection on reload");
        using var pcb=new MemoryStream();
        using(var w=new BinaryWriter(pcb,System.Text.Encoding.UTF8,true))
        {
            w.Write(new byte[4]);w.Write(4);w.Write(new byte[48]);
            w.Write((ushort)0);w.Write((ushort)1);w.Write((ushort)3);w.Write((ushort)0);
            foreach(var point in new[]{Vector3.Zero,new Vector3(8,0,0),new Vector3(0,0,8)})
            { w.Write(point.X);w.Write(point.Y);w.Write(point.Z); }
            w.Write(new byte[]{0,1,2});w.Write(new byte[9]);
        }
        var placed=new TerritorySurfaceMap();
        TerritoryCollisionFiles.AddMesh(placed,pcb.ToArray(),[Matrix4x4.CreateTranslation(0,12,0)]);
        if(placed.Top(new(2,0,2))!=12 || placed.Clear(new(2,10,2),new(2,14,2)))
            throw new Exception("Placed object collision file must preserve world-space height");
        var blockedTarget=new AirObstacle();
        var search=new FlightRouteSearch(blockedTarget,new(-32,4,0),new(8,4,0),cruise:true);
        for(int i=0;i<100 && search.Path==null && search.Error.Length==0;i++) search.Advance(10,512);
        if(search.Path is not {Length:>1} path || search.Expanded>=100 ||
            path.Zip(path.Skip(1)).Any(e=>!blockedTarget.Clear(e.First,e.Second))) throw new Exception("Blocked intermediate flight goal");
        Console.WriteLine("Cached floors, connected ramp and obstructed cruise waypoint passed.");
    }
}
