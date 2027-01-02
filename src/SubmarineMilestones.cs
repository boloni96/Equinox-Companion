using A=EquinoxCompanion.SubmarineJobOptimizer;
using B=EquinoxCompanion.SubmarineBuildSearch;
using D=EquinoxCompanion.SubmarineDelivery;
using L=EquinoxCompanion.SubmarineLevelKits;
using P=EquinoxCompanion.SubmarineProgression;
using V=EquinoxCompanion.SubmarineVoyagePolicy;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

internal static partial class SubmarineJobOptimizer
{
    // Only flag a build if every explicitly targeted pool is out of reach.
    // No observations, a T1 drop or an unknown tier is not evidence of a block.
    internal static string TargetWarning(Chart chart,Vessel sub,LootStop[] goals)
    {
        int min=int.MaxValue;
        foreach(var g in goals)
            foreach(int tier in g.Tiers){
                if(tier is not (2 or 3) || g.Limits.Length!=5)return "";
                min=Math.Min(min,g.Limits[tier-2]);
            }
        if(min==int.MaxValue || Stats(chart,sub.Rank,sub.Parts) is not {} kit || kit.Surv>=min)return "";
        return $"Surveillance {kit.Surv}/{min} · this build can sail but cannot find any selected loot.";
    }

    // A projection uses exactly one fitted kit. Reuse the real scoring, rank,
    // distance and survey rules. Bound long-range searches on large maps.
    internal static SubmarineMilestones.Trip? EstimateTrip(Chart chart,Vessel sub,string order,uint[] assigned)
    {
        if(Stats(chart,sub.Rank,sub.Parts) is not {} kit)return null;
        var q=new Request(chart,sub,sub,new([],[],0,false),order==P.Best,order=="Level up + unlock");
        if(order is P.Best or P.OJ){
            var score=Farm(q,[kit]).FirstOrDefault();
            if(score==null)return null;
            var route=chart.Routes.First(r=>r.Pay.Route==score.Route);
            // Daily is gil in this branch. Only sector rewards belong to the rank bar.
            return new(route.Points,score.Seconds,score.Route,0);
        }
        if(P.Leveling(order)){
            var stops=new List<Site>();
            foreach(var map in chart.Sites.GroupBy(s=>s.Map)){
                var port=map.FirstOrDefault(s=>s.XP==0);
                if(port==null)continue;
                stops.Add(port);
                var reachable=map.Where(s=>s.XP>0 && s.Rank<=sub.Rank.Rank)
                    .Select(s=>(Stop:s,Leg:Leg(port,s,kit.Speed))).Where(t=>t.Leg.Distance<=kit.Range).ToArray();
                var priority=reachable.Where(t=>q.Unlock && t.Stop.Goal>0)
                    .OrderByDescending(t=>t.Stop.Goal).ThenByDescending(t=>t.Stop.XP)
                    .ThenBy(t=>t.Leg.Seconds).ThenBy(t=>t.Stop.Id).FirstOrDefault().Stop;
                var shortlist=reachable.OrderByDescending(t=>(double)t.Stop.XP/(43200+t.Leg.Seconds))
                    .Take(10).Select(t=>t.Stop).ToList();
                if(priority!=null && !shortlist.Contains(priority))shortlist.Add(priority);
                stops.AddRange(shortlist);
            }
            var score=Train(q with{Data=chart with{Sites=stops.ToArray()}},[kit]).FirstOrDefault();
            if(score==null)return null;
            return new(score.Route.Split(',').Select(s=>uint.Parse(s)).ToArray(),score.Seconds,order,score.Goal);
        }
        if(assigned.Length is <1 or >5 || assigned.Distinct().Count()!=assigned.Length)return null;
        var points=chart.Sites.ToDictionary(s=>s.Id);
        if(assigned.Any(id=>!points.TryGetValue(id,out var s) || s.XP<=0 || s.Rank>sub.Rank.Rank))return null;
        uint region=points[assigned[0]].Map;
        var start=chart.Sites.FirstOrDefault(s=>s.Map==region && s.XP==0);
        if(start==null || assigned.Any(id=>points[id].Map!=region))return null;
        var rows=assigned.Select(id=>points[id]).Prepend(start).ToArray();
        var best=B.Routes(assigned.Length,(i,j)=>Leg(rows[i],rows[j],kit.Speed)).FirstOrDefault(l=>l.Distance<=kit.Range);
        return best.Seconds>0?new(assigned,best.Seconds,order,0):null;
    }
}

