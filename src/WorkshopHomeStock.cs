using L=EquinoxCompanion.SubmarineLevelKits;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

// A shared fleet can rotate its four builds. Count physical copies across
// all four slots, without attaching a permanent role to a particular boat.
internal static class WorkshopHomeStock
{
    internal static int[] Reserve(ushort[][] equipped,ushort[]? levelPreference,ushort[][]? explicitTargets=null)
    {
        var need=new int[41];
        if(equipped.Length!=4 || equipped.Any(parts=>parts==null || !X.Valid(parts)))return need;
        var fitted=new int[41];
        foreach(var id in equipped.SelectMany(parts=>parts))fitted[id]++;
        var exact=levelPreference!=null && L.Normal(levelPreference);
        var level=exact?levelPreference!:L.ReuseBridge();
        foreach(var id in SubmarineProgression.GilKit().Concat(level))need[id]+=2;
        // An equipped modified Unkiu bridge already supplies one leveling
        // bridge. No other modified part substitutes for a normal component.
        if(!exact)need[6]=Math.Max(0,need[6]-fitted[26]);
        if(explicitTargets!=null){
            var assigned=new int[41];
            foreach(var parts in explicitTargets)
                if(parts!=null && X.Valid(parts))foreach(var id in parts)assigned[id]++;
            for(int id=1;id<=40;id++)need[id]=Math.Max(need[id],assigned[id]);
        }
        for(int id=1;id<=40;id++)need[id]=Math.Max(0,need[id]-fitted[id]);
        return need;
    }
}
