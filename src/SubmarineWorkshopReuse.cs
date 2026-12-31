using P=EquinoxCompanion.SubmarineProgression;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

internal static partial class SubmarineJobOptimizer
{
    // One FC, two farmers, two levelers. A bit denotes one component row ID.
    // A single loose normal can offset one craft. A single modified component
    // can go to only one boat, even when both would benefit from it.
    private sealed record LevelOption(Score Build,int Crafts,ulong SharedNormal,ulong UniqueModified,
        bool NeedsPartner,int Moves);

    // A different unlock route can make a new bridge look faster even after
    // delivery. Compare actual inventory first when two leveling kits exist.
    // Fitted components count toward supply, never as permission to refit early.
    private sealed record StockLevel(Score Score,ulong Unique,int Goal,int Changes);
    private static WorkshopPair[]? OwnedWorkshop(Request[] jobs,int[] stock,WorkshopPair[] normal)
    {
        var farm=P.GilKit();
        var pool=stock.ToArray();
        foreach(var q in jobs)
            foreach(var id in q.Gil.Parts.Concat(q.Level.Parts))pool[id]++;
        foreach(var id in farm)if((pool[id]-=2)<0)return null;
        // Both standard leveling options qualify, including their modified
        // equivalents. Starter sets alone must not hide a real upgrade order.
        var shortRange=SubmarineLevelKits.ReuseBridge();
        var longRange=SubmarineLevelKits.Balanced();
        int Available(int id)=>pool[id]+pool[id+20];
        for(int i=0;i<4;i++)
            if(Available(shortRange[i])+(shortRange[i]==longRange[i]?0:Available(longRange[i]))<2)return null;

        StockLevel[] Options(Request q)
        {
            var sets=new List<Kit>();
            var parts=new ushort[4];
            void Visit(int slot)
            {
                if(slot==4){
                    if(parts.SequenceEqual(farm) || Stats(q.Data,q.Gil.Rank,parts)==null)return;
                    if(Stats(q.Data,q.Level.Rank,parts.ToArray()) is {Range:>0} kit)sets.Add(kit);
                    return;
                }
                for(ushort id=X.Shark(slot);id<=40;id+=4){
                    if(pool[id]<1)continue;
                    parts[slot]=id;
                    Visit(slot+1);
                }
            }
            Visit(0);
            var goals=q.Data.Sites.Where(s=>s.Goal>0).ToDictionary(s=>s.Id,s=>s.Goal);
            // Only singly held parts can conflict across the two levelers.
            // Retain the best score per conflict mask before matching pairs.
            return Train(q,sets).Select(s=>new StockLevel(s,
                s.Parts.Where(id=>pool[id]==1).Aggregate(0UL,(mask,id)=>mask|(1UL<<id)),
                goals.GetValueOrDefault(s.Goal),P.Upgrades(q.Level.Parts,s.Parts).Count()))
                .GroupBy(o=>o.Unique).Select(g=>g.OrderByDescending(o=>o.Goal)
                    .ThenByDescending(o=>o.Score.Daily).ThenBy(o=>o.Changes).ThenBy(o=>o.Score.Seconds).First()).ToArray();
        }
        var left=Options(jobs[0]);
        var right=Options(jobs[1]);
        StockLevel? first=null,second=null;
        foreach(var a in left)foreach(var b in right){
            if((a.Unique&b.Unique)!=0)continue;
            if(first!=null && second!=null){
                int goal=(a.Goal+b.Goal).CompareTo(first.Goal+second.Goal);
                int rate=(a.Score.Daily+b.Score.Daily).CompareTo(first.Score.Daily+second.Score.Daily);
                if(goal<0 || goal==0 && (rate<0 || rate==0 && a.Changes+b.Changes>=first.Changes+second.Changes))continue;
            }
            first=a;second=b;
        }
        if(first==null || second==null)return null;
        return [normal[0] with{Leveler=first.Score},normal[1] with{Leveler=second.Score}];
    }

