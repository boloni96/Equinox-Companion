using EquinoxCompanion;
using System.Runtime.CompilerServices;
internal static class HouseRouteTests
{
    [ModuleInitializer]
    internal static void Run()
    {
        var sir=new HouseRouteBook();
        var goddess=new HouseRouteBook();
        var key=HouseRouteBook.Key(408,979,17,42,false);
        var workshop=HouseRouteBook.Key(408,979,17,42,true);
        HouseStep[] points=[new(0,1,0,1),new(1,1,0,1,true),new(2,1,0,1,false,400)];
        if(!HouseRouteBook.Valid(points)||HouseRouteBook.Valid([points[0],points[1] with {X=50}])||
           HouseRouteBook.Valid([points[0],points[1] with {Y=float.NaN}]))throw new Exception("House route constraints");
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
