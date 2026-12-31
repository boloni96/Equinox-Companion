using P=EquinoxCompanion.SubmarineProgression;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

// An FC preference follows the leveling jobs. It never replaces a saved
// voyage, a registration-specific fit, or the starting week of a rotation.
internal static class SubmarineLevelKits
{
    internal static ushort[] Balanced()=>[15,4,5,10]; // CSUW
    internal static ushort[] ReuseBridge()=>[15,4,5,6]; // CSUU
    internal static bool IsStarter(ushort[] set)=>set is [3,4,1,6]; // SSSU
    internal static string Kept(ushort[] fitted,ushort[] target)
    {
        if(!X.Valid(fitted) || !Normal(target))return "";
        string[] names=["hull","stern","bow","bridge"];
        var kept=names.Where((_,i)=>fitted[i]==target[i]).ToArray();
        return kept.Length==0?"":kept.Length==4?"Already fitted":"Keep "+string.Join(", ",kept);
    }
    internal static string Key(string fc)=>"@level/"+fc;
    // One zero is a mode tag. A physical fit always has four nonzero IDs.
    internal static ushort[] ByJob()=>[0];
    internal static bool Automatic(ushort[]? choice)=>choice is [0];
    internal static bool Normal(ushort[] set)=>X.Valid(set) && set.All(id=>id<=20);
    internal static string Encode(ushort[]? set)=>set==null?"Off":Automatic(set)?"Preset · Level Auto":set.Length==0?"Preset · Level Keep":
        Normal(set)?"Preset · Level "+string.Join("/",set):throw new ArgumentException("Expected four normal components.");
    internal static ushort[]? Decode(string? raw)
    {
        const string prefix="Preset · Level ";
        if(raw==prefix+"Keep")return [];
        if(raw==prefix+"Auto")return ByJob();
        if(raw==null || !raw.StartsWith(prefix,StringComparison.Ordinal))return null;
        var values=raw[prefix.Length..].Split('/');
        if(values.Length!=4)return null;
        var set=new ushort[4];
        for(int i=0;i<4;i++)if(!ushort.TryParse(values[i],out set[i]))return null;
        return Normal(set)?set:null;
    }

    internal static P.Choice Anchor(P.Choice choice,IReadOnlyList<P.Boat> fleet,int cap,ushort[]? preference,
        Func<int,ushort[]> parts,long now)
    {
        if(preference==null || !choice.Weekly || !choice.ShareParts || choice.FirstPair!=0 ||
            fleet.Count!=4 || fleet.Select(b=>b.Slot).Distinct().Count()!=4 ||
            fleet.Any(b=>!P.Enabled(b) || b.Registration==0 || b.Slot is <0 or >3 || b.Rank<P.Start || b.Rank>=cap))
            return X.Anchor(choice,fleet,cap);
        // An unmodified build may also clear OJ. Start with the existing gil
        // kits if possible, even when all four already clear the thresholds.
        var ready=fleet.Where(P.Eligible).OrderBy(b=>Normal(parts(b.Slot))).ThenBy(b=>b.Slot).ToArray();
        if(ready.Length<2)return choice;
        if(ready.Length==4 && ready.Select(b=>Normal(parts(b.Slot))).Distinct().Count()==1)
            return choice with{FirstPair=10};
        int mask=(1<<ready[0].Slot)|(1<<ready[1].Slot);
        return choice with{FirstPair=choice.WeekIndex(now)%2==0?mask:15^mask};
    }

    internal static bool Training(P.Rotation? plan,P.Boat b,int cap)=>
        plan is {Active:true,Settings.Weekly:true,Settings.ShareParts:true} &&
        plan.Applies(b) && !plan.Farmers.Contains(b.Slot) && b.Rank>=P.Start && b.Rank<cap;

    // In Keep mode a workshop leveling kit may have modified pieces. Keep
    // it together when a W+S+U+C+ farmer passes the gil job to its partner.
    internal static bool KeepLevelSet(ushort[]? preference,ushort[] incoming,ushort[] outgoing)=>
        Normal(incoming) || preference is {Length:0} && outgoing.SequenceEqual(P.GilKit()) &&
            !incoming.SequenceEqual(outgoing);

