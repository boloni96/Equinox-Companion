namespace EquinoxCompanion;

// One stock allocation across the unfinished projects. Group-by-group totals
// could spend the same stored stack multiple times. No unrelated GBR orders.
internal sealed record WorkshopSplitPurchases(int Projects,int Buffer,bool CompleteStock,WorkshopSplitPurchases.Line[] Lines)
{
    internal string[] Groups {get;init;}=[];
    internal string Scope {get;init;}="All remaining";
    internal bool AllGroups {get;init;}=true;
    internal bool ShoppingOnly {get;init;}
    internal sealed record Line(uint Item,string Name,int Required,int WithBuffer,int Hq)
    {
        public int Incoming {get;init;}
        public int Buy => WithBuffer-Incoming;
    }
    public int BlockingTypes => Lines.Count(row=>row.Required>0);
    public long RequiredUnits => Lines.Sum(row=>(long)row.Required);
    internal RetrievalEntry[] Shopping => Lines.Where(r=>r.Buy>0).Select(r=>new RetrievalEntry(r.Item,r.Name,r.Buy)).ToArray();

    // A helper's bag or reserved GC exchange can reduce the shopping list.
    // It cannot release the crafting gate until this crafter has the item.
    internal WorkshopSplitPurchases WithHelpers(WorkshopHelpPlan help)
    {
        return this with{Lines=Lines.Select(row=>{
            long incoming=help.Helpers.Where(x=>x.Key!=help.Owner).Sum(x=>(long)x.Value.Bags.GetValueOrDefault(row.Item))+
                help.Pending.Values.Where(h=>h.Item==row.Item).Sum(h=>(long)h.Amount);
            return row with{Incoming=(int)Math.Clamp(incoming,0,row.WithBuffer-row.Hq)};
        }).ToArray()};
    }

    internal static WorkshopSplitPurchases Build(int count,WorkshopAmounts amounts,int percent,
        bool complete,Func<uint,bool> gatherable)
    {
        percent=Math.Clamp(percent,0,100);
        var raw=WorkshopGatherList.WithBuffer(amounts.Plan,percent).Missing;
        var missing=amounts.Plan.Missing.ToDictionary(r=>r.ItemId,r=>r.Quantity);
        var lines=new List<Line>();
        foreach(var item in raw)
        {
            int required=missing.GetValueOrDefault(item.ItemId);
            int high=Math.Min(required,amounts.MissingHq.GetValueOrDefault(item.ItemId));
            if(gatherable(item.ItemId))
            {
                // A normal gathering order cannot satisfy HQ-only sets.
                if(high>0)lines.Add(new(item.ItemId,item.Name,high,high,high));
                continue;
            }
            lines.Add(new(item.ItemId,item.Name,required,item.Quantity,high));
        }
        return new(count,percent,complete,lines.OrderByDescending(r=>r.Required).ThenBy(r=>r.Item).ToArray());
    }
}
