namespace EquinoxCompanion;

internal sealed record GcOutput(uint Item,int Required,int Bags,int WithdrawNq,int WithdrawHq,int MissingNq,int MissingHq);

// Reserve complete hand-ins before expanding recipes. Only the amount actually
// reserved is unavailable to the ingredient planner, just as in FC Workshop.
internal sealed record GcMaterialSelection(string Main,(string Id,GcRequest[] Rows)[] Lists)
{
    internal string Key=>string.Join(";",Lists.Select(x=>x.Id+"="+string.Join(",",x.Rows.Select(r=>
        $"{r.Job}/{r.Item}/{r.Quantity}/{r.Owned}/{r.HqOwned}"))));

    internal GcOutput[] Allocate(IReadOnlyDictionary<uint,int> bags,IReadOnlyDictionary<uint,int> bagHq,
        IReadOnlyDictionary<uint,int> stored,IReadOnlyDictionary<uint,int> storedHq)
    {
        var groups=Lists.DistinctBy(x=>x.Id).OrderByDescending(x=>x.Id==Main)
            .SelectMany(x=>x.Rows.Where(r=>!r.Done).DistinctBy(r=>r.Job).Select(r=>(x.Id,Row:r)))
            .GroupBy(x=>x.Row.Item);
        var result=new List<GcOutput>();
        foreach(var item in groups)
        {
            uint id=item.Key;
            int h=bagHq.GetValueOrDefault(id),n=bags.GetValueOrDefault(id)-h;
            int sh=storedHq.GetValueOrDefault(id),sn=stored.GetValueOrDefault(id)-sh;
            int needN=0,needH=0;
            foreach(var member in item.GroupBy(x=>x.Id))
            {
                var jobs=member.Select(x=>x.Row).ToArray();
                var held=member.Key==Main?(Nq:0,Hq:0):GcRequestPolicy.DeliveryHeld(jobs,null,null);
                int availableN=Math.Max(0,n-needN),availableH=Math.Max(0,h-needH);
                var target=GcRequestPolicy.DeliveryTarget(jobs,held.Nq,held.Hq,availableN,availableH,jobs.Any(r=>r.Job<16));
                if(target.Nq>held.Nq+availableN || target.Hq>held.Hq+availableH)
                    target=GcRequestPolicy.DeliveryTarget(jobs,held.Nq,held.Hq,
                        Math.Max(0,n+sn-needN),Math.Max(0,h+sh-needH),false);
                needN+=Math.Max(0,target.Nq-held.Nq);
                needH+=Math.Max(0,target.Hq-held.Hq);
            }
            if(needN+needH==0)continue;
            int useN=Math.Min(needN,n),useH=Math.Min(needH,h);
            int takeN=Math.Min(needN-useN,sn),takeH=Math.Min(needH-useH,sh);
            result.Add(new(id,needN+needH,useN+useH,takeN,takeH,needN-useN-takeN,needH-useH-takeH));
        }
        return result.ToArray();
    }
}

// Classify a shortage once so the two exports cannot overlap if GBR reloads.
internal sealed record GcMaterialSplit(RetrievalEntry[] Gather,RetrievalEntry[] Buy)
{
    internal static GcMaterialSplit Split(PreparationPlan plan,Func<uint,bool> canGather)
    {
        var gather=new List<RetrievalEntry>();
        var buy=new List<RetrievalEntry>();
        foreach(var row in RetainerRetrieval.Combine(plan.Missing))
            (canGather(row.ItemId)?gather:buy).Add(row);
        return new(gather.ToArray(),buy.ToArray());
    }

    internal static bool SameNeeds(PreparationPlan shown,PreparationPlan live)=>
        shown.Missing.SequenceEqual(live.Missing) && shown.Withdraw.SequenceEqual(live.Withdraw) &&
        shown.Steps.SequenceEqual(live.Steps);

    // A large multi-character scan can exceed one Where Is Cheap list.
    // Validate every page before creating the first one.
    internal static MarketShoppingRequest[][] ShoppingPages(IEnumerable<RetrievalEntry> missing)=>
        RetainerRetrieval.Combine(missing).OrderBy(x=>x.ItemId)
            .Select(x=>new MarketShoppingRequest(x.Name,x.Quantity)).Chunk(MarketShopping.MaxItems)
            .Select(page=>MarketShopping.WithRequirements([],page)).ToArray();

    internal static bool SamePage(MarketShoppingList list,string name,MarketShoppingRequest[] items)=>
        (list.Name==name || list.Name.StartsWith(name+" #",StringComparison.Ordinal)) &&
        list.Items.Where(x=>x.Quantity>0).OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase)
            .SequenceEqual(items.OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase));
}
