namespace EquinoxCompanion;

// Quantities here are incremental. A material can appear in several groups.
// Zero is reserved for unsplit queues and ordinary personal stock targets.
internal sealed record WorkshopPurchaseOrder(int Group,uint Item,int Units)
{
    // A workshop detour may pay only for missing requirements of group one.
    public int Optional {get;init;}
    internal int Price=>VentureMaterialPolicy.UnitSeals(Item);
}

internal sealed record WorkshopPurchaseOrders(WorkshopHelpRow[] Rows,WorkshopPurchaseOrder[] Orders)
{
    internal int Projects {get;init;}
    internal static int Count(RetrievalEntry[] remaining,string through)=>
        string.IsNullOrEmpty(through)?remaining.Length:WorkshopSplitScope.Run(remaining,through).Parts.Length;

    internal static WorkshopPurchaseOrders Build(RetrievalEntry[] remaining,WorkshopSupply[][] supplies,
        int quality,int buffer,Dictionary<uint,int> bags,Dictionary<uint,int> high,WorkshopBulkStock[] stock,
        IReadOnlyDictionary<uint,RetrievalRecipe[]> recipes)
    {
        var totals=new WorkshopBatchPolicy.StockTotals(stock);
        var firstRequired=new Dictionary<uint,int>();
        int first=0;
        while(first<supplies.Length && remaining[first].WorkshopGroup==remaining[0].WorkshopGroup)first++;
        WorkshopHelpRow[] Prefix(int count)
        {
            var amounts=WorkshopBatchPolicy.PrepareIndexed(supplies.Take(count).SelectMany(rows=>rows),
                quality,bags,high,totals,recipes,true);
            if(count==first && buffer>0)
                foreach(var row in amounts.Plan.Missing)
                    firstRequired[row.ItemId]=Math.Max(0,row.Quantity-amounts.MissingHq.GetValueOrDefault(row.ItemId));
            return WorkshopHelpPlan.Needs(amounts,buffer,bags);
        }
        int length=supplies.Length;
        var all=Prefix(length);
        if(length==0 || string.IsNullOrWhiteSpace(remaining[0].WorkshopGroup))return new(all,[]);
        var final=all.Where(r=>VentureMaterialPolicy.UnitSeals(r.Item)>0).ToDictionary(r=>r.Item,r=>r.Missing);
        var assigned=new Dictionary<uint,int>();
        var orders=new List<WorkshopPurchaseOrder>();
        // Price each prefix from the same untouched inventory. Finished goods,
        // intermediate yields and the reserve are shared across group boundaries.
        for(int start=0,group=1;start<length && final.Count!=0;group++)
        {
            int end=start+1;
            while(end<length && remaining[end].WorkshopGroup==remaining[start].WorkshopGroup)end++;
            var rows=end==length?all:Prefix(end);
            var needs=rows.Where(r=>final.ContainsKey(r.Item)).ToDictionary(r=>r.Item,r=>r.Missing);
            foreach(var (item,_,need) in VentureMaterialPolicy.Offers(needs,new Dictionary<uint,int>()))
            {
                int cumulative=Math.Min(final[item],need);
                int delta=cumulative-assigned.GetValueOrDefault(item);
                if(delta<=0)continue;
                int optional=group==1 && buffer>0?Math.Max(0,delta-firstRequired.GetValueOrDefault(item)):0;
                orders.Add(new(group,item,delta){Optional=optional});
                assigned[item]=cumulative;
                if(cumulative==final[item])final.Remove(item);
            }
            start=end;
        }
        return new(all,orders.ToArray());
    }

    // The owner's stock was applied by Build. Spend helper bags and pending
    // claims once against the earliest outstanding units of each material.
    internal static IEnumerable<WorkshopPurchaseOrder> Offers(IReadOnlyDictionary<uint,int> missing,
        WorkshopPurchaseOrder[] orders,bool currentOnly=false)
    {
        if(orders.Length==0)
        {
            if(!currentOnly)
                foreach(var (item,_,units) in VentureMaterialPolicy.Offers(missing,new Dictionary<uint,int>()))
                    yield return new(0,item,units);
            yield break;
        }
        var covered=orders.GroupBy(o=>o.Item).ToDictionary(g=>g.Key,
            g=>Math.Max(0,g.Sum(o=>o.Units)-missing.GetValueOrDefault(g.Key)));
        foreach(var order in orders)
        {
            if(currentOnly && order.Group!=1)yield break;
            int take=Math.Min(covered[order.Item],order.Units);
            covered[order.Item]-=take;
            int units=order.Units-take-(currentOnly?order.Optional:0);
            if(units>0)yield return order with{Units=units,Optional=currentOnly?0:Math.Min(units,order.Optional)};
        }
    }

    internal static WorkshopPurchaseOrder[] Received(WorkshopPurchaseOrder[] orders,uint item,int amount)
    {
        if(orders.Length==0)return orders;
        var left=new List<WorkshopPurchaseOrder>();
        foreach(var order in orders)
        {
            int take=order.Item==item?Math.Min(amount,order.Units):0;
            amount-=take;
            if(take<order.Units)left.Add(order with{Units=order.Units-take,Optional=Math.Min(order.Units-take,order.Optional)});
        }
        return left.ToArray();
    }
}