    internal static WorkshopPair[] WorkshopFleet(Request[] jobs,int[]? stock=null)
    {
        if(jobs.Length!=2 || !jobs.SelectMany(q=>new[]{q.Gil.Slot,q.Level.Slot}).Order()
            .SequenceEqual(new[]{0,1,2,3}) || jobs.Any(q=>!X.Valid(q.Gil.Parts) || !X.Valid(q.Level.Parts)))
            throw new InvalidOperationException("Refresh all four 2+2 submarine builds.");
        var normal=jobs.Select(Workshop).ToArray();
        if(normal.Any(p=>p.Leveler==null))return normal;
        if(stock is {Length:>=41} && OwnedWorkshop(jobs,stock,normal) is {} available)return available;
        var farm=P.GilKit();
        var loose=new int[41];
        foreach(var q in jobs)
            for(int i=0;i<4;i++)
                if(q.Gil.Parts[i]!=farm[i])loose[q.Gil.Parts[i]]++;
        var owned=loose.ToArray();
        foreach(var q in jobs)
            foreach(var id in q.Level.Parts)if(id>20)owned[id]++;
        // Even on a leveler, the first two copies of each gil component
        // belong to the two farming builds. Only genuine surplus is reusable.
        if(stock!=null)foreach(ushort id in farm){
            int fitted=jobs.Sum(q=>(q.Gil.Parts.Contains(id)?1:0)+(q.Level.Parts.Contains(id)?1:0));
            owned[id]=Math.Min(owned[id],Math.Max(0,fitted+stock[id]-2));
            loose[id]=Math.Min(loose[id],owned[id]);
        }
        if(!owned.Skip(21).Any(n=>n>0))return normal;

        LevelOption Cost(Request q,Score s)
        {
            int crafts=0,moves=0;
            ulong shared=0,unique=0;
            bool depends=false;
            for(int i=0;i<4;i++){
                ushort id=s.Parts[i];
                if(id>20 && owned[id]==1)unique|=1UL<<id;
                if(id==q.Level.Parts[i])continue;
                moves++;
                if(id>20){
                    if(loose[id]==0)depends=true;
                }else if(loose[id]==0)crafts++;
                else if(loose[id]==1)shared|=1UL<<id;
            }
            return new(s,crafts,shared,unique,depends,moves);
        }
        static int Crafts(LevelOption a,LevelOption b)=>a.Crafts+b.Crafts+
            System.Numerics.BitOperations.PopCount(a.SharedNormal & b.SharedNormal);

        var first=Cost(jobs[0],normal[0].Leveler!);
        var second=Cost(jobs[1],normal[1].Leveler!);
        int budget=Crafts(first,second);
        LevelOption[] Options(Request q,LevelOption baseline)
        {
            var pool=new List<Kit>();
            var parts=new ushort[4];
            void Visit(int slot,bool modified){
                if(slot==4){
                    if(!modified || parts.SequenceEqual(farm))return;
                    // Either member must be able to wear the set when jobs rotate.
                    if(Stats(q.Data,q.Gil.Rank,parts)==null)return;
                    if(Stats(q.Data,q.Level.Rank,parts.ToArray()) is {Range:>0} k)pool.Add(k);
                    return;
                }
                for(ushort id=X.Shark(slot);id<=40;id+=4){
                    if(id>20 && owned[id]==0)continue;
                    parts[slot]=id;
                    Visit(slot+1,modified || id>20);
                }
            }
            Visit(0,false);
            // Use the exact same route search as the normal kit. A shorter
            // trip that skips the requested discovery stop cannot win.
            var faster=Train(q,pool).Where(s=>s.Goal==baseline.Build.Goal && s.Daily>baseline.Build.Daily).ToArray();
            // An already faster leveling build is not a source of spare
            // components at the expense of its own progress.
            var retained=faster.FirstOrDefault(s=>s.Parts.SequenceEqual(q.Level.Parts));
            if(retained!=null)baseline=Cost(q,retained);
            var upgrades=faster.Where(s=>s.Daily>baseline.Build.Daily)
                .Select(s=>Cost(q,s)).Where(c=>c.Crafts<=budget)
                .GroupBy(c=>(c.Crafts,c.SharedNormal,c.UniqueModified,c.NeedsPartner))
                .Select(g=>g.OrderByDescending(c=>c.Build.Daily).ThenBy(c=>c.Moves).First());
            return upgrades.Prepend(baseline).ToArray();
        }

        var left=Options(jobs[0],first);
        var right=Options(jobs[1],second);
        first=left[0];second=right[0];
        double best=first.Build.Daily+second.Build.Daily;
        int count=Crafts(first,second);
        foreach(var a in left)foreach(var b in right){
            // Refits start only with a complete set in bags. Never make the
            // levelers wait on each other or count an item across two FCs.
            if((a.UniqueModified&b.UniqueModified)!=0 || a.NeedsPartner && b.NeedsPartner)continue;
            int crafts=Crafts(a,b);
            double day=a.Build.Daily+b.Build.Daily;
            if(crafts>budget || day<best || day==best && (crafts>count ||
                crafts==count && a.Moves+b.Moves>=first.Moves+second.Moves))continue;
            first=a;second=b;best=day;count=crafts;
        }
        WorkshopPair Pick(WorkshopPair original,LevelOption pick)=>original.Leveler==pick.Build?original:
            original with{NormalLeveler=original.Leveler,Leveler=pick.Build};
        return [Pick(normal[0],first),Pick(normal[1],second)];
    }
}
