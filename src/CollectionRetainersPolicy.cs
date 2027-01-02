namespace EquinoxCompanion;

internal static class CollectionRetainersPolicy
{
    // A donor can give its bags or try the next storage source. Main still
    // needs actual room, so a blocked deposit must retain its normal pause.
    internal static bool SkipLockedPublicBell(bool entrust,int estatesChecked,bool? unlocked,
        bool idle,ulong bell,int confirmed,bool hasOperation) =>
        !entrust && estatesChecked==2 && unlocked==false && idle && bell==0 && confirmed==0 && !hasOperation;

    internal static ulong[] Withdrawals(IReadOnlyDictionary<ulong,int> live,Func<ChestStack[],DeliveryItem[]> select,
        Func<ulong[],Dictionary<ulong,ChestStack[]>> recorded)
    {
        var empty=live.Where(x=>x.Value==0).Select(x=>x.Key).ToArray();
        if(empty.Length==0)return live.Keys.ToArray();
        // ItemCount only covers ordinary slots. Run the donor's exact plan
        // filter on crystal IDs, including its quality and exclusion rules.
        var probes=Enumerable.Range(0,18).Select(i=>new ChestStack(12001,i,(uint)i+2,1,false,9999)).ToArray();
        var crystals=select(probes).Where(x=>!x.Hq && x.Quantity>0 && CrystalStorage.IsItem(x.ItemId))
            .Select(x=>x.ItemId).ToHashSet();
        var hints=crystals.Count==0?null:recorded(empty);
        return live.Where(x=>StorageVisit.CheckWithdrawal(x.Value,crystals,hints?.GetValueOrDefault(x.Key)))
            .Select(x=>x.Key).ToArray();
    }

    internal static Dictionary<ulong,ChestStack[]> DepositHints(ulong[] homes,IReadOnlyDictionary<ulong,int> live,
        DeliveryItem[] wanted,Func<ulong[],Dictionary<ulong,ChestStack[]>> recorded,Func<ChestStack[]> emptySlots)
    {
        // Empty homes remain valid destinations. Their ordinary slots cannot
        // merge an existing stack, so no scouting visit is needed.
        if(wanted.Any(i=>i.Quantity>0 && CrystalStorage.IsItem(i.ItemId)))return recorded(homes);
        var check=homes.Where(id=>live.GetValueOrDefault(id,-1)!=0).ToArray();
        var hints=check.Length==0?new Dictionary<ulong,ChestStack[]>():recorded(check);
        foreach(var id in homes)
            if(live.GetValueOrDefault(id,-1)==0)hints[id]=emptySlots();
        return hints;
    }

    // Resolve against the live roster. Organizer's explicit item and plan assignments
    // take priority over broad category rules, including when a home is unavailable.
    internal static Dictionary<ulong,HashSet<uint>> Homes(ChestStack[] bags,DeliveryItem[] requested,
        ulong[] retainers,RetainerAssignment[] assignments,Func<uint,uint> category,IReadOnlyList<RetrievalPreset> plans)
    {
        var inventory=retainers.Where(id=>id!=0).Distinct().ToDictionary(id=>id,_=>Array.Empty<ChestStack>());
        inventory[StorageRouting.Bags]=bags;
        var wanted=requested.Where(i=>i.Quantity>0).Select(i=>i.ItemId).Distinct().ToArray();
        var rules=StorageAssignments.Apply([new(StorageRouting.Bags,StorageAutoRouting.AllRetainers,[],wanted)],
            assignments,inventory,category,plans);
        return rules.SelectMany(r=>(r.Destinations??[]).Where(id=>id!=0).Select(id=>(id,item:r.Items.Single())))
            .GroupBy(x=>x.id).ToDictionary(g=>g.Key,g=>g.Select(x=>x.item).ToHashSet());
    }

    // The controller applies Keep, plan caps and previous receipts before each call.
    // A null filter means withdrawal. An empty set never authorizes entrusting.
    internal static ChestMove? Next(ChestStack[] source,ChestStack[] destination,DeliveryItem[] requested,
        IReadOnlySet<uint>? assigned,out bool blocked)
    {
        blocked=false;
        foreach(bool hq in new[]{false,true})
        {
            var amounts=requested.Where(i=>i.Hq==hq && i.Quantity>0 && (assigned==null || assigned.Contains(i.ItemId)))
                .ToDictionary(i=>i.ItemId,i=>i.Quantity);
            if(amounts.Count==0)continue;
            var eligible=source.Where(s=>s.CanDeposit && s.Item!=0 && s.Quantity>0 && s.Hq==hq && amounts.ContainsKey(s.Item)).ToArray();
            if(eligible.Length==0)continue;
            var move=ChestTransferPlanner.Send(eligible,destination,amounts,hq?RetrievalQuality.HqOnly:RetrievalQuality.NqOnly);
            if(move!=null){blocked=false;return move;}
            blocked=true;
        }
        return null;
    }
}

