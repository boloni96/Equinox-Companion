namespace EquinoxCompanion;

// A crew belongs to a single FC. Slot is the zero-based workshop slot, never a row index.
internal static class SubmarineProgression
{
    internal const int Start=77;
    internal const int MarketRank=145;
    // SubmarinePart row IDs in outfitting order (hull, stern, bow, bridge).
    internal static ushort[] GilKit()=>[31,24,25,34];    // W+S+U+C+
    internal static ushort[] MarketKit()=>[35,28,37,34]; // C+U+Y+C+
    internal static IEnumerable<ushort> Upgrades(ushort[] fitted,ushort[] target)=>
        target.Where((part,index)=>part!=fitted[index]);
    internal const string Best="Preset · Fight Club · BEST";
    internal const long Week=7*24*60*60;
    internal const string OJ="Preset · Fight Club · OJ";
    internal static bool Leveling(string mode)=>mode is "Level up" or "Level up + unlock";
    internal sealed record Boat(int Slot,uint Registration,int Rank,string Mode,bool Fit);
    internal readonly record struct Choice(int Slot,uint Registration,bool BestGil=true,bool OneUnlocker=false,long WeeklyFrom=0)
    {
        internal bool Weekly=>WeeklyFrom>0;
        internal long WeekIndex(long now)=>Math.Max(0,now-WeeklyFrom)/Week;
        internal bool Matches(Boat boat)=>Slot==boat.Slot && Registration==boat.Registration && Registration!=0;
    }

    internal static Choice ThreePlusOne=>new(0,0);
    internal static Choice TwoPlusTwo(long start)=>new(0,0,true,true,start);

    internal static bool HasCompany(string? id)=>!string.IsNullOrWhiteSpace(id) && id!="0";
    internal static IEnumerable<string> Companies(IEnumerable<string> observed,IEnumerable<string> cached)=>
        observed.Union(cached,StringComparer.Ordinal).Where(HasCompany);

    // Selecting the current strategy through another character must keep the
    // weekly clock, the pinned slot, and both of the company's overrides.
    internal static int StrategyIndex(Choice? choice)=>choice==null?0:choice.Value.Weekly?2:1;
    internal static Choice? SelectStrategy(Choice? current,int index,long now)
    {
        if(StrategyIndex(current)==index)return current;
        return index switch {
            0=>null,
            1=>ThreePlusOne,
            2 when now>0=>TwoPlusTwo(now),
            _=>current
        };
    }

    // Use the existing paired preset channel in a separate namespace from numeric FC IDs.
    // An empty choice means "first eligible". Off is an explicit, synchronizable disable.
    internal static string Key(string fc)=>"@3+1/"+fc;
    private const string Prefix="Preset · 3+1 ";
    private const string WeeklyPrefix="Preset · 2+2 ";
    // Older strategies used 0 or no flags for the default OJ job. Upgrade those to BEST
    // without resetting the temporary farmer, unlocker setting or weekly rotation.
    // Bit 4 records an explicit OJ override made after the change of default.
    private static bool ValidFlags(int value)=>value is 0 or 1 or 2 or 3 or 4 or 6;
    internal static string Encode(Choice choice)
    {
        var flags=(choice.BestGil?1:4)|(choice.OneUnlocker?2:0);
        var identity=choice.Weekly?WeeklyPrefix+choice.WeeklyFrom:Prefix+choice.Slot+"/"+choice.Registration;
        return identity+"/"+flags;
    }
    internal static Choice? Decode(string? mode)
    {
        if(mode==null)return null;
        if(mode.StartsWith(WeeklyPrefix,StringComparison.Ordinal)){
            var pair=mode[WeeklyPrefix.Length..].Split('/');
            if(pair.Length!=2 || !long.TryParse(pair[0],out var start) || start is <=0 or >253402300799 ||
                !int.TryParse(pair[1],out var bits) || !ValidFlags(bits))return null;
            return new Choice(0,0,(bits&4)==0,(bits&2)!=0,start);
        }
        if(!mode.StartsWith(Prefix,StringComparison.Ordinal))return null;
        var fields=mode[Prefix.Length..].Split('/');
        int flags=0;
        if(fields.Length is <2 or >3 || fields.Length==3 && (!int.TryParse(fields[2],out flags)||!ValidFlags(flags)) ||
            !int.TryParse(fields[0],out var slot) || slot is <0 or >3 ||
            !uint.TryParse(fields[1],out var registration))return null;
        return new Choice(slot,registration,(flags&4)==0,(flags&2)!=0);
    }

    internal static Choice Pick(IReadOnlyList<Boat> fleet,Choice preferred)
    {
        // A manual OJ assignment already occupies the gil job.
        if(fleet.Any(b=>b.Mode is OJ or Best or "Plan · Fight Club · OJ") ||
            fleet.Select(b=>b.Slot).Distinct().Count()!=fleet.Count)return default;
        var ready=fleet.Where(b=>b.Slot is >=0 and <=3 && b.Registration!=0 && b.Rank>=Start &&
            b.Fit && Leveling(b.Mode)).OrderByDescending(b=>b.Slot==3)
            .ThenByDescending(b=>preferred.Matches(b)).ThenByDescending(b=>b.Rank).ThenBy(b=>b.Slot).FirstOrDefault();
        return ready==null ? default : preferred with{Slot=ready.Slot,Registration=ready.Registration};
    }

