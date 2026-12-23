namespace EquinoxCompanion;

// A crew belongs to a single FC. Slot is the zero-based workshop slot, never a row index.
internal static class SubmarineProgression
{
    internal const int Start=85;
    internal const string OJ="Preset · Fight Club · OJ";
    internal static bool Leveling(string mode)=>mode is "Level up" or "Level up + unlock";
    internal sealed record Boat(int Slot,uint Registration,int Rank,string Mode,bool Fit);
    internal readonly record struct Choice(int Slot,uint Registration)
    {
        internal bool Matches(Boat boat)=>Slot==boat.Slot && Registration==boat.Registration && Registration!=0;
    }

    // Use the existing paired preset channel in a separate namespace from numeric FC IDs.
    // An empty choice means "first eligible". Off is an explicit, synchronizable disable.
    internal static string Key(string fc)=>"@3+1/"+fc;
    private const string Prefix="Preset · 3+1 ";
    internal static string Encode(Choice choice)=>Prefix+choice.Slot+"/"+choice.Registration;
    internal static Choice? Decode(string? mode)
    {
        if(mode==null || !mode.StartsWith(Prefix,StringComparison.Ordinal))return null;
        var fields=mode[Prefix.Length..].Split('/');
        if(fields.Length!=2 || !int.TryParse(fields[0],out var slot) || slot is <0 or >3 ||
            !uint.TryParse(fields[1],out var registration))return null;
        return new Choice(slot,registration);
    }

    internal static Choice Pick(IReadOnlyList<Boat> fleet,Choice preferred)
    {
        // A manual OJ assignment already occupies the gil job.
        if(fleet.Any(b=>b.Mode==OJ) || fleet.Select(b=>b.Slot).Distinct().Count()!=fleet.Count)return default;
        var ready=fleet.Where(b=>b.Slot is >=0 and <=3 && b.Registration!=0 && b.Rank>=Start &&
            b.Fit && Leveling(b.Mode)).OrderByDescending(b=>b.Slot==3)
            .ThenByDescending(b=>preferred.Matches(b)).ThenByDescending(b=>b.Rank).ThenBy(b=>b.Slot).FirstOrDefault();
        return ready==null ? default : new(ready.Slot,ready.Registration);
    }

    internal static bool Fits(int surveillance,int retrieval,int favor,int[] limits)=>
        limits.Length==5 && surveillance>=limits[1] && retrieval>=limits[3] && favor>=limits[4];

    // Normalize the supplied R145 gross/day estimates to a constant expected haul per trip.
    // These are rounded benchmarks, not guarantees or observed income from a particular FC.
    internal readonly record struct Benchmark(string Route,int Minutes,int GilPerDay)
    {
        internal double PerTrip=>GilPerDay*Minutes/1440d;
        internal int Estimate(int seconds)=>seconds>0?(int)Math.Round(PerTrip*86400d/seconds):0;
    }
    internal static readonly Benchmark[] Routes=[
        new("OJ",1161,147416),new("MOJ",1392,145573),new("JOZ",1543,158523),
        new("MROJ",1641,159186),new("MOJZ",1774,155631),new("MROJZ",2023,165436),new("JORZ",1816,166954)];

    internal static string Code(IEnumerable<ushort> parts)=>string.Concat(parts.Select(id=>{
        if(id is 0 or >40)return "?";
        int type=(id-1)/4;
        return "SUWCY"[type%5].ToString()+(type>=5?"+":"");
    }));

    internal static Dictionary<uint,int> Outstanding(IEnumerable<uint> desired,IReadOnlyDictionary<uint,int> spare,
        IEnumerable<(uint Id,int Quantity)> queue,int completed)
    {
        var stock=spare.ToDictionary(k=>k.Key,k=>k.Value);
        foreach(var (id,count) in queue){
            var done=Math.Min(count,completed);
            completed-=done;
            stock[id]=stock.GetValueOrDefault(id)+count-done;
        }
        return desired.GroupBy(id=>id).Select(g=>(g.Key,Count:g.Count()-stock.GetValueOrDefault(g.Key)))
            .Where(x=>x.Count>0).ToDictionary(x=>x.Key,x=>x.Count);
    }
}
