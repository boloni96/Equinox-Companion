using B=EquinoxCompanion.SubmarineBuildSearch;
using P=EquinoxCompanion.SubmarineProgression;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

internal static partial class SubmarineJobOptimizer
{
    internal sealed record LootStop(int[] Limits,int[] Tiers)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        internal RewardModel[] Rewards {get;init;}=[];
        internal bool Comparable {get;init;}
    }
    internal static int MinimumTier(int mask)=>mask is <1 or >7?0:(mask&1)!=0?1:(mask&2)!=0?2:3;

    // Keep the selected drops reachable. Among those builds, maximize
    // the sum of estimated target units per day. Use the original gates
    // for unmarked routes, missing evidence and ties.
    private static (int Targets,double Daily,int Hauls,int Stops,int Normal,int Bonus) LootQuality(Kit k,LootStop[] goals,int seconds)
    {
        int targets=0,hauls=0,stops=0,normal=0,bonus=0;
        foreach(var goal in goals){
            var bp=goal.Limits;
            int tier=k.Surv>=bp[1]?3:k.Surv>=bp[0]?2:1;
            int yieldGates=(k.Retrieval>=bp[2]?1:0)+(k.Favor>=bp[4]?1:0);
            int eligible=0;
            foreach(int need in goal.Tiers)if(tier>=need)eligible++;
            targets+=eligible;
            hauls+=eligible*yieldGates;
            if(tier>=2){
                stops++;
                normal+=yieldGates;
                // Do not trade hours for an unrelated T3 pool. Selected
                // T3 rewards are already counted in the first priority.
            }
            if((tier>=2 || eligible>0) && k.Retrieval>=bp[3])bonus++;
        }
        return (targets,RateForBuild(k,goals,seconds),hauls,stops,normal,bonus);
    }

    private static Result CustomVoyage(Request q,LootStop[] goals)
    {
        var boat=q.Level;
        var sites=q.Data.Sites;
        var empty=new Score(boat.Parts,q.SoloOrder??"",0,0);
        if(q.SoloOrder==null || boat.Slot!=q.Gil.Slot || boat.Slot is <0 or >3 || !X.Valid(boat.Parts) ||
            goals.Length is <1 or >5 || sites.Length!=goals.Length+1 || sites[0].XP!=0 ||
            sites.Any(s=>s.Map!=sites[0].Map || s.Rank>boat.Rank.Rank) ||
            sites.Select(s=>s.Id).Distinct().Count()!=sites.Length ||
            goals.Any(g=>g.Limits.Length!=5 || g.Tiers.Any(t=>t is <1 or >3)))
            return new(empty,empty,null,"Check route, rank and loot data.");

        // Never repurpose a promised part or the last local swap spare. A
        // chest copy cannot bypass a commitment that is still short in bags.
        var available=CustomStock(q);
        var bags=available.Items.Bags;
        var stock=q.Items;
        var choices=CustomChoices(available,boat,goals);
        int explicitCount=goals.Sum(g=>g.Tiers.Length);
        var current=choices.Find(c=>c.Fits==0);
        if(choices.Count==0)return new(empty,empty,null,"No available build can reach all saved stops.");
        var before=current.Kit==null?empty:CustomScore(current.Kit,current.Route,goals);
        foreach(var c in choices.OrderByDescending(c=>c.Quality).ThenBy(c=>c.Route.Seconds)
            .ThenBy(c=>c.Take).ThenBy(c=>c.Fits)){
            if(c.Take>stock.Room)continue;
            if(current.Kit!=null && current.Quality.Daily>0 && c.Quality.Targets==current.Quality.Targets &&
                c.Quality.Daily<current.Quality.Daily*1.01)break;
            if(current.Kit!=null && c.Quality==current.Quality &&
                (c.Route.Seconds*101L>=current.Route.Seconds*100L ||
                 (explicitCount>0?c.Quality.Targets==0:c.Quality.Stops==0)))break;
            var moves=X.RefitMoves(boat.Slot,boat.Parts,c.Kit.Parts,p=>Stats(q.Data,boat.Rank,p)!=null);
            if(moves.Length==0)continue;
            var take=moves.Where(m=>bags[m.To]==0).Select(m=>m.To).ToArray();
            var after=CustomScore(c.Kit,c.Route,goals);
            return new(before,before,new(before,before,after,after,moves,take,false),after.Route);
        }
        return new(before,before,null,"Keeping fitted parts · "+before.Route);
    }

    private static Request CustomStock(Request q)
    {
        var stock=q.Items;
        var bags=stock.Bags.ToArray();
        var chest=stock.Chest.ToArray();
        for(ushort id=1;id<=40;id++){
            if((stock.Owed?[id]??0)>0){bags[id]=chest[id]=0;continue;}
            if((stock.LocalSpares&SubmarineJobSpares.Flag(id))==0)continue;
            if(bags[id]>0)bags[id]--;
            else chest[id]=0; // the first pickup would be reserved on arrival
        }
        return q with{Items=stock with{Bags=bags,Chest=chest,Spares=null,LocalSpares=0}};
    }

    private static List<(Kit Kit,B.Leg Route,(int Targets,double Daily,int Hauls,int Stops,int Normal,int Bonus) Quality,int Take,int Fits)>
        CustomChoices(Request available,Vessel other,LootStop[] goals)
    {
        var boat=available.Level;
        var sites=available.Data.Sites;
        var bags=available.Items.Bags;
        var options=new Dictionary<int,B.Leg[]>();
        var choices=new List<(Kit Kit,B.Leg Route,(int Targets,double Daily,int Hauls,int Stops,int Normal,int Bonus) Quality,int Take,int Fits)>();
        foreach(var kit in Kits(available,boat,other)){
            if(!options.TryGetValue(kit.Speed,out var routes))
                options[kit.Speed]=routes=B.Routes(goals.Length,(i,j)=>Leg(sites[i],sites[j],kit.Speed));
            foreach(var route in routes){
                if(route.Distance>kit.Range)continue;
                int take=0,fits=0;
                for(int i=0;i<4;i++){
                    if(kit.Parts[i]==boat.Parts[i])continue;
                    fits++;
                    if(bags[kit.Parts[i]]==0)take++;
                }
                choices.Add((kit,route,LootQuality(kit,goals,route.Seconds),take,fits));
                break;
            }
        }
        return choices;
    }

    private static Score CustomScore(Kit kit,B.Leg leg,LootStop[] goals)
    {
        int count=goals.Sum(g=>g.Tiers.Length);
        var quality=LootQuality(kit,goals,leg.Seconds);
        string label=count>0?$"target pools {quality.Targets}/{count}":$"T2 stops {quality.Stops}/{goals.Length}";
        if(quality.Daily>0)label+=$" · ~{quality.Daily:N2} target items/day";
        return new(kit.Parts,$"{label} · Surv {kit.Surv} · Retr {kit.Retrieval} · Favor {kit.Favor} · range {leg.Distance}/{kit.Range}",0,leg.Seconds);
    }

    internal static bool BetterCustom(Request q,Result candidate,Result baseline)=>
        BetterLoot(q,candidate.Pick?.Level??candidate.Level,baseline.Pick?.Level??baseline.Level);

    private static bool BetterLoot(Request q,Score next,Score current)
    {
        if(q.Custom is not {} goals || next.Seconds<=0 || Stats(q.Data,q.Level.Rank,next.Parts) is not {} kit)return false;
        if(current.Seconds<=0 || Stats(q.Data,q.Level.Rank,current.Parts) is not {} fitted)return true;
        var quality=LootQuality(kit,goals,next.Seconds);
        var old=LootQuality(fitted,goals,current.Seconds);
        if(old.Daily>0 && quality.Targets==old.Targets)return quality.Daily>=old.Daily*1.01;
        int delta=quality.CompareTo(old);
        return delta>0 || delta==0 && next.Seconds*101L<current.Seconds*100L &&
            (goals.Any(g=>g.Tiers.Length!=0)?quality.Targets>0:quality.Stops>0);
    }

    // Saved fleets have no weekly farmer mask. A leveler can return first.
    // Evaluate other jobs with their own ranks, sectors and selected rewards,
    // using the same choices as their actual departure. Only claim loose
    // upgrades. Installed parts on the other vessels never enter the pool.
    private static int[]? SavedClaims(Stock stock,Request[] peers)
    {
        var held=stock.HeldForGil?.ToArray()??new int[41];
        var inventory=stock with{HeldForGil=held,Room=Math.Max(4,stock.Room)};
        var jobs=peers.Where(p=>p.Custom!=null).DistinctBy(p=>p.Level.Slot).ToList();
        while(jobs.Count>0){
            // A faster trip for one boat cannot take the last copy that opens
            // a target pool or an extra haul for another. Recompute after each
            // claim so a second job can select its best remaining alternative.
            (int,double,int,int,int,int,int,int) best=default;
            Request? winner=null;
            Change? choice=null;
            foreach(var job in jobs){
                if(job.Level.Fixed || job.Level.Slot!=job.Gil.Slot || !X.Valid(job.Level.Parts))return null;
                var result=Find(job with{Items=inventory});
                if(result.Pick is not {} fit){
                    if(result.Level.Seconds==0)return null;
                    continue;
                }
                var goals=job.Custom!;
                var after=LootQuality(Stats(job.Data,job.Level.Rank,fit.Level.Parts)!,goals,fit.Level.Seconds);
                (int Targets,double Daily,int Hauls,int Stops,int Normal,int Bonus) before=fit.BeforeLevel.Seconds==0?default:
                    LootQuality(Stats(job.Data,job.Level.Rank,fit.BeforeLevel.Parts)!,goals,fit.BeforeLevel.Seconds);
                var gain=(after.Targets-before.Targets,after.Daily-before.Daily,after.Hauls-before.Hauls,
                    after.Stops-before.Stops,after.Normal-before.Normal,after.Bonus-before.Bonus,
                    fit.BeforeLevel.Seconds==0?1:0,fit.BeforeLevel.Seconds-fit.Level.Seconds);
                if(winner==null || gain.CompareTo(best)>0){
                    best=gain;winner=job;choice=fit;
                }
            }
            if(winner==null)break;
            foreach(var move in choice!.Moves)held[move.To]++;
            jobs.Remove(winner);
        }
        foreach(var job in peers.Where(p=>p.SoloGil && p.Level.Rank.Rank>=P.Start)
            .DistinctBy(p=>p.Level.Slot)){
            if(job.Level.Fixed || job.Level.Slot!=job.Gil.Slot || !X.Valid(job.Level.Parts))return null;
            if(!job.Data.Routes.Any(r=>r.Pay.Route=="OJ" && r.Limits.Length==5 &&
                r.Points.Length is >=1 and <=5 &&
                r.Points.All(id=>job.Data.Sites.Any(s=>s.Id==id && s.Rank<=job.Level.Rank.Rank))))return null;
            var gil=Find(job with{Items=inventory,GilPriority=1<<job.Level.Slot});
            if(gil.Pick is {} fit)foreach(var move in fit.Moves)held[move.To]++;
        }
        return held;
    }

    // Custom subjects retain their existing loot-first swap policy. Independent
    // EXP fits have no donor and must never create a wait or borrow a build.
    internal static (Result Result,int WaitSlot) SavedDeparture(Request subject,Request[] peers,int home,
        Stock? survey=null,bool verified=false,PickupDemand? demand=null)
    {
        if(subject.Custom!=null)return CustomDeparture(subject,peers,home);
        if(subject.SoloOrder==null || !P.Leveling(subject.SoloOrder) ||
            subject.Level.Slot!=subject.Gil.Slot)return (Find(subject),-1);
        var items=subject.Items;
        var held=SavedClaims(survey??items,peers);
        if(survey!=null && held!=null){
            // Saved counts can protect a bag component in a combination with
            // chest gear. Only a completed live visit can release a duplicate.
            var local=verified?held:SavedClaims(items,peers);
            if(local==null)held=null;
            else for(int id=1;id<=40;id++)held[id]=verified?
                Math.Max(0,held[id]-survey.Chest[id]):Math.Max(held[id],local[id]);
        }
        if(held==null){
            var check=new Score(subject.Level.Parts,"",0,0);
            return(new(check,check,null,"Keep equipped · check saved farming routes and loot data."),-1);
        }
        var result=Find(subject with{Items=items with{HeldForGil=held},Home=home,
            ProtectStarterKits=false,GilPriority=0});
        if(demand!=null && result.Pick is {} change && change.Moves.Any(m=>
            items.Bags[m.To]>0 && held[m.To]>=items.Bags[m.To] && items.Chest[m.To]>0))
            demand.VerifyReservedCopy=true;
        return(result,-1);
    }

    // The first comparison includes every accessible loose copy. Only a strict
    // improvement requiring a real transfer may delay a saved voyage.
    internal static (Result Result,int WaitSlot) CustomDeparture(Request subject,Request[] peers,int home)
    {
        var best=Find(subject);
        if(subject.Custom is not {} goals || subject.Level.Fixed || !subject.Items.Loose ||
            peers.Length==0 || best.Note.StartsWith("Check route",StringComparison.Ordinal))return(best,-1);
        var q=CustomStock(subject);
        foreach(var p in peers.OrderByDescending(p=>(home&(1<<p.Level.Slot))!=0)){
            var donor=p.Level;
            if(donor.Slot is <0 or >3 || donor.Slot==q.Level.Slot || donor.Fixed ||
                !X.Valid(donor.Parts) || donor.Slot!=p.Gil.Slot || p.SoloOrder==null ||
                p.Custom==null && !SubmarineProgression.Leveling(p.SoloOrder))continue;
            var peer=p with{Items=q.Items};
            bool NeedsPart(ushort[] parts)=>Enumerable.Range(0,4).Any(i=>parts[i]==donor.Parts[i] &&
                parts[i]!=q.Level.Parts[i] && q.Items.Free(parts[i])==0);
            if(!NeedsPart(donor.Parts))continue;
            var upgrades=CustomChoices(q,donor,goals).Where(c=>NeedsPart(c.Kit.Parts))
                .OrderByDescending(c=>c.Quality).ThenBy(c=>c.Route.Seconds).ThenBy(c=>c.Fits)
                .Select(c=>CustomScore(c.Kit,c.Route,goals))
                .TakeWhile(s=>BetterLoot(q,s,best.Pick?.Level??best.Level)).ToArray();
            if(upgrades.Length==0)continue;
            Score before;
            Score[] options;
            if(peer.Custom is {} own){
                var solo=Find(peer);
                if(solo.Level.Seconds<=0 || Stats(peer.Data,donor.Rank,donor.Parts) is not {} fitted)continue;
                before=solo.Level;
                var minimum=LootQuality(fitted,own,before.Seconds);
                options=CustomChoices(peer,q.Level,own).Where(c=>c.Quality.CompareTo(minimum)>=0 && c.Quality.Daily>=minimum.Daily &&
                    c.Route.Seconds<=before.Seconds).OrderByDescending(c=>c.Quality).ThenBy(c=>c.Route.Seconds)
                    .ThenBy(c=>c.Fits).ThenBy(c=>c.Take)
                    .ThenBy(c=>Enumerable.Range(0,4).Count(i=>c.Kit.Parts[i]==q.Level.Parts[i] &&
                        c.Kit.Parts[i]!=donor.Parts[i]))
                    .Select(c=>CustomScore(c.Kit,c.Route,own)).ToArray();
            }else{
                var rates=Train(peer,Kits(peer,donor,q.Level));
                if(rates.FirstOrDefault(r=>r.Parts.SequenceEqual(donor.Parts)) is not {} starting)continue;
                before=starting;
                options=rates.Where(r=>r.Daily>=starting.Daily && KeepsGoal(peer,starting,r))
                    .OrderByDescending(r=>r.Daily).ToArray();
            }
            var pair=q with{Gil=donor};
            foreach(var next in upgrades){
                var swap=options.Where(s=>Supply(pair,s.Parts,next.Parts))
                    .Select(s=>Arrange(pair,before,best.Level,s,next)).FirstOrDefault(c=>c is {Linked:true});
                if(swap==null)continue;
                best=new(before,best.Level,swap,next.Route){PartnerSlot=donor.Slot};
                break;
            }
        }
        int slot=best.PartnerSlot;
        return(best,slot>=0 && (home&(1<<slot))==0?slot:-1);
    }
}
