using Step=EquinoxCompanion.RetainerRetrieval.CraftStep;
using Batch=EquinoxCompanion.WorkshopBatchPolicy;

namespace EquinoxCompanion;

// Display only. Count the selected load, then fit the rest of this group's
// ordered recipe steps. Do not multiply the first load's capacity across
// different recipes or apply an interrupted list's limit to future loads.
internal static class WorkshopLoadForecast
{
    internal const int MaxLoads=128;

    internal static string Label(int current,int? total)
    {
        int load=Math.Max(1,current);
        return current>0 && total is int n && n>=load && n-load<MaxLoads
            ? $"Crafting load {load}/{n} (est.)" : $"Crafting load {load}";
    }

    internal static int? Total(int current,int? remaining)
    {
        if(current<1 || remaining is not (>=1 and <=MaxLoads) || current>int.MaxValue-(remaining.Value-1))
            return null;
        return current+(remaining.Value-1);
    }

    // All game calls, including stack size lookup, finish before dispatch.
    // Replacing a forecast only drops this task. It never writes into a run.
    internal static Task<int?>? Start(WorkshopAmounts group,WorkshopArtisanBatch first,
        IReadOnlyDictionary<uint,RetrievalRecipe[]> recipes,IReadOnlyDictionary<uint,int> bags,
        ChestStack[] slots,Batch.StockTotals stock,Func<uint,int> size,int reserve,int buffer,
        IReadOnlyDictionary<uint,uint>? other,int quality)
    {
        try
        {
            if(!first.Space.Fits || first.Materials.Plan.Steps.Length==0)return null;
            if(group.Plan.Steps.SequenceEqual(first.Materials.Plan.Steps))return Task.FromResult<int?>(1);
            var limits=group.Plan.Rows.ToDictionary(r=>r.ItemId,r=>Math.Max(1,size(r.ItemId)));
            var selected=group.Plan.Steps.ToDictionary(s=>s.ItemId,s=>recipes[s.ItemId]);
            return Task.Run(()=>Count(group,first,selected,bags,slots,stock,id=>limits[id],reserve,buffer,other,quality));
        }
        catch(Exception){return null;} // A missing estimate cannot interrupt production.
    }

    internal static int? Count(WorkshopAmounts group,WorkshopArtisanBatch first,
        IReadOnlyDictionary<uint,RetrievalRecipe[]> recipes,IReadOnlyDictionary<uint,int> bags,
        ChestStack[] slots,Batch.StockTotals stock,Func<uint,int> size,int reserve,int buffer,
        IReadOnlyDictionary<uint,uint>? other,int quality)
    {
        try
        {
            // These are planning snapshots, never the live inventory. Future
            // loads assume new outputs can be stored between visits. Recheck
            // from real bags next time in case some outputs stayed with us.
            var counts=new Dictionary<uint,int>(bags);
            var inventory=slots.ToArray();
            var stored=new Batch.StockTotals([]);
            foreach(var (key,n) in stock.ByQuality)stored.ByQuality[key]=n;
            var direct=new Dictionary<uint,(int ReservedBags,int FreeNq)>(group.TurnInStock);
            var wave=first;
            for(int loads=1;loads<=MaxLoads;loads++)
            {
                if(!wave.Space.Fits || wave.Materials.Plan.Steps.Length==0)return null;
                var tail=Remaining(group.Plan.Steps,wave.Materials.Plan.Steps);
                if(tail==null)return null;
                if(tail.Length==0)return loads;
                if(loads==MaxLoads)return null;
                var consumed=wave.Materials.Plan.Rows.ToDictionary(r=>r.ItemId);
                var rows=group.Plan.Rows.ToArray();
                for(int i=0;i<rows.Length;i++)
                {
                    var row=rows[i];
                    uint id=row.ItemId;
                    if(!consumed.TryGetValue(id,out var used))continue;
                    int held=counts.GetValueOrDefault(id);
                    if(used.Bags>held || used.Retainers>row.Retainers)return null;
                    counts[id]=held-used.Bags;
                    if(used.Bags>0 && !CrystalStorage.IsItem(id) && !Consume(inventory,id,used.Bags))return null;

                    // Slice already subtracts protected turn-in stock. Count
                    // only net new yields, not absolute output receipt floors.
                    int made=used.RequestedQuantity;
                    int nq=stored.ByQuality.GetValueOrDefault((id,false));
                    int hq=stored.ByQuality.GetValueOrDefault((id,true));
                    bool reserved=direct.TryGetValue(id,out var free);
                    int normal=Math.Min(used.Retainers,reserved?free.FreeNq:nq);
                    int high=used.Retainers-normal;
                    if(nq<normal || hq<high)return null;
                    int madeNq=quality==2?0:made;
                    stored.ByQuality[(id,false)]=checked(nq-normal+madeNq);
                    stored.ByQuality[(id,true)]=checked(hq-high+(made-madeNq));
                    if(reserved)direct[id]=(free.ReservedBags,checked(free.FreeNq-normal+madeNq));
                    rows[i]=row with{
                        Retainers=checked(row.Retainers-used.Retainers+made),
                        Available=Math.Max(0L,row.Available-used.Bags-used.Retainers+made)};
                }
                group=group with{Plan=group.Plan with{Rows=rows,Steps=tail},TurnInStock=direct};
                wave=WorkshopSplitPolicy.Fit(first.Window,group,recipes,counts,
                    part=>Batch.SpaceIndexed(part,inventory,stored,size,1,reserve),buffer:buffer,other:other);
            }
        }
        catch(Exception){return null;}
        return null;
    }

    internal static int? LaterCrafts(Step[] group,Step[] load)
    {
        if(load.Length==0 || Remaining(group,load) is not {} tail || tail.Any(s=>s.Crafts<=0))return null;
        long count=tail.Sum(s=>(long)s.Crafts);
        return count<=int.MaxValue?(int)count:null;
    }

    // The current list can end in the middle of a recipe. Reject stale
    // prefixes rather than estimating another list or counting it twice.
    private static Step[]? Remaining(Step[] steps,Step[] take)
    {
        if(take.Length>steps.Length)return null;
        for(int i=0;i<take.Length;i++)
        {
            var step=steps[i];
            int n=take[i].Crafts;
            if(n<1 || n>step.Crafts || (step with{Crafts=n})!=take[i])return null;
            if(n==step.Crafts)continue;
            if(i+1!=take.Length)return null;
            return [step with{Crafts=step.Crafts-n},..steps[(i+1)..]];
        }
        return steps[take.Length..];
    }

    private static bool Consume(ChestStack[] slots,uint id,int amount)
    {
        // Approximate automatic ingredient use with NQ first. Never merge
        // opposite qualities or offer newly freed space to the real planner.
        for(int high=0;high<2 && amount>0;high++)
        for(int i=0;i<slots.Length && amount>0;i++)
        {
            var s=slots[i];
            if(s.Item!=id || s.Hq!=(high==1))continue;
            int take=Math.Min(amount,s.Quantity);
            slots[i]=take==s.Quantity?s with{Item=0,Quantity=0,Hq=false}:s with{Quantity=s.Quantity-take};
            amount-=take;
        }
        return amount==0;
    }
}
