namespace EquinoxCompanion;

// One stock allocation across the unfinished projects. Group-by-group totals
// could spend the same stored stack multiple times. No unrelated GBR orders.
internal sealed record WorkshopSplitPurchases(int Projects,int Buffer,bool CompleteStock,WorkshopSplitPurchases.Line[] Lines)
{
    internal string[] Groups {get;init;}=[];
    internal string Scope {get;init;}="All remaining";
    internal bool AllGroups {get;init;}=true;
    internal bool ShoppingOnly {get;init;}
    internal bool IncludeGatherables {get;init;}
    internal bool MultipleCrystalLoads(IReadOnlyDictionary<uint,int> bags)=>
        Lines.Any(r=>r.Buy>0 && CrystalStorage.IsItem(r.Item) && (long)bags.GetValueOrDefault(r.Item)+r.Buy>9999);

    internal string ShoppingTitle(string queue)
    {
        var name=new string(queue.Where(c=>!char.IsControl(c)).Take(54).ToArray()).Replace("##"," ").Trim();
        var title=(IncludeGatherables?"Big Split · Buy all · ":"Big Split · ")+name;
        if(!AllGroups)title+=" · "+Scope;
        // Reserve space for shopping pages and the book's duplicate suffix.
        return title.Length<=80?title:title[..79]+"…";
    }
    internal sealed record Line(uint Item,string Name,int Required,int WithBuffer,int Hq)
    {
        public int Incoming {get;init;}
        public int Buy => WithBuffer-Incoming;
    }
    public int BlockingTypes => Lines.Count(row=>row.Required>0);
    public long RequiredUnits => Lines.Sum(row=>(long)row.Required);

    // Show physical shortages, including goods still held by helpers. A
    // reserve alone never holds the group and is not part of this message.
    internal string Shortages()
    {
        var rows=Lines.Where(x=>x.Required>0).Take(3).Select(x=>
            $"{x.Required:N0} × {x.Name}"+(x.Hq>0?$" ({x.Hq:N0} HQ)":"")).ToArray();
        if(rows.Length==0)return "";
        return "Still needed · "+string.Join(", ",rows)+
            (BlockingTypes>rows.Length?$" · +{BlockingTypes-rows.Length} more":"")+
            (Lines.Any(x=>x.Required>0 && x.Incoming>0)?" · check helpers":"")+
            (!CompleteStock?" · partial retainer records":"");
    }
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
        bool complete,Func<uint,bool> gatherable,bool includeGatherables=false)
    {
        percent=Math.Clamp(percent,0,100);
        var raw=WorkshopGatherList.WithBuffer(amounts.Plan,percent).Missing;
        var missing=amounts.Plan.Missing.ToDictionary(r=>r.ItemId,r=>r.Quantity);
        var lines=new List<Line>();
        foreach(var item in raw)
        {
            int required=missing.GetValueOrDefault(item.ItemId);
            int high=Math.Min(required,amounts.MissingHq.GetValueOrDefault(item.ItemId));
            if(!includeGatherables && gatherable(item.ItemId))
            {
                // A normal gathering order cannot satisfy HQ-only sets.
                if(high>0)lines.Add(new(item.ItemId,item.Name,high,high,high));
                continue;
            }
            lines.Add(new(item.ItemId,item.Name,required,item.Quantity,high));
        }
        return new(count,percent,complete,lines.OrderByDescending(r=>r.Required).ThenBy(r=>r.Item).ToArray())
            {IncludeGatherables=includeGatherables};
    }
}
