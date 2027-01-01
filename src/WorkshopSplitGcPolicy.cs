namespace EquinoxCompanion;

internal static class WorkshopSplitGcPolicy
{
    internal static bool Eligible(WorkshopQueueSave queue,bool automatic,string group,string stored,string attempted)=>
        queue.SplitGcVisit && automatic && !string.IsNullOrWhiteSpace(group) && stored==group && attempted!=group;

    internal static int Required(WorkshopSplitPurchases.Line line)=>
        VentureMaterialPolicy.UnitSeals(line.Item)<=0 || line.Required<=0 || line.Hq<0 || line.Hq>=line.Required || line.Incoming<0
            ?0:Math.Max(0,line.Required-line.Hq-line.Incoming);

    // The officer is only needed if whole, affordable orders require more
    // seals than the character can already spend. Ignore unusable remainders
    // of the daily budget and everything outside this group.
    internal static bool NeedsSeals(int seals,int max,int reserve,int daily,int spent,
        IEnumerable<WorkshopPurchaseOrder> orders,Func<uint,int> capacity,
        ChestStack[] bags,Func<uint,int> stack)
    {
        if(seals<0 || seals>max || reserve<0 || reserve>=max || spent<0 || spent>=daily)return false;
        int free=bags.Count(b=>b.Item==0)-5;
        if(free<0)return false;
        int budget=Math.Min(max-reserve,daily-spent),cost=0;
        HashSet<uint> counted=[];
        foreach(var order in orders)
        {
            if(order.Group!=1 || order.Price<=0 || order.Units<=0 || !counted.Add(order.Item))continue;
            int limit=stack(order.Item);
            if(limit<=0)continue;
            long merge=bags.Where(b=>b.Item==order.Item && !b.Hq)
                .Sum(b=>Math.Max(0L,Math.Min(limit,b.Limit)-(long)b.Quantity));
            int count=Math.Min(order.Units,Math.Min(capacity(order.Item),(budget-cost)/order.Price));
            count=(int)Math.Min(count,merge+(long)limit*free);
            if(count<=0)continue;
            free-=(int)((Math.Max(0L,count-merge)+limit-1)/limit);
            cost+=count*order.Price;
            if(cost>Math.Max(0,seals-reserve))return true;
        }
        return false;
    }
}
