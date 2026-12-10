using System.Runtime.CompilerServices;
using EquinoxCompanion;
internal static class MapCursor551Tests
{
    [ModuleInitializer] internal static void Run()
    {
        const string division="Empyreum Southwest", subdivision="Empyreum Southwest Subdivision";
        if(!MapTravelPolicy.ResidentialDestination([3723],[subdivision],3723,subdivision) ||
            MapTravelPolicy.ResidentialDestination([3723],[subdivision],3717,division) ||
            MapTravelPolicy.ResidentialDestination([3717,3723],[division],3723,subdivision) ||
            !MapTravelPolicy.ResidentialDestination([3723],[],3723,subdivision))
            throw new Exception("Empyreum residential destination mismatch");
        // Gridania uses keyed shard markers and a separately labelled airship icon.
        if(!MapTravelPolicy.MatchesDestination(4,783,60430,0,false,26,783) ||
           !MapTravelPolicy.MatchesDestination(0,0,60352,549,false,94,549) ||
           MapTravelPolicy.MatchesDestination(0,0,60352,549,false,25,782) ||
           MapTravelPolicy.MatchesDestination(0,0,123,549,false,94,549))
            throw new Exception("Gridania map destination identity mismatch");
        // Tuliyollal map 855 / marker range 620; mouse digits from the .550 user report.
        var samples=new[]{(935,498,(ushort)11,(ushort)3,(ushort)6,(ushort)7),
            (777,908,(ushort)9,(ushort)7,(ushort)10,(ushort)9),
            (1243,298,(ushort)14,(ushort)7,(ushort)4,(ushort)4),
            (844,1255,(ushort)10,(ushort)3,(ushort)14,(ushort)9)};
        foreach(var (mx,my,xi,xd,yi,yd) in samples){
            if(!MapTravelPolicy.Hit(mx,my,180,MapTravelPolicy.CursorCoordinate(xi,xd),MapTravelPolicy.CursorCoordinate(yi,yd)))throw new Exception("Recorded Tuliyollal shard click missed");
            if(MapTravelPolicy.Hit(mx,my,180,xi+xd/100f,yi+yd/100f))throw new Exception("Fixture must reproduce .550 coordinate failure");
        }
        if(MapTravelPolicy.Hit(935,498,180,16.6f,11.7f))throw new Exception("Summoning bell click matched shard");
        if(!float.IsNaN(MapTravelPolicy.CursorCoordinate(11,30)))throw new Exception("Unknown cursor encoding accepted");
        if(MapTravelPolicy.TooltipName("Leatherworkers' Guild & Shaded\r\nBower")!="Leatherworkers' Guild & Shaded Bower")
            throw new Exception("Wrapped Old Gridania shard name was truncated");
        foreach(var name in new[]{"Leatherworkers' Guild & Shaded Bower","Mih Khetto's Amphitheatre","Airship Landing","Dirigible Landing (Yak T'el)","The Gates of Judgement (Coerthas Central Highlands)"}){
            for(var i=0;i<name.Length;i++)
                if(name[i]==' ' && MapTravelPolicy.TooltipName(name[..i]+"\r\n"+name[(i+1)..])!=name)
                    throw new Exception("Wrapped shard name changed: "+name);
        }
        if(!MapTravelPolicy.Hit(1222,802,200,13.1f,9.0f))
            throw new Exception("Leatherworkers' Guild shard click missed");
        if(MapTravelPolicy.TooltipName("Tuliyollal\r(100\ue049)")!="Tuliyollal")throw new Exception("Teleport cost contaminated destination name");
    }
}