    internal static X.Option[] Exchange(int receiver,int donor,ushort[] incoming,ushort[] outgoing,
        Func<int,ushort[],X.Grade> grade,ushort[] preference)
    {
        if(receiver==donor || !X.Valid(incoming) || !X.Valid(outgoing) || incoming.SequenceEqual(outgoing) ||
            !grade(donor,outgoing).Gil)return [];
        if(!KeepLevelSet(preference,incoming,outgoing)){
            // Two mixed kits still use the original minimum-component rule.
            return X.Options(receiver,donor,incoming,outgoing,grade);
        }
        if(grade(receiver,incoming).Gil && Normal(outgoing) &&
            (preference.Length==0 || !incoming.SequenceEqual(preference)))return [];
        var next=grade(receiver,outgoing);
        var other=grade(donor,incoming);
        if(!next.Legal || !next.Gil || !other.Legal)return [];
        int mask=0;
        for(int i=0;i<4;i++)if(incoming[i]!=outgoing[i])mask|=1<<i;
        return [new(mask,outgoing.ToArray(),incoming.ToArray(),other.Gil,next.Speed)];
    }

    internal sealed record Candidate(ushort[] Parts,int Speed,int Range,int Repairs,int Changes);
    internal readonly record struct Part(ushort Id,int Rank,int Cost,int Speed,int Range,int Repair);
    // Only speed and range enter the base XP calculation. Evaluate a route
    // once for equivalent stats and eliminate strictly dominated pairs.
    internal static Candidate[] Candidates(int rank,int capacity,int speed,int range,Part[][] slots,ushort[] fitted)
    {
        if(slots.Length!=4)return [];
        var result=new List<Candidate>();
        ushort[] ship=new ushort[4];
        void Search(int index,int room,int s,int r,int repair,int changes){
            if(index==4){
                if(s>0 && r>0 && Normal(ship))result.Add(new(ship.ToArray(),s,r,repair,changes));
                return;
            }
            foreach(var part in slots[index]){
                if(part.Rank>rank || part.Cost>room || part.Id is 0 or >20)continue;
                ship[index]=part.Id;
                Search(index+1,room-part.Cost,s+part.Speed,r+part.Range,repair+part.Repair,
                    changes+(index<fitted.Length && fitted[index]==part.Id?0:1));
            }
        }
        Search(0,capacity,speed,range,0,0);
        var best=new List<Candidate>();
        int reach=0;
        foreach(var c in result.OrderByDescending(c=>c.Speed).ThenByDescending(c=>c.Range)
            .ThenBy(c=>c.Changes).ThenBy(c=>c.Repairs)){
            if(c.Range<=reach)continue;
            reach=c.Range;best.Add(c);
        }
        // Always include the user's existing normal parts for comparison,
        // even if a faster kit matches or exceeds their range.
        foreach(var c in result.Where(c=>c.Changes==0 || c.Parts is [15,4,5,6] or [15,4,5,10]))
            if(!best.Contains(c))best.Add(c);
        return best.ToArray();
    }
    internal sealed record Trial(Candidate Build,(uint Id,long XP,int Fuel)[] Stops,(int Seconds,int Range)[,] Legs);
    internal sealed record Pick(Candidate Build,uint[] Route,long XP,int Seconds)
    {
        internal double Daily=>86400d*XP/Seconds;
    }
    internal static Pick? Best(IEnumerable<Trial> trials)
    {
        Pick? best=null;
        foreach(var t in trials){
            var route=SubmarineVoyagePolicy.FindPlannerRoute(t.Stops,t.Legs,[],t.Build.Range,int.MaxValue,int.MaxValue);
            if(route.Length==0)continue;
            int time=43200,from=0;
            long xp=0;
            foreach(var id in route){
                int to=Array.FindIndex(t.Stops,x=>x.Id==id);
                time+=t.Legs[from,to].Seconds;
                xp+=t.Stops[to].XP;
                from=to;
            }
            if(xp<=0)continue;
            Pick next=new(t.Build,route,xp,time);
            if(best==null || next.Daily>best.Daily || next.Daily==best.Daily &&
                (next.Seconds<best.Seconds || next.Seconds==best.Seconds && next.Build.Changes<best.Build.Changes))best=next;
        }
        return best;
    }
    internal static Pick[] Compare(IEnumerable<Trial> trials)=>trials.GroupBy(t=>P.Code(t.Build.Parts))
        .Select(group=>Best(group)).OfType<Pick>().OrderByDescending(p=>p.Daily).ThenBy(p=>p.Seconds)
        .ThenBy(p=>p.Build.Changes).ThenBy(p=>p.Build.Repairs).ToArray();
}