    internal static string LevelMode(IReadOnlyList<Boat> fleet,Choice gil,Boat boat,bool single)
    {
        if(!single || !Leveling(boat.Mode) || gil.Matches(boat))return boat.Mode;
        var leader=fleet.Where(b=>b.Registration!=0 && b.Slot is >=0 and <4 && Leveling(b.Mode) && !gil.Matches(b))
            .OrderByDescending(b=>b.Rank).ThenBy(b=>b.Slot).FirstOrDefault();
        if(leader==null || boat.Registration==0)return boat.Mode;
        return leader.Slot==boat.Slot?"Level up + unlock":"Level up";
    }

    // Resolve from the saved order on every departure. Only full-loot, reachable and
    // unlocked plans participate. The selector never changes a fixed preset.
    internal static string ResolveBest(string mode,IEnumerable<(string Mode,int Daily,int Seconds,bool Available)> plans)
    {
        if(mode!=Best)return mode;
        return plans.Where(p=>p.Available && p.Daily>0 && p.Seconds>0)
            .OrderByDescending(p=>p.Daily).ThenBy(p=>p.Seconds).Select(p=>p.Mode).FirstOrDefault()??Best;
    }

    internal static bool FixedFarm(string mode)=>mode==Best || Routes.Any(r=>
        mode=="Preset · Fight Club · "+r.Route || mode=="Plan · Fight Club · "+r.Route);

    internal static string Role(IReadOnlyList<Boat> fleet,Choice? strategy,Boat vessel,int cap,long now)
    {
        if(strategy is not {} settings || !Leveling(vessel.Mode))return vessel.Mode;
        var farm=settings.BestGil?Best:OJ;
        if(!settings.Weekly){
            var chosen=Pick(fleet,settings);
            return chosen.Matches(vessel)?farm:LevelMode(fleet,chosen,vessel,settings.OneUnlocker);
        }
        // Use real workshop slots, independent of table order, login order and local time.
        if(fleet.Any(b=>b.Slot is <0 or >3 || b.Registration==0) ||
            fleet.Select(b=>b.Slot).Distinct().Count()!=fleet.Count)return vessel.Mode;
        var managed=fleet.Where(b=>Leveling(b.Mode)).OrderBy(b=>b.Slot).ToArray();
        var eligible=managed.Where(b=>b.Rank>=Start && b.Fit).ToArray();
        var earning=eligible.Where(b=>b.Rank>=cap).Select(b=>b.Slot).ToHashSet();
        var remaining=eligible.Where(b=>b.Rank<cap).ToArray();
        int vacancies=Math.Max(0,2-earning.Count-fleet.Count(b=>FixedFarm(b.Mode)));
        long week=settings.WeekIndex(now);
        if(remaining.Length==4 && vacancies==2){
            foreach(var b in remaining.Where(b=>b.Slot%2!=(week%2)))earning.Add(b.Slot);
        }else if(remaining.Length>0){
            // With fewer eligible subs, rotate the remaining places fairly. Max-rank subs keep earning.
            for(int i=0;i<Math.Min(vacancies,remaining.Length);i++)
                earning.Add(remaining[(int)((week*vacancies+i)%remaining.Length)].Slot);
        }
        if(earning.Contains(vessel.Slot))return farm;
        if(!settings.OneUnlocker)return vessel.Mode;
        var leader=managed.Where(b=>!earning.Contains(b.Slot)).OrderByDescending(b=>b.Rank).ThenBy(b=>b.Slot).FirstOrDefault();
        return leader?.Slot==vessel.Slot?"Level up + unlock":"Level up";
    }

    internal static bool Fits(int surveillance,int retrieval,int favor,int[] limits)=>
        limits.Length==5 && surveillance>=limits[1] && retrieval>=limits[3] && favor>=limits[4];

    // Keep missing observations separate from measured shortfalls. Only a
    // confirmed shortfall can justify recommending a kit in the roster.
    internal readonly record struct BuildCheck(string Reason,bool NeedsParts=false)
    {
        internal bool Ready=>Reason=="";
    }

    internal static BuildCheck CheckOjStats(int surveillance,int retrieval,int favor,int[] limits)
    {
        if(limits.Length!=5)return new("Check OJ thresholds");
        if(Fits(surveillance,retrieval,favor,limits))return new("");
        var gaps=new List<string>();
        if(surveillance<limits[1])gaps.Add("Surv +"+(limits[1]-surveillance));
        if(retrieval<limits[3])gaps.Add("Retr +"+(limits[3]-retrieval));
        if(favor<limits[4])gaps.Add("Favor +"+(limits[4]-favor));
        return new(string.Join(" · ",gaps),true);
    }

    internal static bool RecommendGilKit(Boat boat,BuildCheck fitted,BuildCheck kit)=>
        boat.Rank>=Start && boat.Slot is >=0 and <=3 && boat.Registration!=0 &&
        (Leveling(boat.Mode) || boat.Mode is Best or OJ) && fitted.NeedsParts && kit.Ready;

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
