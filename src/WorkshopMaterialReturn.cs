namespace EquinoxCompanion;

// Quantity to leave in the player's bags, tracked separately for each quality.
public sealed record WorkshopMaterialFloor(uint Item,int Nq,int Hq);

internal static class WorkshopMaterialReturn
{
    private static Dictionary<uint,WorkshopMaterialFloor> Index(WorkshopMaterialFloor[] floors)
    {
        var map=new Dictionary<uint,WorkshopMaterialFloor>();
        foreach(var floor in floors)
            if(floor==null || floor.Item==0 || floor.Nq<0 || floor.Hq<0 || !map.TryAdd(floor.Item,floor))
                throw new InvalidOperationException("Invalid workshop material counts. Review the saved batch.");
        return map;
    }

    // Save only quantities. On retry the Organizer chooses live slots again.
    internal static WorkshopMaterialFloor[] Snapshot(WorkshopMaterialFloor[] floors,ChestStack[] bags)
    {
        var counts=bags.Where(s=>s.Item!=0).GroupBy(s=>(s.Item,s.Hq))
            .ToDictionary(g=>g.Key,g=>g.Sum(s=>s.Quantity));
        return Index(floors).Keys.Select(id=>new WorkshopMaterialFloor(id,
            counts.GetValueOrDefault((id,false)),counts.GetValueOrDefault((id,true)))).ToArray();
    }

    // Organizer reports a cumulative count for this one quality pass. Always
    // start at the pass baseline so repeated ticks cannot credit a move twice.
    internal static WorkshopMaterialFloor[] Receipts(WorkshopMaterialFloor[] before,bool high,
        IReadOnlyDictionary<uint,int> requested,IReadOnlyDictionary<uint,int> confirmed)
    {
        var totals=Index(before);
        foreach(var (id,n) in confirmed){
            if(id==0 || n<=0 || n>requested.GetValueOrDefault(id))
                throw new InvalidOperationException("Unexpected workshop deposit receipt. Check the last transfer.");
            var prior=totals.GetValueOrDefault(id)??new WorkshopMaterialFloor(id,0,0);
            totals[id]=high?prior with{Hq=checked(prior.Hq+n)}:prior with{Nq=checked(prior.Nq+n)};
        }
        return totals.Values.ToArray();
    }

    internal static Dictionary<uint,int> ResumeDeposits(WorkshopBatchCheckpoint saved,ChestStack[] bags)
    {
        if(!saved.SplitReturning || !saved.SplitPreparation || saved.Stage!="Review" ||
            saved.FollowUp!=WorkshopBatchFollowUp.Artisan || saved.Outputs is not {Length:>0} ||
            saved.MaterialFloors is not {Length:>0} || saved.SplitReturnStock is not {Length:>0} ||
            saved.SplitDeposited==null)
            throw new InvalidOperationException("Incomplete workshop storage record. Review this load.");
        var floors=Index(saved.MaterialFloors);
        var start=Index(saved.SplitReturnStock);
        var moved=Index(saved.SplitDeposited);
        if(start.Count!=floors.Count || moved.Keys.Any(id=>!floors.ContainsKey(id)) ||
            saved.Outputs.Any(e=>e.Quantity<=0 || !start.TryGetValue(e.ItemId,out var stock) ||
                (long)stock.Nq+stock.Hq<e.Quantity))
            throw new InvalidOperationException("The original workshop outputs could not be verified.");
        foreach(var live in Snapshot(saved.MaterialFloors,bags)){
            var floor=floors[live.Item];
            var receipt=moved.GetValueOrDefault(live.Item);
            int nq=receipt?.Nq??0,hq=receipt?.Hq??0;
            if(!start.TryGetValue(live.Item,out var first) ||
                first.Nq-nq!=live.Nq || first.Hq-hq!=live.Hq ||
                nq>0 && live.Nq<floor.Nq || hq>0 && live.Hq<floor.Hq)
                throw new InvalidOperationException("Bags differ from confirmed workshop deposits. Verify the last transfer before resuming.");
        }
        return moved.ToDictionary(p=>p.Key,p=>checked(p.Value.Nq+p.Value.Hq));
    }

