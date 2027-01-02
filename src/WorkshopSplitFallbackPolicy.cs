namespace EquinoxCompanion;

// Use one fresh allocation for the whole selected prefix. It has already
// credited bag, retainer and FC stock, including any previously stored load.
internal static class WorkshopSplitFallbackPolicy
{
    internal sealed record Load(WorkshopAmounts Materials,long Remaining);

    // Estimate ordinary material capacity with the same assignments, stack order and
    // per-quality routing as Organizer. This is a projection, never a transfer receipt.
    // Both passes compete for the same vacancies. Crystals use their own containers.
    internal sealed record Capacity(Dictionary<uint,int> Normal,Dictionary<uint,int> High,bool Assigned)
    {
        // Even one free unit on an assigned stack warrants an Organizer pass.
        internal bool CanKeepWhole=>Assigned && Normal.Count==0 && High.Count==0;
    }

    internal static Capacity Project(
        IReadOnlyDictionary<ulong,ChestStack[]> storage,Dictionary<uint,int> normal,Dictionary<uint,int> high,
        Func<uint,int> limit,Func<uint,uint> category,RetainerAssignment[]? assignments,
        IReadOnlyList<RetrievalPreset> presets)
    {
        var inventory=storage.ToDictionary(x=>x.Key,x=>x.Value);
        var sources=new List<ChestStack>();
        var routes=new List<StorageRoute>();
        void Add(Dictionary<uint,int> requested,bool hq)
        {
            var ids=new List<uint>();
            foreach(var (id,n) in requested)
            {
                if(id==0 || n<=0)continue;
                bool crystal=CrystalStorage.IsItem(id);
                int size=crystal?9999:limit(id);
                if(size<=0)continue;
                ids.Add(id);
                // A virtual source can span several stacks. Entrust splits at
                // each destination's limit and does not mutate real inventories.
                sources.Add(new(crystal?2001u:0u,crystal?(int)id-2:sources.Count,id,n,hq,size));
            }
            if(ids.Count>0)routes.Add(new(StorageRouting.Bags,StorageAutoRouting.AllRetainers,[],ids.ToArray(),
                Quality:hq?RetrievalQuality.HqOnly:RetrievalQuality.NqOnly,Amounts:requested));
        }
        Add(normal,false);
        Add(high,true);
        inventory[StorageRouting.Bags]=sources.ToArray();
        var rules=assignments==null?routes.ToArray():StorageAssignments.Apply(routes.ToArray(),assignments,inventory,category,presets);
        var projected=StorageAutoRouting.Entrust(new("Workshop capacity",0,rules),inventory,category);
        Dictionary<uint,int> Fit(bool hq)
        {
            var result=new Dictionary<uint,int>();
            foreach(var step in projected.Moves.Where(m=>m.Move.Source.Hq==hq))
            {
                var id=step.Move.Source.Item;
                result[id]=checked(result.GetValueOrDefault(id)+step.Move.Quantity);
            }
            return result;
        }
        bool assigned=sources.All(s=>rules.Any(r=>r.Items.Contains(s.Item) &&
            RetainerRetrieval.AllowsQuality(s.Hq,r.Quality) && (r.Destinations==null || r.Destinations.Length>0)));
        return new(Fit(false),Fit(true),assigned);
    }

    internal static bool ReadyPrefix(WorkshopArtisanBatch? wave,long remaining,long prior)=>
        wave!=null && wave.Space.Fits && remaining>0 && remaining<prior &&
        wave.Materials.Plan.Steps.Length>0 && wave.Materials.Plan.Missing.Length==0;

    // Only a clean partial finish can leave ordinary gains on the crafter.
    // An unresolved transfer, unassigned route or changed bag is not evidence of space pressure.
    internal static bool CapacityRemainder(IReadOnlyDictionary<uint,int> requested,
        IReadOnlyDictionary<uint,int> sent,int unmoved,int unassigned)
    {
        if(unassigned!=0 || unmoved<=0 || sent.Any(p=>p.Value<=0 || p.Value>requested.GetValueOrDefault(p.Key)))return false;
        long left=0;
        foreach(var (item,n) in requested)
        {
            int rest=n-sent.GetValueOrDefault(item);
            if(n<=0 || rest<0 || rest>0 && CrystalStorage.IsItem(item))return false;
            left+=rest;
        }
        return left==unmoved;
    }

    // Incoming purchases and the gathering plan already pay for their
    // own missing stacks. Do not subtract those slots a second time.
    internal static int KeepFree(int reserve,WorkshopSpace? first,int purchases)=>
        checked(Math.Max(reserve+1,first==null?0:first.Slots-first.MissingSlots)+purchases);

    internal static Load? Next(WorkshopAmounts selected,ChestStack[] slots,IReadOnlyDictionary<uint,int> bags,
        Func<uint,int> limit,int reserve,Func<uint,bool> canGather,int buffer=0,
        IReadOnlyDictionary<uint,uint>? other=null,long previous=long.MaxValue,ChestStack[]? storage=null,
        IReadOnlyDictionary<uint,int>? crystalLimits=null)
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
                if(crystalLimits!=null)goal=Math.Min(goal,crystalLimits.GetValueOrDefault(id));
                else if(storage!=null)goal=Math.Min(goal,CrystalStorage.Room(id,storage));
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
