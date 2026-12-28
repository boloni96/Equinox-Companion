using B=EquinoxCompanion.SubmarineBuildSearch;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

internal static partial class SubmarineJobOptimizer
{
    internal sealed record LootStop(int[] Limits,int[] Tiers);
    internal static int MinimumTier(int mask)=>mask is <1 or >7?0:(mask&1)!=0?1:(mask&2)!=0?2:3;

    // Compare reachable rewards before speed. A saved item uses the lowest
    // recorded pool for that sector. Unmarked stops aim for T2, Normal and
    // the second haul. These are eligibility counts, not drop probabilities.
    private static (int Targets,int Hauls,int Stops,int Normal,int Bonus) LootQuality(Kit k,LootStop[] goals)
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
        return (targets,hauls,stops,normal,bonus);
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
        var stock=q.Items;
        var bags=stock.Bags.ToArray();
        var chest=stock.Chest.ToArray();
        for(ushort id=1;id<=40;id++){
            if((stock.Owed?[id]??0)>0){bags[id]=chest[id]=0;continue;}
            if((stock.LocalSpares&SubmarineJobSpares.Flag(id))==0)continue;
            if(bags[id]>0)bags[id]--;
            else chest[id]=0; // the first pickup would be reserved on arrival
        }
        var available=q with{Items=stock with{Bags=bags,Chest=chest}};
        var options=new Dictionary<int,B.Leg[]>();
        var choices=new List<(Kit Kit,B.Leg Route,(int Targets,int Hauls,int Stops,int Normal,int Bonus) Quality,int Take,int Fits)>();
        foreach(var kit in Kits(available,boat,boat)){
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
                if(take<=stock.Room)choices.Add((kit,route,LootQuality(kit,goals),take,fits));
                break;
            }
        }
        int explicitCount=goals.Sum(g=>g.Tiers.Length);
        var current=choices.Find(c=>c.Fits==0);
        Score Summary(Kit kit,B.Leg leg){
            var quality=LootQuality(kit,goals);
            string label=explicitCount>0?$"target pools {quality.Targets}/{explicitCount}":$"T2 stops {quality.Stops}/{goals.Length}";
            return new(kit.Parts,$"{label} · Surv {kit.Surv} · Retr {kit.Retrieval} · Favor {kit.Favor} · range {leg.Distance}/{kit.Range}",0,leg.Seconds);
        }
        if(choices.Count==0)return new(empty,empty,null,"No available build can reach all saved stops.");
        var before=current.Kit==null?empty:Summary(current.Kit,current.Route);
        foreach(var c in choices.OrderByDescending(c=>c.Quality).ThenBy(c=>c.Route.Seconds)
            .ThenBy(c=>c.Take).ThenBy(c=>c.Fits)){
            if(current.Kit!=null && c.Quality==current.Quality &&
                (c.Route.Seconds*101L>=current.Route.Seconds*100L ||
                 (explicitCount>0?c.Quality.Targets==0:c.Quality.Stops==0)))break;
            var moves=X.RefitMoves(boat.Slot,boat.Parts,c.Kit.Parts,p=>Stats(q.Data,boat.Rank,p)!=null);
            if(moves.Length==0)continue;
            var take=moves.Where(m=>bags[m.To]==0).Select(m=>m.To).ToArray();
            var after=Summary(c.Kit,c.Route);
            return new(before,before,new(before,before,after,after,moves,take,false),after.Route);
        }
        return new(before,before,null,"Keeping fitted parts · "+before.Route);
    }
}