// Independent, read-only workshop simulation. Returns are credited together before
// resolving the fleet's next jobs. Never alter observations or dispatch settings.
internal static class SubmarineMilestones
{
    // Candidates are voyage operators in permission order. The optional manual
    // selection changes only the preview, never the tour or delivery assignment.
    internal static D.Contact? ForecastOperator(string fc,D.Contact[] candidates,D.Contact? viewer,
        string? tour,string? saved,string? selected)
    {
        var eligible=candidates.Where(c=>c.Character.FcId==fc && c.Character.FcMember!=false &&
            ulong.TryParse(c.Character.ContentId,out var id) && id!=0).ToArray();
        D.Contact? Find(string? id)=>string.IsNullOrEmpty(id)?null:eligible.FirstOrDefault(c=>c.Id==id);
        return Find(selected)??Find(viewer?.Id)??Find(tour)??
            D.UpgradeOperator(viewer,fc,eligible,saved)??D.UpgradeOperator(viewer,fc,eligible,null)??
            eligible.FirstOrDefault();
    }

    internal static string ForecastNote(string reason,bool verified)=>
        !reason.StartsWith("Keep equipped",StringComparison.Ordinal)?"Check parts or route":
        !verified?"Check stock · swap uncertain":"No swap projected";

    internal sealed record Trip(uint[] Points,int Seconds,string Label,uint Goal)
    {
        internal V.DiscoveryMove? Discovery {get;init;}
    }
    internal static A.RewardRate[] FleetRewards(Row[] rows)=>rows.SelectMany(r=>r.FirstRewards)
        .GroupBy(r=>r.Item).OrderBy(g=>g.Key).Select(g=>new A.RewardRate(g.Key,g.Sum(r=>r.PerDay))).ToArray();
    internal sealed record Entry(P.Boat Boat,ushort[] Parts,long Return,uint[] Route,long? Experience,
        uint[] Saved,int FixedAt=0)
    {
        internal A.LootStop[]? Loot {get;init;}
    }
    internal sealed record Holder(string Name,int[] Available);
    internal sealed record Transfer(string Name,ushort[] Needed,ushort[] Parts,string Reason);
    internal sealed record Input(long Now,B.Level[] Levels,long[] Needed,A.Chart Chart,int[] Open,byte Milestone,
        P.Choice? Strategy,ushort[]? Preference,Entry[] Crew,A.Stock? Stock)
    {
        internal bool PrioritizeGil {get;init;}
        internal Holder[] Holders {get;init;}=[];
    }
    internal sealed record Fit(long When,bool Next,int Partner,ushort[] Before,ushort[] After,VoyageFit[] Moves,
        ushort[] Taken,Dictionary<ushort,ushort>? Spares,A.Score Original,A.Score Selected,bool Gil);
    internal sealed class Row(Entry initial)
    {
        internal readonly Entry Initial=initial;
        internal readonly List<Fit> Fits=[];
        internal long? To77,ToCap;
        internal int Trips,Leveling,Unlocking,Farming,Other,Discoveries;
        internal long Waiting,Incoming;
        internal string Problem="",Reason="";
        internal string LootWarning="";
        internal uint[] MissingSectors=[],DiscoverySteps=[];
        internal bool CustomFit,SavedTraining;
        internal bool SavedFit=>CustomFit || SavedTraining;
        internal Transfer? Alternative;
        internal Trip? First;
        internal A.RewardRate[] FirstRewards=[];
        internal ushort[] FirstParts=[];
        internal long FirstDeparture;
        internal int FirstWaitFor=-1;
        internal long FirstXP;
        internal bool UnknownReturn;
    }

    // The rank preview stops at cap. An income run continues through a fixed
    // horizon, including max-rank vessels. Record each collection once, before
    // EXP, refits or waiting for another vessel can change the next dispatch.
    internal sealed record Landing(int Index,long At,Trip Voyage,ushort[] Parts,int Rank,int NextRank);
    internal sealed record Schedule(long Until,long[] Delay,Action<Landing> Collected);
    private sealed class Ship(Entry e,long now,int index,long delay)
    {
        internal readonly Row Result=new(e);
        internal P.Boat Boat=e.Boat;
        internal ushort[] Parts=e.Parts;
        internal long XP=e.Experience??0;
        internal readonly int Index=index;
        internal readonly long Delay=delay;
        internal uint[] Last=e.Route;
        internal long Time=e.Return>0?Math.Max(now,e.Return+delay):now;
        internal Trip? Sailing=e.Return>0?new(e.Route,0,"",0):null;
        internal long Checked=-1;
        internal void Stop(string reason){Result.Problem=reason;Time=long.MaxValue;}
        internal A.Vessel Vessel(B.Level[] levels)=>new(Boat.Slot,levels[Boat.Rank],Parts,
            Result.Initial.FixedAt>0 && Boat.Rank>=Result.Initial.FixedAt);
    }