// Only the two FC keys are editable here. In particular the per-sub
// voyage, one-time refit and registration entries must survive bulk edits.
internal static class FcStrategyBatch
{
    internal enum Mode { Keep, Three, Weekly, Off }
    internal enum Set { Keep, Automatic, Original, Normal, Sssu, Csuu, Csuw }
    internal enum Toggle { Keep, On, Off }
    internal readonly record struct Edit(Mode Strategy,Toggle Best,Toggle Unlock,Toggle Share,Set Parts,int Farmer)
    {
        internal bool ReorderWeekly {get;init;}
        internal Toggle GilPriority {get;init;}
        internal static Edit Automatic=>new(Mode.Weekly,Toggle.On,Toggle.On,Toggle.On,Set.Automatic,0);
    }
    internal sealed record Result(P.Choice? Choice,string Parts,string Reason)
    {
        internal bool? GilPriorityChange {get;init;}
    }
    internal static Result Resolve(P.Choice? current,string level,Edit edit,long now,IReadOnlyList<P.Boat> fleet,bool busy,
        bool prioritizeGil=true)
    {
        Result Skip(string reason)=>new(current,level,reason);
        if(busy)return Skip("Active fleet, exchange or spare loan");
        if(edit==default)return Skip("Choose an action");
        if(edit.Strategy==Mode.Off)return current==null?Skip("Already off"):new(null,level,"");
        var effective=edit.Strategy==Mode.Keep?current:P.SelectStrategy(current,(int)edit.Strategy,now,fleet);
        if(effective is not {} next)return Skip("Off · select a strategy first");
        bool Change(Toggle rule,bool? previous,bool fallback)=>rule==Toggle.Keep?previous??fallback:rule==Toggle.On;
        next=next with{
            BestGil=Change(edit.Best,current?.BestGil,next.BestGil),
            OneUnlocker=Change(edit.Unlock,current?.OneUnlocker,next.OneUnlocker)
        };
        string target=level;
        if(next.Weekly)
        {
            if(edit.ReorderWeekly){
                int pair=P.RankedPair(fleet);
                if(pair==0)return Skip("Refresh all four slots and ranks first");
                next=next with{FirstPair=pair};
            }
            bool share=Change(edit.Share,null,next.ShareParts);
            if(edit.Parts!=Set.Keep)
            {
                if(!share && edit.Parts!=Set.Original)return Skip("Enable part sharing first");
                target=SubmarineLevelKits.Encode(edit.Parts switch{
                    Set.Automatic=>SubmarineLevelKits.ByJob(),
                    Set.Normal=>Array.Empty<ushort>(),
                    Set.Sssu=>new ushort[]{3,4,1,6},
                    Set.Csuu=>SubmarineLevelKits.ReuseBridge(),
                    Set.Csuw=>SubmarineLevelKits.Balanced(),
                    _=>null
                });
            }
            next=next with{ShareParts=share};
        }
        else if(edit.Farmer!=0)
        {
            if(edit.Farmer==1)next=next with{Slot=0,Registration=0};
            else
            {
                var matches=fleet.Where(b=>b.Slot==edit.Farmer-2 && b.Slot<3 && P.Eligible(b)).ToArray();
                if(matches.Length!=1)return Skip("Chosen 3+1 farmer unavailable");
                next=next with{Slot=matches[0].Slot,Registration=matches[0].Registration};
            }
        }
        bool? priority=null;
        if(edit.GilPriority!=Toggle.Keep && next.Weekly && next.ShareParts &&
            SubmarineLevelKits.Automatic(SubmarineLevelKits.Decode(target)) &&
            (edit.GilPriority==Toggle.On)!=prioritizeGil)
            priority=edit.GilPriority==Toggle.On;
        if(next==current && target==level && priority==null)return Skip("No change");
        return new(next,target,""){GilPriorityChange=priority};
    }

    internal static int Apply(IDictionary<string,string> orders,IEnumerable<(string Id,Result Update)> changes)
    {
        int count=0;
        foreach(var (id,update) in changes.DistinctBy(x=>x.Id))
        {
            if(!P.HasCompany(id) || update.Reason!="")continue;
            var key=P.Key(id);
            var partsKey=SubmarineLevelKits.Key(id);
            orders.TryGetValue(key,out var before);
            orders.TryGetValue(partsKey,out var beforeParts);
            bool strategy=P.Decode(before)!=update.Choice;
            bool parts=(beforeParts??"Off")!=update.Parts;
            if(!strategy && !parts)continue;
            if(strategy)orders[key]=update.Choice is {} c?P.Encode(c):"Off";
            if(parts)orders[partsKey]=update.Parts;
            count++;
        }
        return count;
    }
}
