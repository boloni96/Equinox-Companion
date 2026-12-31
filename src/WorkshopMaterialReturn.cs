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