    // An exclusive preview horizon limits diagnostic work without switching
    // to income rules (relaunch at the cap and extra midweek fit checks).
    internal static Row[] Project(Input data,CancellationToken token=default,Schedule? schedule=null,long? previewUntil=null)
    {
        var cap=data.Levels.Length-1;
        var ships=data.Crew.Select((e,i)=>new Ship(e,data.Now,i,schedule?.Delay[i]??0)).ToArray();
        var known=data.Open.ToHashSet();
        var all=data.Chart.Sites.ToDictionary(s=>s.Id);
        bool Open(byte id)=>known.Contains(id);
        int Required(uint id)=>all.TryGetValue(id,out var site)?site.Rank:int.MaxValue;
        byte milestone=data.Milestone;
        var strategy=data.Strategy;
        var stock=data.Stock;
        bool custom=schedule==null && strategy==null && stock!=null && data.Crew.Any(e=>e.Loot!=null);
        // A saved EXP order may use leftovers only in a fleet with a saved
        // reward job. Keep independent training out of weekly and income runs.
        bool training=custom && stock is {Loose:true} &&
            data.Crew.Any(e=>P.Enabled(e.Boat) && e.Loot!=null) &&
            data.Crew.Any(e=>P.Leveling(e.Boat.Mode) && e.FixedAt==0 && e.Boat.Rank<cap);
        var holders=data.Holders.Select(h=>h with{Available=h.Available.ToArray()}).ToArray();
        long firstWeek=strategy?.WeekIndex(data.Now)??0;
        long fitThrough=firstWeek+1;
        bool slots=ships.All(s=>s.Boat.Slot is >=0 and <=3 && s.Boat.Registration!=0) &&
            ships.Select(s=>s.Boat.Slot).Distinct().Count()==ships.Length;
        bool Enabled(Ship s)=>P.Enabled(s.Boat) && s.Boat.Rank>0 && s.Boat.Rank<=cap && X.Valid(s.Parts);
        Ship At(int slot)=>ships.First(s=>s.Boat.Slot==slot);
        long Reward(uint[] points)=>points.Length is >=1 and <=5 && points.Distinct().Count()==points.Length &&
            points.All(id=>all.TryGetValue(id,out var site) && site.XP>0)?points.Sum(id=>all[id].XP):0;
        var routes=new Dictionary<(int Rank,string Parts,string Mode,string Saved),Trip?>();
        var charts=new Dictionary<int,A.Chart>();
        void Unlock(uint id){
            if(!known.Add((int)id))return;
            charts.Clear();routes.Clear();
        }
        A.Chart Chart(int seeking){
            if(charts.TryGetValue(seeking,out var c))return c;
            uint rank=(uint)seeking;
            var stop=seeking>0?V.SlotProgressStop(milestone,rank,Open,Required):0;
            A.Site ForJob(A.Site s){
                if(seeking==0 || s.XP==0)return s;
                var children=V.CurrentUnlockTargets(s.Id,rank,Open,Required).ToArray();
                return s with{Goal=s.Id==stop?3:children.Any(id=>all[id].Map!=s.Map)?2:children.Length>0?1:0};
            }
            return charts[seeking]=data.Chart with{Sites=data.Chart.Sites
                .Where(s=>s.XP==0 || known.Contains((int)s.Id)).Select(ForJob).ToArray()};
        }
        Trip? Select(Ship s,string mode){
            var entry=s.Result.Initial;
            var saved=mode=="Redeploy"?s.Last:entry.Saved;
            var key=(s.Boat.Rank,P.Code(s.Parts),mode,string.Join(",",saved));
            if(!routes.TryGetValue(key,out var trip))
                routes[key]=trip=A.EstimateTrip(Chart(mode=="Level up + unlock"?s.Boat.Rank:0),
                    s.Vessel(data.Levels),mode,saved);
            return trip;
        }
        void Arrive(Ship s,long when){
            var row=s.Result;
            var inbound=s.Sailing;
            int departed=s.Boat.Rank;
            if(inbound is {} voyage){
                s.Sailing=null;
                if(schedule!=null)s.Last=voyage.Points;
                long xp=Reward(voyage.Points);
                if(voyage.Seconds==0){row.Incoming=xp;row.UnknownReturn=xp==0;}
                if(xp>0){
                    row.Trips++;
                    s.XP+=xp;
                    if(voyage.Discovery is {} step && voyage.Goal==step.Stop){
                        // Timers assume one success. Multiple simultaneous trips to
                        // the same parent do not prove a second sector was found.
                        if(!known.Contains((int)step.Child)){Unlock(step.Child);row.Discoveries++;}
                    }else if(voyage.Goal!=0){
                        // One discovery per successful targeted voyage is an assumption,
                        // never a new unlock in the actual fleet record.
                        uint child=V.CurrentUnlockTargets(voyage.Goal,(uint)s.Boat.Rank,Open,Required)
                            .OrderByDescending(id=>all[id].Map!=all[voyage.Goal].Map).FirstOrDefault();
                        if(child!=0){Unlock(child);row.Discoveries++;}
                        if(voyage.Goal==milestone){milestone=0;charts.Clear();routes.Clear();}
                    }
                }
            }
            while(s.Boat.Rank<cap){
                long cost=data.Needed[s.Boat.Rank];
                if(cost<=0){s.Stop("Missing rank EXP data");return;}
                if(s.XP<cost)break;
                s.XP-=cost;
                s.Boat=s.Boat with{Rank=s.Boat.Rank+1};
                if(s.Boat.Rank==P.Start)row.To77=when;
                // A formerly unusable part may be on hand long before this
                // submarine can equip it. Revisit both shifts at that rank.
                if(schedule!=null && strategy is {Weekly:true} choice && stock!=null &&
                    (s.Boat.Rank==P.Start || s.Boat.Rank==cap ||
                    data.Chart.Parts.Any(p=>p.Id>0 && p.Rank==s.Boat.Rank && stock.Free(p.Id)>0))){
                    fitThrough=choice.WeekIndex(when)+1;
                    s.Checked=-1;
                }
            }
            if(inbound!=null && schedule!=null)
                schedule.Collected(new(s.Index,when,inbound,s.Parts,departed,s.Boat.Rank));
            if(s.Boat.Rank>=cap)row.ToCap??=when;
            if(!P.Enabled(s.Boat))s.Stop("Voyages off");
            else if(!X.Valid(s.Parts))s.Stop("Check fitted parts in the workshop");
        }
        foreach(var s in ships){
            if(schedule!=null){
                if(!P.Enabled(s.Boat)){s.Stop("Voyages off");continue;}
                if(s.Boat.Rank<1 || s.Boat.Rank>cap || data.Levels[s.Boat.Rank].Rank!=s.Boat.Rank){
                    s.Stop("Rank unknown");continue;
                }
                if(s.Result.Initial.Return<0){s.Stop("Return unknown");continue;}
            }
            if(s.Boat.Rank>=P.Start)s.Result.To77=data.Now;
            if(s.Boat.Rank>=cap){
                s.Result.ToCap=data.Now;
                if(s.Boat.Rank>cap || s.Result.Initial.Return<0)s.Time=long.MaxValue;
            }
            else if(s.Boat.Rank<1 || data.Levels[s.Boat.Rank].Rank!=s.Boat.Rank)s.Stop("Rank unknown");
            else if(s.Result.Initial.Return<0)s.Stop("Return unknown");
        }
        void Qualify(){
            foreach(var s in ships.Where(Enabled))
                s.Boat=s.Boat with{Fit=s.Boat.Rank>=P.Start && Select(s,P.OJ)!=null};
        }
        P.Boat[] Fleet()=>ships.Select(s=>s.Boat).ToArray();
        long horizon=schedule!=null?schedule.Until-1:previewUntil is {} end?end-1:data.Now+5L*365*86400;
        A.Request? SavedRequest(Ship s,A.Stock inventory,bool reserve=false)
        {
            var entry=s.Result.Initial;
            if(!Enabled(s) || entry.FixedAt!=0 ||
                !reserve && (s.Checked>=0 || s.Result.First!=null || s.Time>horizon))return null;
            var vessel=s.Vessel(data.Levels);
            if(reserve){
                // A deployment beyond the preview horizon, or one already
                // launched in this simulation, still owns its next reward fit.
                if(entry.Return<0 || vessel.Rank.Rank!=s.Boat.Rank)return null;
                if(s.Boat.Mode is P.Best or P.OJ){
                    var chart=Chart(0);
                    if(!chart.Routes.Any(r=>r.Pay.Route=="OJ" && r.Limits.Length==5 &&
                        r.Points.Length is >=1 and <=5 && r.Points.All(id=>known.Contains((int)id) &&
                            all.TryGetValue(id,out var site) && site.Rank<=s.Boat.Rank)))return null;
                    return new(chart,vessel,vessel,inventory,s.Boat.Mode==P.Best,false){SoloOrder=s.Boat.Mode};
                }
                if(entry.Loot==null || entry.Loot.Any(g=>g.Limits.Length!=5 ||
                    g.Tiers.Any(t=>t is <1 or >3)))return null;
            }
            if(entry.Loot is not {} goals){
                if(!P.Leveling(s.Boat.Mode))return null;
                bool seek=s.Boat.Mode=="Level up + unlock";
                return new(Chart(seek?s.Boat.Rank:0),vessel,vessel,inventory,false,seek){SoloOrder=s.Boat.Mode};
            }
            var stops=entry.Saved;
            if(stops.Length!=goals.Length || Reward(stops)==0 ||
                stops.Any(id=>!known.Contains((int)id) || all[id].Rank>s.Boat.Rank))return null;
            uint map=all[stops[0]].Map;
            var port=data.Chart.Sites.FirstOrDefault(p=>p.XP==0 && p.Map==map);
            if(port==null || stops.Any(id=>all[id].Map!=map))return null;
            var sites=stops.Select(id=>all[id]).Prepend(port).ToArray();
            return new(new(data.Chart.Parts,sites,[]),vessel,vessel,inventory,false,false)
                {SoloOrder=s.Boat.Mode,Custom=goals};
        }
        void SavedFits(long when)
        {
            // Resolve each first departure in time order. A boat waiting for a
            // partner goes first when both are home. Never credit its EXP twice.
            foreach(var s in ships.Where(s=>s.Time==when && s.Result.Initial.Loot!=null && s.Result.First==null)
                .OrderByDescending(s=>s.Result.FirstWaitFor>=0).ThenBy(s=>s.Boat.Slot)){
                token.ThrowIfCancellationRequested();
                if(stock==null || SavedRequest(s,stock) is not {} request)continue;
                var row=s.Result;
                var peers=ships.Where(p=>p!=s && p.Result.FirstWaitFor<0 &&
                    (row.FirstWaitFor<0 || p.Time==when) &&
                    !ships.Any(w=>w!=s && w.Result.First==null && w.Result.FirstWaitFor==p.Boat.Slot))
                    .Select(p=>SavedRequest(p,stock)).OfType<A.Request>().ToArray();
                int home=ships.Where(p=>p.Time==when).Aggregate(0,(mask,p)=>mask|(1<<p.Boat.Slot));
                var (result,wait)=A.SavedDeparture(request,peers,home);
                if(wait>=0 && At(wait).Time>when){
                    row.FirstWaitFor=wait;
                    row.Waiting+=At(wait).Time-when;
                    s.Time=At(wait).Time;
                    continue;
                }
                s.Checked=0;
                row.CustomFit=true;
                row.Reason=result.Note;
                row.Alternative=CompareHolders(request,result,holders,token);
                if(result.Pick is not {} change)continue;
                if(!Apply(stock,change,change.Moves,out var updated,out var take,saved:true)){
                    row.CustomFit=false;row.Reason="Recheck stock before fitting.";continue;
                }
                stock=updated;
                int other=result.PartnerSlot;
                void FitSaved(Ship target,int partner,A.Score before,A.Score after){
                    target.Checked=0;
                    target.Result.CustomFit=true;
                    if(after.Parts.SequenceEqual(target.Parts))return;
                    target.Result.Fits.Add(new(when,false,partner,target.Parts,after.Parts,change.Moves,take,
                        change.Replacements,before,after,false));
                    target.Parts=after.Parts;
                }
                FitSaved(s,other,change.BeforeLevel,change.Level);
                if(other>=0){
                    var donor=At(other);
                    FitSaved(donor,s.Boat.Slot,change.BeforeGil,change.Gil);
                    if(peers.FirstOrDefault(p=>p.Level.Slot==other) is {Custom:not null} partner){
                        var fitted=donor.Vessel(data.Levels);
                        var preview=partner with{Level=fitted,Gil=fitted,Items=stock};
                        donor.Result.Alternative=CompareHolders(preview,new(change.Gil,change.Gil,null,""),holders,token);
                    }
                }
            }
        }
        // Saved reward exchanges get first use of arrivals and of the stock
        // ledger. An EXP boat can only take an independent fit after reserving
        // remaining reward jobs, including donors and boats still at sea.
        bool PendingTraining(Ship s)=>training && s.Checked<0 && s.Result.First==null &&
            s.Result.Initial.FixedAt==0 && s.Boat.Rank<cap && P.Leveling(s.Boat.Mode);
        void SavedTrainingFits(long when)
        {
            if(stock==null)return;
            foreach(var s in ships.Where(s=>s.Time==when && PendingTraining(s)).OrderBy(s=>s.Boat.Slot)){
                token.ThrowIfCancellationRequested();
                if(SavedRequest(s,stock) is not {} request ||
                    ships.Any(w=>w.Result.First==null && w.Result.FirstWaitFor==s.Boat.Slot))continue;
                var row=s.Result;
                s.Checked=0;
                row.SavedTraining=true;
                var peers=new List<A.Request>();
                bool complete=true;
                foreach(var other in ships){
                    if(other==s || !P.Enabled(other.Boat))continue;
                    bool customJob=other.Result.Initial.Loot!=null ||
                        other.Boat.Mode.StartsWith("Plan · ",StringComparison.Ordinal);
                    bool gilJob=other.Boat.Rank>=P.Start && (other.Boat.Mode is P.Best or P.OJ);
                    if(!customJob && !gilJob)continue;
                    if(SavedRequest(other,stock,reserve:true) is not {} peer){complete=false;break;}
                    peers.Add(peer);
                }
                if(!complete || !peers.Any(p=>p.Custom!=null)){
                    row.Reason="Keep fitted parts · verify saved reward routes and pinned builds.";
                    continue;
                }
                int home=ships.Where(p=>p.Time==when).Aggregate(0,(mask,p)=>mask|(1<<p.Boat.Slot));
                // Replacement spares must still be compatible across the FC.
                if(stock.LocalSpares!=0)
                    request=request with{Fleet=ships.Where(Enabled).Select(p=>p.Vessel(data.Levels)).ToArray()};
                var (result,wait)=A.SavedDeparture(request,peers.ToArray(),home);
                row.Reason=result.Note;
                if(result.Pick is not {} change)continue;
                if(wait>=0 || result.PartnerSlot>=0 || change.Linked || change.Moves.Any(m=>m.Slot!=s.Boat.Slot) ||
                    !Apply(stock,change,change.Moves,out var updated,out var take,saved:true)){
                    row.Reason="Keep fitted parts · recheck independent EXP stock.";
                    continue;
                }
                stock=updated;
                row.Fits.Add(new(when,false,-1,s.Parts,change.Level.Parts,change.Moves,take,
                    change.Replacements,change.BeforeLevel,change.Level,false));
                s.Parts=change.Level.Parts;
            }
        }
        for(int cycle=0;cycle<16000 && ships.Length>0;cycle++){
            token.ThrowIfCancellationRequested();
            long when=ships.Min(s=>s.Time);
            if(when>horizon)break;
            foreach(var s in ships.Where(s=>s.Time==when))Arrive(s,when);
            if(!ships.Any(s=>s.Time==when))continue;
            Qualify();
            var fleet=Fleet();
            if(slots && strategy is {Weekly:true} settings){
                settings=L.Anchor(settings,fleet,cap,data.Preference,i=>At(i).Parts,when);
                strategy=settings;
                long week=settings.WeekIndex(when);
                // Preview both shifts when fittings become available. Later
                // weeks still resolve the role and route on every departure.
                if(stock!=null && week<=fitThrough && L.Automatic(data.Preference) &&
                    ships.All(s=>Enabled(s) || !P.Enabled(s.Boat)) &&
                    (stock.Loose?P.FittingShift(fleet,settings,cap,when,data.PrioritizeGil,
                        slot=>At(slot).Parts,slot=>At(slot).Time):P.PartShift(fleet,settings,cap,when)) is {} shift){
                    int leader=ships.Where(s=>(shift.Mask&(1<<s.Boat.Slot))==0)
                        .OrderByDescending(s=>s.Boat.Rank).ThenBy(s=>s.Boat.Slot).FirstOrDefault()?.Boat.Slot??-1;
                    foreach(var (g,l) in shift.Pairs){
                        var a=At(g);var b=At(l);
                        bool homeA=a.Time==when && a.Checked!=week,homeB=b.Time==when && b.Checked!=week;
                        if(!homeA && !homeB)continue;
                        token.ThrowIfCancellationRequested();
                        var solo=shift.SoloOrders?.GetValueOrDefault(g);
                        bool seek=solo!=null?solo=="Level up + unlock":settings.OneUnlocker?l==leader:b.Boat.Mode=="Level up + unlock";
                        var request=new A.Request(Chart(seek?b.Boat.Rank:0),a.Vessel(data.Levels),b.Vessel(data.Levels),
                            stock,solo==null || P.Leveling(solo)?settings.BestGil:solo==P.Best,seek){
                            Home=(homeA?1<<g:0)|(homeB?1<<l:0),SoloOrder=solo,
                            GilPriority=data.PrioritizeGil?shift.Mask:0,GilPairs=shift.Pairs,ProtectStarterKits=data.PrioritizeGil,
                            Fleet=ships.Where(Enabled).Select(s=>s.Vessel(data.Levels)).ToArray()};
                        var result=A.Live(request);
                        var change=result.Pick;
                        if(change is {Linked:true} && !(homeA && homeB)){
                            var early=homeA?a:b;
                            var late=homeA?b:a;
                            if(late.Time>when && late.Time<=horizon && late.Checked!=week){
                                long until=Math.Min(late.Time,settings.WeeklyFrom+(week+1)*P.Week);
                                if(early.Result.First==null && until==late.Time)early.Result.FirstWaitFor=late.Boat.Slot;
                                early.Result.Waiting+=until-when;
                                early.Time=until;
                                continue;
                            }
                            change=null;
                        }
                        if(homeA)a.Checked=week;
                        if(homeB)b.Checked=week;
                        if(change==null){
                            if(week==firstWeek){
                                if(homeA)a.Result.Reason=result.Note;
                                if(homeB)b.Result.Reason=result.Note;
                            }
                            continue;
                        }
                        var moves=change.Moves.Where(m=>(request.Home&(1<<m.Slot))!=0).ToArray();
                        if(moves.Length==0)continue;
                        if(!Apply(stock,change,moves,out var updated,out var take))continue;
                        stock=updated;
                        void FitShip(Ship s,bool gil,int other){
                            var after=gil?change.Gil:change.Level;
                            if(after.Parts.SequenceEqual(s.Parts))return;
                            s.Result.Fits.Add(new(when,week!=firstWeek,change.Linked?other:-1,s.Parts,after.Parts,
                                moves,take,change.Replacements,gil?change.BeforeGil:change.BeforeLevel,after,gil));
                            s.Parts=after.Parts;
                        }
                        if(homeA)FitShip(a,solo==null || request.SoloGil,l);
                        if(homeB && g!=l)FitShip(b,false,g);
                    }
                    Qualify();
                }
            }
            if(custom && slots){
                SavedFits(when);
                if(training)SavedTrainingFits(when);
                custom=ships.Any(s=>s.Time>when && s.Time<=horizon && s.Checked<0 &&
                    s.Result.First==null && (s.Result.Initial.Loot!=null || PendingTraining(s)));
            }
            var rotation=P.PlanFleet(Fleet(),strategy,cap,when);
            foreach(var s in ships.Where(s=>s.Time==when)){
                var row=s.Result;
                bool atCap=schedule==null && s.Boat.Rank>=cap;
                string mode=rotation.Order(s.Boat);
                bool named=mode.StartsWith("Plan · ",StringComparison.Ordinal);
                if(atCap && (row.First!=null || strategy is not {Weekly:true} && !row.CustomFit && !named)){s.Time=long.MaxValue;continue;}
                var trip=Select(s,mode);
                if(trip==null && named){
                    var rank=s.Boat.Rank;
                    var vessel=s.Vessel(data.Levels);
                    (uint Map,int Rank) Info(uint id)=>all.TryGetValue(id,out var point) && point.XP>0?
                        (point.Map,point.Rank):(0u,0);
                    Trip? Visit(uint stop)=>A.EstimateTrip(Chart(0),vessel,"Unlock",[stop]);
                    var step=V.NextDiscovery(row.Initial.Saved,rank,Open,Info,id=>Visit(id)!=null);
                    if(step!=null){
                        var attempt=step.NeedRank>rank?Select(s,"Level up"):Visit(step.Stop);
                        if(attempt!=null){
                            trip=attempt with{Discovery=step,Goal=step.NeedRank>rank?0:step.Stop};
                            if(row.First==null){
                                row.MissingSectors=row.Initial.Saved.Where(id=>!known.Contains((int)id)).ToArray();
                                row.DiscoverySteps=[step.Stop];
                            }
                        }
                    }
                }
                if(trip==null || trip.Seconds<=0 || Reward(trip.Points)==0){
                    if(named){
                        var saved=row.Initial.Saved;
                        if(saved.Length is <1 or >5 || saved.Distinct().Count()!=saved.Length ||
                            saved.Any(id=>id is 0 or >255 || !all.TryGetValue(id,out var site) || site.XP<=0) ||
                            saved.Select(id=>all[id].Map).Distinct().Count()!=1){
                            s.Stop("Check the saved plan. Choose one to five different stops on the same map.");
                            continue;
                        }
                        var missing=saved.Where(id=>!known.Contains((int)id)).ToArray();
                        if(missing.Length>0){
                            if(row.First==null){
                                row.MissingSectors=missing;
                                row.DiscoverySteps=V.DiscoverySteps(missing,Open);
                            }
                            s.Stop("No reachable unlock step. Check the FC voyage map, rank and range.");
                            continue;
                        }
                        int required=saved.Max(Required);
                        s.Stop(required>s.Boat.Rank?$"Rank {s.Boat.Rank}/{required} required for "+mode:
                            "Check the fitted parts and range for "+mode);
                        continue;
                    }
                    s.Stop("No reachable route recorded for "+mode);
                    continue;
                }
                if(row.First==null){
                    row.First=trip;row.FirstXP=Reward(trip.Points);
                    row.FirstParts=s.Parts.ToArray();row.FirstDeparture=when;
                    if(row.Initial.Loot is {} goals && trip.Label==row.Initial.Boat.Mode){
                        row.FirstRewards=A.LaunchRewards(data.Chart,s.Vessel(data.Levels),goals,trip.Seconds);
                        row.LootWarning=A.TargetWarning(data.Chart,s.Vessel(data.Levels),goals);
                    }
                }
                if(atCap){s.Time=long.MaxValue;continue;}
                if(mode=="Level up + unlock" || trip.Discovery!=null && trip.Goal!=0)row.Unlocking++;
                else if(P.Leveling(mode) || trip.Discovery!=null)row.Leveling++;
                else if(mode is P.OJ or P.Best)row.Farming++;
                else row.Other++;
                s.Sailing=trip;
                s.Time=when+trip.Seconds+s.Delay;
            }
        }
        foreach(var s in ships.Where(s=>s.Time!=long.MaxValue)){
            if(schedule==null && previewUntil==null)s.Stop("Beyond the five-year estimate");
            else if(s.Time<=horizon)s.Stop("Simulation limit reached");
        }
        return ships.Select(s=>s.Result).ToArray();
    }