    internal static WorkshopMaterialFloor[] Reserve(WorkshopMaterialFloor[] prior,ChestStack[] bags,
        WorkshopAmounts amounts,bool turnIn)
    {
        var floors=Index(prior);
        var held=bags.Where(s=>s.Item!=0).GroupBy(s=>(s.Item,s.Hq))
            .ToDictionary(g=>g.Key,g=>g.Sum(s=>s.Quantity));
        // Reviews can add a new top-up ingredient or drop one already crafted.
        // Never overwrite an earlier count with the stock we just withdrew.
        foreach(var row in amounts.Plan.Rows)
            if((row.Required>0 || row.CraftQuantity>0 || row.RequestedQuantity>0) && row.ItemId!=0)
                floors.TryAdd(row.ItemId,new(row.ItemId,held.GetValueOrDefault((row.ItemId,false)),
                    held.GetValueOrDefault((row.ItemId,true))));

        if(turnIn)
        {
            // Only the final allocation commits existing stock to direct turn-ins.
            // A project can ask for several sizes of the same material.
            foreach(var group in amounts.Qualities.GroupBy(p=>p.Key.Item))
            {
                var id=group.Key;
                if(!floors.TryGetValue(id,out var floor))continue;
                int Keep(bool hq,int previous)
                {
                    int planned=group.Sum(p=>checked(p.Key.Set*p.Value.Count(high=>high==hq)));
                    return Math.Min(previous,Math.Max(0,held.GetValueOrDefault((id,hq))-planned));
                }
                floors[id]=new(id,Keep(false,floor.Nq),Keep(true,floor.Hq));
            }
        }
        return floors.Values.ToArray();
    }

    internal static Dictionary<uint,int> Amounts(WorkshopMaterialFloor[] floors,ChestStack[] bags,
        bool hq,IReadOnlySet<uint> excluded)
    {
        var reserved=Index(floors);
        var result=new Dictionary<uint,int>();
        foreach(var stacks in bags.Where(s=>s.Hq==hq).GroupBy(s=>s.Item))
        {
            uint id=stacks.Key;
            if(!reserved.TryGetValue(id,out var floor) || excluded.Contains(id) ||
                CrystalStorage.IsItem(id) || WorkshopFrames.IsFrame(id))continue;
            // The transfer targets a quantity, not a particular slot. Never mix
            // a protected copy into a transfer of the same item and quality.
            if(stacks.Any(s=>!s.CanDeposit || s.Quantity<=0 || s.Container>3))continue;
            int surplus=stacks.Sum(s=>s.Quantity)-(hq?floor.Hq:floor.Nq);
            if(surplus>0)result.Add(id,surplus);
        }
        return result;
    }

    // A skipped stack (bound, mixed, or excluded) generates no movement and
    // no transfer error. A split load still owes its confirmed new outputs.
    internal static bool OutputsStored(WorkshopMaterialFloor[] floors,RetrievalEntry[] outputs,
        ChestStack[] bags,IReadOnlyDictionary<uint,int> moved)
    {
        if(outputs.Length==0)return false;
        var reserved=Index(floors);
        var held=bags.Where(s=>s.Item!=0).GroupBy(s=>(s.Item,s.Hq))
            .ToDictionary(g=>g.Key,g=>g.Sum(s=>s.Quantity));
        foreach(var output in outputs){
            uint id=output.ItemId;
            if(!reserved.TryGetValue(id,out var floor) ||
                held.GetValueOrDefault((id,false))>floor.Nq || held.GetValueOrDefault((id,true))>floor.Hq ||
                moved.GetValueOrDefault(id)<output.Quantity-floor.Nq-floor.Hq)return false;
        }
        return true;
    }

    // The saved pre-transfer snapshot must reconcile down to the quality.
    // A retained output must be an eligible surplus, never protected stock.
    internal static bool OutputsAccounted(WorkshopBatchCheckpoint saved,ChestStack[] bags,
        IReadOnlyDictionary<uint,int> confirmed,IReadOnlySet<uint> excluded,int kept)
    {
        if(kept<=0)return false;
        var moved=ResumeDeposits(saved,bags);
        if(moved.Count!=confirmed.Count || moved.Any(p=>confirmed.GetValueOrDefault(p.Key)!=p.Value))return false;
        var normal=Amounts(saved.MaterialFloors,bags,false,excluded);
        var high=Amounts(saved.MaterialFloors,bags,true,excluded);
        if((long)normal.Values.Sum()+high.Values.Sum()!=kept)return false;
        var floors=Index(saved.MaterialFloors);
        foreach(var output in saved.Outputs)
        {
            var id=output.ItemId;
            var floor=floors[id];
            if(excluded.Contains(id) || WorkshopFrames.IsFrame(id) || CrystalStorage.IsItem(id) ||
                (long)moved.GetValueOrDefault(id)+normal.GetValueOrDefault(id)+high.GetValueOrDefault(id) <
                    (long)output.Quantity-floor.Nq-floor.Hq)return false;
        }
        return true;
    }

    internal static bool Confirmed(IReadOnlyDictionary<uint,int> requested,
        IReadOnlyDictionary<uint,int> moved,IReadOnlyDictionary<uint,int> remaining)
    {
        if(moved.Keys.Any(id=>!requested.ContainsKey(id)) ||
            remaining.Keys.Any(id=>!requested.ContainsKey(id)))return false;
        foreach(var (id,count) in requested)
        {
            int sent=moved.GetValueOrDefault(id);
            if(id==0 || count<=0 || sent<0 || sent>count || remaining.GetValueOrDefault(id)!=count-sent)
                return false;
        }
        return true;
    }
}
