namespace EquinoxCompanion;

// Use one fresh allocation for the whole selected prefix. It has already
// credited bag, retainer and FC stock, including any previously stored load.
internal static class WorkshopSplitFallbackPolicy
{
    internal sealed record Load(WorkshopAmounts Materials,long Remaining);

    internal static Load? Next(WorkshopAmounts selected,ChestStack[] slots,IReadOnlyDictionary<uint,int> bags,
        Func<uint,int> limit,int reserve,Func<uint,bool> canGather,int buffer=0,
        IReadOnlyDictionary<uint,uint>? other=null,long previous=long.MaxValue,ChestStack[]? storage=null)
    {
        var needs=new List<(PreparationRow Row,int Need)>();
        long remaining=0;
        foreach(var row in selected.Plan.Rows)
        {
            uint id=row.ItemId;
            // Other enabled lists own their items. Do not include those
            // gains in the workshop's later deposit.
            if(!row.IsRaw || row.Missing<=0 || WorkshopFrames.IsFrame(id) || other?.GetValueOrDefault(id)>0)
                continue;
            int need=row.Missing-selected.MissingHq.GetValueOrDefault(id);
            if(need<=0 || !canGather(id))continue;
            needs.Add((row,need));
            remaining+=need;
        }
        // Moving items from bags to storage is not progress. Recheck after
        // a confirmed load and never repeat the same or a larger shortage.
        if(remaining==0 || remaining>=previous)return null;

        int free=Math.Max(0,slots.Count(s=>s.Container<=3 && s.Item==0)-Math.Max(0,reserve));
        var room=slots.Where(s=>s.Container<=3 && s.Item!=0 && !s.Hq && s.Quantity>0)
            .GroupBy(s=>s.Item).ToDictionary(g=>g.Key,g=>g.Sum(s=>Math.Max(0,s.Limit-s.Quantity)));
        // When all retainer pages are known, fit both ends of the trip.
        // Unknown pages still require actual Organizer deposit receipts.
        int vacant=storage?.Count(s=>s.Item==0 && !CrystalStorage.IsContainer(s.Container))??0;
        var mergeable=(storage??[]).Where(s=>s.CanDeposit && !s.Hq && s.Item>0 && !CrystalStorage.IsItem(s.Item))
            .GroupBy(s=>s.Item).ToDictionary(g=>g.Key,g=>g.Sum(s=>Math.Max(0,s.Limit-s.Quantity)));
        var take=new Dictionary<uint,int>();
        void Fit(PreparationRow row,int goal)
        {
            uint id=row.ItemId;
            int held=bags.GetValueOrDefault(id);
            if(CrystalStorage.IsItem(id))
            {
                if(storage!=null)goal=Math.Min(goal,CrystalStorage.Room(id,storage));
                take[id]=CrystalStorage.Withdrawable(id,held,goal);
                return;
            }
            // GBR targets are absolute. Available includes recorded stock
            // that its own counter may include in addition to the four bags.
            long headroom=Math.Max(0L,999_999L-Math.Max(row.Available,held));
            int stack=Math.Max(1,limit(id)),merge=room.GetValueOrDefault(id);
            int prior=WorkshopBulkPolicy.NewSlots(take.GetValueOrDefault(id),merge,stack);
            int count=(int)Math.Min(Math.Min(goal,headroom),merge+(long)(free+prior)*stack);
            if(storage!=null)
            {
                int top=mergeable.GetValueOrDefault(id);
                int used=WorkshopBulkPolicy.NewSlots(take.GetValueOrDefault(id),top,stack);
                count=(int)Math.Min(count,top+(long)(vacant+used)*stack);
                vacant-=WorkshopBulkPolicy.NewSlots(count,top,stack)-used;
            }
            free-=WorkshopBulkPolicy.NewSlots(count,merge,stack)-prior;
            take[id]=count;
        }

        // Give every required item a chance at the available space before
        // adding a reserve. Never start a trip just for optional buffer.
        foreach(var (row,need) in needs)Fit(row,need);
        if(buffer>0)
        {
            var buffered=WorkshopGatherList.WithBuffer(selected.Plan,buffer).Missing
                .ToDictionary(e=>e.ItemId,e=>e.Quantity);
            foreach(var (row,need) in needs)
                if(take[row.ItemId]==need)
                    Fit(row,need+Math.Max(0,buffered.GetValueOrDefault(row.ItemId)-row.Missing));
        }
        // This is a net gathering request. The caller passes buffer 0 to
        // StartSplitGather, which restores GBR's live counts exactly once.
        var rows=needs.Where(n=>take[n.Row.ItemId]>0).Select(n=>{
            var row=n.Row;
            int count=take[row.ItemId];
            return new PreparationRow(row.ItemId,row.Name,count,0,0,0,count,row.Complete,[],
                row.Complete?PreparationCoverage.Missing:PreparationCoverage.Incomplete){IsRaw=true};
        }).ToArray();
        if(rows.Length==0)return null;
        var missing=rows.Select(row=>new RetrievalEntry(row.ItemId,row.Name,row.Missing)).ToArray();
        return new(new WorkshopAmounts(new(rows,[],[],missing),[],[],[],[],[]),remaining);
    }
}
