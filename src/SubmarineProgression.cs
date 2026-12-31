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
    internal sealed record Boat(int Slot,uint Registration,int Rank,string Mode,bool Fit)
    {
        internal long? Experience {get;init;}
    }
    internal readonly record struct Choice(int Slot,uint Registration,bool BestGil=true,bool OneUnlocker=false,long WeeklyFrom=0,
        int FirstPair=0,bool ShareParts=true)
    {
        internal bool Weekly=>WeeklyFrom>0;
        internal long WeekIndex(long now)=>Math.Max(0,now-WeeklyFrom)/Week;
        internal int WaitKey(long now)=>FirstPair==0?-(int)WeekIndex(now)-1:Target(now);
        internal int Target(long now)=>FirstPair==0?0:WeekIndex(now)%2==0?FirstPair:15^FirstPair;
        internal bool Matches(Boat boat)=>Slot==boat.Slot && Registration==boat.Registration && Registration!=0;
    }

    internal static Choice ThreePlusOne=>new(0,0);
    internal static Choice TwoPlusTwo(long start)=>new(0,0,true,true,start);

    // Seed once, never re-sort a running rotation when one voyage earns EXP.
    // A planned refit may make a high-ranked sub ready later. Fit and unlocks
    // are still checked separately for every actual departure.
    internal static int RankedPair(IReadOnlyList<Boat> fleet)
    {
        if(fleet.Count!=4 || fleet.Any(b=>!KnownSlot(b) || b.Rank<=0) ||
            fleet.Select(b=>b.Slot).Distinct().Count()!=4)return 0;
        return fleet.OrderByDescending(b=>b.Rank).ThenByDescending(b=>b.Experience)
            .ThenBy(b=>b.Slot).Take(2).Sum(b=>1<<b.Slot);
    }

    internal static bool HasCompany(string? id)=>!string.IsNullOrWhiteSpace(id) && id!="0";
    internal static IEnumerable<string> Companies(IEnumerable<string> observed,IEnumerable<string> cached)=>
        observed.Union(cached,StringComparer.Ordinal).Where(HasCompany);

    // Selecting the current strategy through another character must keep the
    // weekly clock, the pinned slot, and both of the company's overrides.
    internal static int StrategyIndex(Choice? choice)=>choice==null?0:choice.Value.Weekly?2:1;
    internal static Choice? SelectStrategy(Choice? current,int index,long now,IReadOnlyList<Boat>? fleet=null)
    {
        if(StrategyIndex(current)==index)return current;
        return index switch {
            0=>null,
            1=>ThreePlusOne,
            2 when now>0=>TwoPlusTwo(now) with{FirstPair=fleet==null?0:RankedPair(fleet)},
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
        if(choice.Weekly)flags|=(choice.FirstPair<<4)|(choice.ShareParts?0:8);
        var identity=choice.Weekly?WeeklyPrefix+choice.WeeklyFrom:Prefix+choice.Slot+"/"+choice.Registration;
        return identity+"/"+flags;
    }
    internal static Choice? Decode(string? mode)
    {
        if(mode==null)return null;
        if(mode.StartsWith(WeeklyPrefix,StringComparison.Ordinal)){
            var pair=mode[WeeklyPrefix.Length..].Split('/');
            if(pair.Length!=2 || !long.TryParse(pair[0],out var start) || start is <=0 or >253402300799 ||
                !int.TryParse(pair[1],out var bits) || !ValidFlags(bits&7) ||
                (bits>>4) is not (0 or 3 or 5 or 6 or 9 or 10 or 12))return null;
            return new Choice(0,0,(bits&4)==0,(bits&2)!=0,start,bits>>4,(bits&8)==0);
        }
        if(!mode.StartsWith(Prefix,StringComparison.Ordinal))return null;
        var fields=mode[Prefix.Length..].Split('/');
        int flags=0;
        if(fields.Length is <2 or >3 || fields.Length==3 && (!int.TryParse(fields[2],out flags)||!ValidFlags(flags)) ||
            !int.TryParse(fields[0],out var slot) || slot is <0 or >3 ||
            !uint.TryParse(fields[1],out var registration))return null;
        return new Choice(slot,registration,(flags&4)==0,(flags&2)!=0);
    }

    internal static bool Enabled(Boat b)=>b.Mode!="Off" && !string.IsNullOrWhiteSpace(b.Mode);
    private static bool KnownSlot(Boat b)=>b.Registration!=0 && b.Slot is >=0 and <=3;
    internal static bool Eligible(Boat b)=>Enabled(b) && KnownSlot(b) && b.Rank>=Start && b.Fit;

    internal static Choice Pick(IReadOnlyList<Boat> fleet,Choice preferred)
    {
        if(fleet.Select(b=>b.Slot).Distinct().Count()!=fleet.Count)return default;
        var ready=fleet.Where(Eligible).OrderByDescending(b=>b.Slot==3)
            .ThenByDescending(b=>preferred.Matches(b)).ThenByDescending(b=>b.Rank).ThenBy(b=>b.Slot).FirstOrDefault();
        return ready==null ? default : preferred with{Slot=ready.Slot,Registration=ready.Registration};
    }

    // Resolve from the saved order on every departure. Only full-loot, reachable and
    // unlocked plans participate. The selector never changes a fixed preset.
    internal static string ResolveBest(string mode,IEnumerable<(string Mode,int Daily,int Seconds,bool Available)> plans)
    {
        if(mode!=Best)return mode;
        return plans.Where(p=>p.Available && p.Daily>0 && p.Seconds>0)
            .OrderByDescending(p=>p.Daily).ThenBy(p=>p.Seconds).Select(p=>p.Mode).FirstOrDefault()??Best;
    }

    internal enum Hold { None, Off, Slots, Crew, Farmers }

    // One exchange can be ready before all four ships can trade jobs. For
    // mixed ranks only choose from the mature slots. Keep both farmers when
    // possible, with the third mature boat taking its turn at leveling.
    internal sealed record Shift(int Mask,(int Receiver,int Donor)[] Pairs)
    {
        internal IReadOnlyDictionary<int,string>? SoloOrders {get;init;}
        internal bool Single=>Pairs.Length==1;
        internal bool InPair(int slot)=>Pairs.Any(p=>p.Receiver==slot || p.Donor==slot);
        internal string Label=>SubmarineExchange.Labels(Mask);
    }

    internal static Shift? PartShift(IReadOnlyList<Boat> fleet,Choice settings,int cap,long now)
    {
        if(!settings.Weekly || !settings.ShareParts || fleet.Count!=4 ||
            fleet.Any(b=>!Enabled(b) || !KnownSlot(b) || b.Rank<=0 || b.Rank>=cap) ||
            fleet.Select(b=>b.Slot).Distinct().Count()!=4)return null;
        // Three mature boats use a three-week rotation. Start that cycle
        // with the saved pair, then give everyone a turn without lending
        // parts to a boat below the minimum rank.
        var mature=fleet.Where(b=>b.Rank>=Start)
            .OrderByDescending(b=>(settings.FirstPair&(1<<b.Slot))!=0).ThenBy(b=>b.Slot).ToArray();
        var ready=mature.Where(Eligible).ToArray();
        if(ready.Length==0 || mature.Length<2)return null;
        if(ready.Length>=2 && mature.Length==4){
            int mask=settings.Target(now);
            if(mask==0)return null;
            var pairs=SubmarineExchange.Pairs(mask).ToArray();
            if(pairs.Length!=2)return null;
            // When both usable kits are in one pair, cross the donors so
            // the other target can actually receive a kit.
            if(ready.Length==2 && pairs.Any(p=>!ready.Any(b=>b.Slot==p.Receiver || b.Slot==p.Donor)))
                pairs=[(pairs[0].Receiver,pairs[1].Donor),(pairs[1].Receiver,pairs[0].Donor)];
            return new(mask,pairs);
        }
        int jobs=Math.Min(2,ready.Length);
        if(mature.Length<=jobs)return null;
        int start=(int)(settings.WeekIndex(now)*jobs%mature.Length);
        var targets=Enumerable.Range(0,jobs).Select(i=>mature[(start+i)%mature.Length]).ToArray();
        var receiver=targets.FirstOrDefault(b=>!b.Fit)??targets[0];
        // A scheduled farmer without suitable parts borrows from a ready
        // partner. Dispatch keeps the old farmer until an exchange succeeds.
        var donor=ready.FirstOrDefault(b=>!targets.Contains(b))??
            mature[(start+mature.Length-1)%mature.Length];
        return new(targets.Sum(b=>1<<b.Slot),[(receiver.Slot,donor.Slot)]);
    }

    // Fitting intent is independent of admission to a gil route. In particular,
    // a new 2+2 fleet can have both kits delivered but no qualifying hull yet.
    // Neither this nor the preview may turn an unverified kit into a launch.
    internal static int StartingFarmers(IReadOnlyList<Boat> fleet,Choice choice,long now)
    {
        if(!choice.Weekly || !choice.ShareParts || fleet.Count!=4 ||
            fleet.Any(b=>!KnownSlot(b) || !Enabled(b) || b.Rank<=0) ||
            fleet.Select(b=>b.Slot).Distinct().Count()!=4 || fleet.Count(Eligible)>=2)return 0;
        int preferred=choice.Target(now);
        var targets=fleet.Where(b=>b.Rank>=Start)
            .OrderByDescending(Eligible)
            .ThenByDescending(b=>(preferred&(1<<b.Slot))!=0)
            .ThenByDescending(b=>b.Rank).ThenByDescending(b=>b.Experience)
            .ThenBy(b=>b.Slot).Take(2).ToArray();
        return targets.Length==2?targets.Sum(b=>1<<b.Slot):0;
    }

    internal static Shift? FittingShift(IReadOnlyList<Boat> fleet,Choice choice,int cap,long now,
        bool priority,Func<int,ushort[]> parts,Func<int,long> returns)
    {
        int mask=priority?StartingFarmers(fleet,choice,now):0;
        if(mask==0)return JobShift(fleet,choice,cap,now);
        // Use a loose kit for the earlier return when only the other pair has
        // parts to lend. A younger boat can donate, never farm. The optimizer
        // checks costs, ranks, fixed orders, temporary copies and both routes.
        var kit=GilKit();
        var farmers=fleet.Where(b=>(mask&(1<<b.Slot))!=0)
            .OrderByDescending(Eligible).ThenBy(b=>returns(b.Slot)).ThenBy(b=>b.Slot).ToArray();
        var others=fleet.Where(b=>(mask&(1<<b.Slot))==0).OrderBy(b=>b.Slot).ToArray();
        int Useful(int g,int l)=>kit.Count(id=>parts(l).Contains(id) && !parts(g).Contains(id));
        int a=farmers[0].Slot,b=farmers[1].Slot,c=others[0].Slot,d=others[1].Slot;
        int straight=Useful(a,c)+Useful(b,d),cross=Useful(a,d)+Useful(b,c);
        if(cross>straight || cross==straight && Useful(a,c)>Useful(a,d))(c,d)=(d,c);
        return new(mask,[(a,c),(b,d)]);
    }

    // Live refits also cover boats outside this week's exchanges. Self pairs
    // never borrow fitted components or change who has a gil assignment.
    internal static Shift? JobShift(IReadOnlyList<Boat> fleet,Choice settings,int cap,long now)
    {
        if(!settings.Weekly || !settings.ShareParts || fleet.Any(b=>!KnownSlot(b)) ||
            fleet.Select(b=>b.Slot).Distinct().Count()!=fleet.Count)return null;
        var plan=PlanFleet(fleet,settings,cap,now);
        var pairs=plan.Work?.Pairs.ToList()??[];
        var orders=new Dictionary<int,string>();
        int mask=plan.Work?.Mask??0;
        foreach(var b in fleet.OrderBy(b=>b.Slot)){
            if(!Enabled(b) || b.Rank<1 || plan.Work?.InPair(b.Slot)==true)continue;
            string mode=plan.Order(b);
            if(mode is Best or OJ){
                if(b.Rank<Start)continue;
                mask|=1<<b.Slot;
            }else if(!Leveling(mode) || b.Rank>=cap)continue;
            orders[b.Slot]=mode;
            pairs.Add((b.Slot,b.Slot));
        }
        return pairs.Count==0?null:new(mask,pairs.ToArray()){SoloOrders=orders};
    }

    internal sealed record Rotation(Choice Settings,Hold Reason,int Participants,int Ready,int Capped,
        IReadOnlySet<int> Farmers,int Unlocker)
    {
        internal Shift? Work {get;init;}
        internal bool Active=>Reason==Hold.None;
        internal bool Swaps=>Active && Settings.Weekly && Capped<2 &&
            (Ready>2 || Work!=null);
        internal bool Applies(Boat b)=>Active && Enabled(b) && KnownSlot(b);
        internal string Order(Boat b)
        {
            if(!Applies(b))return b.Mode;
            if(Farmers.Contains(b.Slot))return Settings.BestGil?Best:OJ;
            if(Settings.OneUnlocker)return b.Slot==Unlocker?"Level up + unlock":"Level up";
            return Leveling(b.Mode)?b.Mode:"Level up";
        }
    }

    // Both preview and launch plan the entire FC from the same rules. Do not
    // reserve jobs for saved presets or partially apply an incomplete split.
    internal static Rotation PlanFleet(IReadOnlyList<Boat> fleet,Choice? strategy,int cap,long now)
    {
        var settings=strategy.GetValueOrDefault();
        var enabled=fleet.Where(Enabled).OrderBy(b=>b.Slot).ToArray();
        var eligible=enabled.Where(Eligible).ToArray();
        var earning=new HashSet<int>();
        Rotation Saved(Hold reason)=>new(settings,reason,enabled.Length,eligible.Length,0,earning,-1);
        if(strategy==null)return Saved(Hold.Off);
        if(fleet.Select(b=>b.Slot).Distinct().Count()!=fleet.Count ||
            (settings.Weekly && enabled.Any(b=>!KnownSlot(b))))return Saved(Hold.Slots);
        if(settings.Weekly && enabled.Length!=4)return Saved(Hold.Crew);
        var work=PartShift(fleet,settings,cap,now);
        if(eligible.Length<(settings.Weekly?2:1) && work==null)return Saved(Hold.Farmers);
        int capped=0;
        if(!settings.Weekly){
            earning.Add(Pick(fleet,settings).Slot);
        }else{
            foreach(var b in eligible.Where(b=>b.Rank>=cap))earning.Add(b.Slot);
            capped=earning.Count;
            var remaining=eligible.Where(b=>b.Rank<cap).ToArray();
            int vacancies=Math.Max(0,2-capped);
            long week=settings.WeekIndex(now);
            if(work is {Single:true}){
                foreach(var b in remaining.Where(b=>(work.Mask&(1<<b.Slot))!=0))earning.Add(b.Slot);
                foreach(var b in remaining)if(earning.Count<2)earning.Add(b.Slot);
            }else if(work!=null){
                // During a staggered handoff pick one qualified boat per pair.
                // The other pair can continue independently while its partner is away.
                foreach(var (target,partner) in work.Pairs){
                    var ready=remaining.FirstOrDefault(b=>b.Slot==target)??remaining.FirstOrDefault(b=>b.Slot==partner);
                    if(ready!=null)earning.Add(ready.Slot);
                }
                foreach(var b in remaining)if(earning.Count<2)earning.Add(b.Slot);
            }else if(remaining.Length==4){
                int mask=settings.FirstPair!=0?settings.Target(now):week%2==0?10:5;
                foreach(var b in remaining.Where(b=>(mask&(1<<b.Slot))!=0))earning.Add(b.Slot);
            }else{
                // With only two eligible subs the pair stays put. A third joins
                // the weekly rotation as soon as its fitted build qualifies.
                if(settings.FirstPair!=0 && vacancies>0 && remaining.Length>vacancies)
                    remaining=remaining.OrderByDescending(b=>(settings.FirstPair&(1<<b.Slot))!=0).ToArray();
                for(int i=0;i<vacancies;i++)
                    earning.Add(remaining[(int)((week*vacancies+i)%remaining.Length)].Slot);
            }
        }
        var leader=enabled.Where(b=>KnownSlot(b) && !earning.Contains(b.Slot))
            .OrderByDescending(b=>b.Rank).ThenBy(b=>b.Slot).FirstOrDefault();
        return new(settings,Hold.None,enabled.Length,eligible.Length,capped,earning,leader?.Slot??-1){Work=work};
    }

    // Forecast the next boundary with today's recorded ranks and unlocks.
    // A scheduled receiver may still depend on a partner returning its kit.
    internal static Rotation NextShift(IReadOnlyList<Boat> fleet,Rotation current,int cap,long now)
    {
        var choice=current.Settings;
        return !choice.Weekly?current:PlanFleet(fleet,choice,cap,
            choice.WeeklyFrom+(choice.WeekIndex(now)+1)*Week);
    }
    internal static Rotation AfterSharing(IReadOnlyList<Boat> fleet,Rotation next)
    {
        if(!next.Active || next.Work is not {} shift)return next;
        var target=SubmarineExchange.Indices(shift.Mask).ToHashSet();
        if(target.SetEquals(next.Farmers))return next;
        int leader=fleet.Where(b=>next.Applies(b) && !target.Contains(b.Slot))
            .OrderByDescending(b=>b.Rank).ThenBy(b=>b.Slot).FirstOrDefault()?.Slot??-1;
        return next with{Farmers=target,Unlocker=leader};
    }

    internal static string Role(IReadOnlyList<Boat> fleet,Choice? strategy,Boat vessel,int cap,long now)=>
        PlanFleet(fleet,strategy,cap,now).Order(vessel);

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

    internal static bool RecommendGilKit(Boat boat,BuildCheck fitted,BuildCheck kit,bool fcStrategy=false)=>
        boat.Rank>=Start && boat.Slot is >=0 and <=3 && boat.Registration!=0 &&
        ((fcStrategy && Enabled(boat)) || Leveling(boat.Mode) || boat.Mode is Best or OJ) && fitted.NeedsParts && kit.Ready;

    // Explain the same decision used for departure, including why a saved
    // fallback ran. A resolved saved BEST route is not proof the split ran.
    internal sealed record DispatchCheck(Boat Boat,string Effective,BuildCheck Gear,string Upgrade);
    internal readonly record struct NextStep(string Text,bool Action=false);
    internal sealed record StrategyReport(string Status,string Detail,bool Attention,NextStep[] Steps);

    internal static StrategyReport InspectStrategy(Rotation plan,DispatchCheck[] crew,IReadOnlySet<int> sectors)
    {
        bool weekly=plan.Settings.Weekly;
        int target=weekly?2:1;
        string missing=sectors.Contains(15)?(sectors.Contains(10)?"":"J"):(sectors.Contains(10)?"O":"O + J");
        bool unresolved=crew.Any(s=>s.Effective==Best);
        var notes=new List<string>();
        string status;
        if(!plan.Active){
            status=plan.Reason switch {
                Hold.Slots=>"Check slots",
                Hold.Crew=>$"{plan.Participants}/4 enabled",
                _=>$"{plan.Ready}/{target} ready"
            };
            status="Saved · "+status;
            if(crew.Length==0)notes.Add("Open the FC workshop voyage panel to record the fleet.");
            else if(plan.Reason==Hold.Slots)
                notes.Add("Open the FC workshop voyage panel to refresh missing or duplicate slots.");
            else if(plan.Reason==Hold.Crew){
                if(crew.Length<4)notes.Add("Register or refresh the missing workshop slots.");
                if(crew.Any(s=>!Enabled(s.Boat)))notes.Add("2+2 needs four enabled subs. Choose a saved voyage for each Off slot to include it.");
            }else if(plan.Participants==0)notes.Add("Choose a saved voyage to enable a sub.");
            else if(plan.Reason==Hold.Farmers && weekly && plan.Settings.ShareParts && plan.Ready==1 &&
                crew.Count(s=>s.Boat.Rank>=Start)==1)
                notes.Add($"Level a second sub to R{Start} to start sharing the gil build.");
            else if(plan.Reason==Hold.Farmers && weekly && plan.Settings.ShareParts && plan.Ready==0)
                notes.Add($"Start with two R{Start}+ subs and one shared gil build. Two gil builds enable full 2+2. Check OJ range, T3 surveillance, optimal retrieval and favor.");
            else if(plan.Reason==Hold.Farmers){
                int need=target-plan.Ready;
                notes.Add($"Need {need} more gil-ready "+(need==1?"sub.":"subs.")+
                    $" Each needs R{Start}+, OJ range, T3 surveillance, optimal retrieval and favor.");
            }
            if(missing!="" && plan.Participants>0)
                notes.Add($"Verify {missing} at the voyage panel. If locked, use Level up + unlock.");
            if(crew.Length>0)notes.Add("Using saved voyages until the FC qualifies.");
        }else if(weekly){
            status=$"{plan.Farmers.Count} farming · "+(plan.Capped>=2?$"{plan.Capped} at cap":
                plan.Ready<4 && plan.Capped==0 && plan.Settings.ShareParts && plan.Settings.FirstPair!=0?"Share parts":
                plan.Ready==2?"Same pair":plan.Ready==3?"3 rotate":"Weekly");
            if(plan.Capped>0)notes.Add("Eligible capped subs keep farming.");
            if(plan.Work is {Single:true} shift){
                if(plan.Ready==1)status="1 farming · 1+1 sharing";
                else if(plan.Ready==2)status="2 farming · 1 pair sharing";
                var pair=shift.Pairs[0];
                notes.Add($"Weekly pair #{pair.Receiver+1} and #{pair.Donor+1}. A working farmer stays on duty until its partner qualifies. Lower ranks level without lending parts.");
            }
            else if(plan.Settings.ShareParts && plan.Settings.FirstPair!=0 && plan.Capped==0)
                notes.Add("The scheduled pair takes gil duty after collection. Eligible fitted builds stay in place.");
            else if(plan.Swaps && plan.Ready==4 && plan.Capped==0)
                notes.Add("The two gil crews alternate weekly on return. No part changes needed.");
            else if(plan.Swaps)notes.Add($"{plan.Ready}/4 qualify. Only eligible subs below cap swap jobs.");
            else if(plan.Capped<2)notes.Add("Only two qualify. The same pair farms until a third sub qualifies.");
        }else{
            bool permanent=plan.Farmers.Contains(3);
            status=permanent?"1 gil · Slot 4":"1 gil · Temporary";
            if(!permanent)notes.Add("Slot 4 takes over when ready. The temporary farmer then resumes leveling.");
        }
        if(unresolved)notes.Add("BEST found no confirmed route. Check Gil/day and workshop sector access.");
        if(plan.Active)notes.Add("FC strategy takes priority. Saved voyages stay unchanged.");
        NextStep Explain(DispatchCheck sub)
        {
            var b=sub.Boat;
            if(!Enabled(b))return new("Off · Choose a saved voyage to enable",true);
            if(!KnownSlot(b) || crew.Count(s=>s.Boat.Slot==b.Slot)>1)
                return new("Refresh this slot at the workshop voyage panel.",true);
            if(b.Rank<=0)return new("Refresh rank and parts at the workshop.",true);
            if(b.Rank<Start)return new($"Level to R{Start} · {Start-b.Rank} to go",true);
            if(plan.Work is {Single:true} work && work.InPair(b.Slot) && !b.Fit)
                return new("Share weekly · Keep leveling until the gil build fits");
            if(sub.Gear.NeedsParts){
                string gap=sub.Gear.Reason.Replace("Surv +","Surveillance +").Replace("Retr +","Retrieval +");
                return new(gap+"\n"+(sub.Upgrade.Length>0?sub.Upgrade:"Improve fitted parts in Ship"),true);
            }
            if(!sub.Gear.Ready)return new(sub.Gear.Reason switch {
                "Verify build"=>"Refresh fitted parts at the workshop.",
                "Check OJ thresholds"=>"Check OJ loot data in Voyage planner.",
                _=>sub.Gear.Reason
            },true);
            if(missing!="")return new("Confirm access to "+missing,true);
            if(sub.Effective==Best)return new("No BEST route · Check Gil/day in Voyage planner.",true);
            if(!b.Fit)return new("Refresh rank, build and sectors at the workshop.",true);
            if(!plan.Active)return new("Ready · Using saved voyage");
            if(plan.Farmers.Contains(b.Slot))return new(weekly?
                (plan.Swaps?"Gil this week":"Gil · Staying on duty"):(b.Slot==3?"Gil · Slot 4":"Temporary gil job"));
            return new(sub.Effective=="Level up + unlock"?"Ready · Handling unlocks":weekly?"Ready · Leveling this week":"Ready · Leveling");
        }
        return new(status,string.Join(" ",notes),!plan.Active || unresolved,crew.Select(Explain).ToArray());
    }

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