// Scoped to one bell visit. Recorded inventories may contain virtual positions.
// They can choose a retainer to open, never the slots used for a transfer.
internal sealed class CollectionEntrustRoute(Dictionary<ulong,ChestStack[]> recorded)
{
    private readonly HashSet<ulong> inspected=[];
    private readonly Dictionary<(uint Item,bool Hq),ulong> lastHolder=[];

    internal void Confirmed(ulong owner,ChestMove move)=>
        lastHolder[(move.Source.Item,move.Source.Hq)]=owner;

    internal (ulong Owner,ChestMove? Move) Next(ulong[] retainers,ChestStack[] bags,DeliveryItem[] requested,
        RetainerAssignment[] assignments,Func<uint,uint> category,IReadOnlyList<RetrievalPreset> plans,
        ulong active=0,ChestStack[]? live=null)
    {
        if(active!=0)
        {
            if(live==null || !retainers.Contains(active))
                throw new InvalidOperationException("Missing live retainer inventory for collection.");
            recorded[active]=live;
            inspected.Add(active);
        }
        var inventory=retainers.Where(id=>id!=0).Distinct()
            .ToDictionary(id=>id,id=>recorded.GetValueOrDefault(id)??Array.Empty<ChestStack>());
        inventory[StorageRouting.Bags]=bags.Where(s=>s.CanDeposit && s.Item!=0 && s.Quantity>0 && s.Limit>0).ToArray();

        StorageRoute Rule(bool hq)
        {
            var amounts=requested.Where(i=>i.Hq==hq && i.Quantity>0).ToDictionary(i=>i.ItemId,i=>i.Quantity);
            return new(StorageRouting.Bags,StorageAutoRouting.AllRetainers,[],amounts.Keys.ToArray(),
                Quality:hq?RetrievalQuality.HqOnly:RetrievalQuality.NqOnly,Amounts:amounts);
        }
        var rules=StorageAssignments.Apply([Rule(false),Rule(true)],assignments,inventory,category,plans);
        var eligible=rules.SelectMany(r=>r.Destinations??[]).Where(id=>id!=0).Distinct().ToArray();
        if(eligible.Length==0)return default;

        // The planner normally carries the last holder through a split. Preserve
        // that overflow preference across replans after a confirmed deposit.
        for(int i=0;i<rules.Length;i++)
        {
            var rule=rules[i];
            var key=(rule.Items.Single(),rule.Quality==RetrievalQuality.HqOnly);
            if(lastHolder.TryGetValue(key,out var previous) && rule.Destinations is {} owners)
                rules[i]=rule with{Destinations=owners.OrderByDescending(id=>id==previous).ToArray()};
        }
        var moves=StorageAutoRouting.Entrust(new("Collection",0,rules),inventory,_=>0).Moves;
        // Later steps can depend on simulated inventory changes. Only consider
        // actions whose source and destination still exist exactly as planned.
        var ready=moves.Where(m=>inventory[StorageRouting.Bags].Contains(m.Move.Source) &&
            inventory[m.Retainer].Contains(m.Move.Destination)).ToArray();
        var best=ready.FirstOrDefault(m=>m.Retainer==active && m.Move.Destination.Quantity>0)
            ??ready.FirstOrDefault(m=>m.Move.Destination.Quantity>0);
        if(best==null)
        {
            // Check unrecorded homes for merges before opening a fresh stack.
            var unknown=eligible.FirstOrDefault(id=>!recorded.ContainsKey(id));
            if(unknown!=0)return (unknown,null);
            best=ready.FirstOrDefault(m=>m.Retainer==active)??ready.FirstOrDefault();
        }
        // If all recorded homes look full, check each once against live stock.
        if(best==null)return (eligible.FirstOrDefault(id=>!inspected.Contains(id)),null);
        return (best.Retainer,best.Retainer==active?best.Move:null);
    }
}