    // A handoff is only a suggestion. Test one member at a time, allow for the
    // operator's free slots and consume each suggested copy at most once in the
    // advisory ledger. The real forecast never gains access to another bag.
    private static Transfer? CompareHolders(A.Request request,A.Result best,Holder[] holders,CancellationToken token)
    {
        var stock=request.Items;
        if(stock.Room<=0)return null;
        Holder? source=null;
        Transfer? suggestion=null;
        foreach(var other in holders){
            token.ThrowIfCancellationRequested();
            if(!other.Available.Any(n=>n>0))continue;
            var extra=stock.Chest.ToArray();
            for(int i=1;i<extra.Length;i++)extra[i]+=other.Available[i];
            var candidate=A.Live(request with{Items=stock with{Chest=extra}});
            if(candidate.Pick is not {} change || !A.BetterCustom(request,candidate,best))continue;
            var needed=change.Withdraw.Where(id=>stock.Chest[id]==0 && other.Available[id]>0).ToArray();
            if(needed.Length==0)continue;
            source=other;best=candidate;
            suggestion=new(other.Name,needed,change.Level.Parts,change.Level.Route);
        }
        if(source!=null && suggestion!=null)
            foreach(var id in suggestion.Needed)source.Available[id]--;
        return suggestion;
    }

