namespace EquinoxCompanion;

internal static class CollectionRetainersPolicy
{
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
