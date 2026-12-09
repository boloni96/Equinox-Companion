using EquinoxCompanion;
using System.Runtime.CompilerServices;
internal static class HouseRouteTests
{
    [ModuleInitializer]
    internal static void Run()
    {
        foreach(var (command,yard,indoor) in new[]{
            ("fc",false,false),("priv",false,false),("shared",false,false),
            ("efc",true,false),("epriv",true,false),("eshared",true,false),("ws",true,true)})
        {
            var mode=EstateTravelCommand.Parse(command)!.Value.Mode;
            if(HouseRouteBook.UsesLeg(mode,false)!=yard || HouseRouteBook.UsesLeg(mode,true)!=indoor)
                throw new Exception("Wrong recorded legs for /et "+command);
        }
        foreach(var stem in new[]{"sha","shared"})
        foreach(var suffix in new[]{"","1","2","3"})
        {
            var outside=EstateTravelCommand.Parse(stem+suffix)!.Value;
            var inside=EstateTravelCommand.Parse("e"+stem+suffix)!.Value;
            if(outside.Property!=inside.Property || HouseRouteBook.UsesLeg(outside.Mode,false) ||
               HouseRouteBook.UsesLeg(outside.Mode,true) || !HouseRouteBook.UsesLeg(inside.Mode,false) ||
               HouseRouteBook.UsesLeg(inside.Mode,true))
                throw new Exception("Shared estate leg mismatch for "+stem+suffix);
        }
        var plot=new Address("plot",408,979,17,42,0,false,false);
        if(!HouseRouteBook.Reached(plot,plot,false) || HouseRouteBook.Reached(plot,plot,true) ||
            !HouseRouteBook.Reached(plot,plot with {Workshop=true},true) ||
            HouseRouteBook.Reached(plot,plot with {Plot=41},false) || HouseRouteBook.Reached(plot,plot with {Room=1},false))
            throw new Exception("House recording must confirm the matching interior or workshop");
        var sir=new HouseRouteBook();
        var goddess=new HouseRouteBook();
        var key=HouseRouteBook.Key(408,979,17,42,false);
        var workshop=HouseRouteBook.Key(408,979,17,42,true);
        HouseStep[] points=[new(0,1,0,1),new(1,1,0,1,true),new(2,1,0,1,false,400)];
        foreach(var command in new[]{"efc","epriv","esha","eshared2","ws"}){
            var mode=EstateTravelCommand.Parse(command)!.Value.Mode;
            if(!HouseRouteBook.ResetAtLanding(mode,false) || HouseRouteBook.ResetAtLanding(mode,true))
                throw new Exception("Door priority must be independent of recorded routes "+command);
        }
        if(HouseRouteBook.ResetAtLanding(0,false))throw new Exception("Plot-only commands must not start a door route");
        if(!HouseRouteBook.Valid(points)||HouseRouteBook.Valid([points[0],points[1] with {X=50}])||
           HouseRouteBook.Valid([points[0],points[1] with {Y=float.NaN}]))throw new Exception("House route constraints");
        HouseStep[] walk=[new(0,0,0,0),new(3,0,0,0),new(6,0,0,0),new(9,0,0,0)];
        int Join(float x,float y=0,float z=0,bool visible=true)=>
            HouseRouteBook.JoinIndex(walk,new(x,y,z),(_,_)=>visible);
        if(Join(4.5f)!=2 || Join(4.5f,0,.4f)!=2 || Join(4.5f,1)!=-1 ||
            Join(4.5f,0,2)!=-1 || Join(4.5f,0,.4f,false)!=-1 || Join(0)!=0 ||
            HouseRouteBook.JoinIndex(points,new(1.1f,1,0),(_,_)=>true)!=1)
            throw new Exception("Resume from the path without skipping jump markers or joining through a wall or floor");
        sir.Edit(key,points);
        var sent=sir.Queue[key];
        var ack=sent with {Revision=1};
        sir.Apply([ack],sent,ack);
        goddess.Apply([ack],null,null);
        if(sir.Queue.Count!=0||!goddess.Read(key).SequenceEqual(points)||goddess.Read(workshop).Length>0||
           goddess.Read(HouseRouteBook.Key(409,979,17,42,false)).Length>0)throw new Exception("House route identity");
        sir.Edit(key,[]);
        goddess.Edit(key,[points[0],points[1]]);
        var changed=goddess.Queue[key] with {Revision=2};
        sir.Apply([changed],sir.Queue[key],changed);
        if(!sir.Conflicts.ContainsKey(key)||sir.Read(key).Length!=2)throw new Exception("Route conflict lost");
        sir.Edit(key,[]);
        var removal=sir.Queue[key] with {Revision=3};
        goddess.Apply([removal],goddess.Queue[key],changed);
        if(goddess.Read(key).Length!=0)throw new Exception("Deleted route resurrected");
    }
}