    // Reserve net quantities once per fleet. A borrowed placeholder is returned.
    // The previous equipment is available to later jobs only after its removal.
    internal static bool Apply(A.Stock stock,A.Change change,VoyageFit[] moves,out A.Stock updated,out ushort[] take,
        bool saved=false)
    {
        updated=stock;take=[];
        var bags=stock.Bags.ToArray();
        var chest=stock.Chest.ToArray();
        var owed=stock.Owed?.ToArray()??new int[41];
        uint local=stock.LocalSpares;
        foreach(var m in moves){bags[m.From]++;bags[m.To]--;}
        var needed=new List<ushort>();
        // A saved plan can insist on taking a second copy when the same part
        // in bags is a protected local spare. Honor that pickup explicitly.
        if(saved)foreach(var id in change.Withdraw){
            if(chest[id]<=0 || needed.Count>=stock.Room)return false;
            chest[id]--;bags[id]++;needed.Add(id);
        }
        for(ushort id=1;id<=40;id++){
            while(bags[id]<0){
                if(chest[id]<=0 || needed.Count>=stock.Room)return false;
                chest[id]--;bags[id]++;needed.Add(id);
            }
            int pay=Math.Min(owed[id],bags[id]);
            owed[id]-=pay;bags[id]-=pay;
        }
        if(change.Replacements!=null)foreach(var (prior,replacement) in change.Replacements)
            local=(local&~SubmarineJobSpares.Flag(prior))|SubmarineJobSpares.Flag(replacement);
        take=needed.ToArray();
        var offers=stock.Spares?.Select((priority,id)=>chest[id]>0?priority:0).ToArray();
        updated=stock with{Bags=bags,Chest=chest,Owed=owed,LocalSpares=local,Room=stock.Room-take.Length,Spares=offers};
        return true;
    }
}
