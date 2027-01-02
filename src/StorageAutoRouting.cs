namespace EquinoxCompanion;
public static class StorageAutoRouting
{
    public const ulong AllRetainers=ulong.MaxValue-1;
    // Pure bag deposits are independent across retainers, but split bag stacks
    // still need their source quantities rebased after changing visit order.
    public static RoutedMove[] BatchEntrust(RoutedMove[] moves,ChestStack[] bags,ulong preferred=0)
    {
        if(moves.Any(m=>m.Withdraw||m.Internal))return moves;
        var sources=bags.ToDictionary(s=>(s.Container,s.Slot));
        var result=new List<RoutedMove>();
        foreach(var group in moves.GroupBy(m=>m.Retainer).OrderByDescending(g=>g.Key==preferred))
        foreach(var action in group){
            var move=action.Move;var key=(move.Source.Container,move.Source.Slot);
            if(!sources.TryGetValue(key,out var source)||source.Item!=move.Source.Item||source.Hq!=move.Source.Hq||move.Quantity<=0||source.Quantity<move.Quantity)
                throw new InvalidOperationException("Entrust source changed while grouping retainer visits.");
            result.Add(action with{Move=move with{Source=source}});
            sources[key]=source with{Quantity=source.Quantity-move.Quantity};
        }
        return result.ToArray();
    }
    public static StorageRoutingPlan Resolve(StorageRoutingPlan plan,IReadOnlyDictionary<ulong,ChestStack[]> inventory,Func<uint,uint> category)
    {
        // Dictionary order is the game's retainer order supplied by the caller.
        var allOwners=inventory.Keys.Where(x=>x!=0).ToArray();
        if(allOwners.Length==0)throw new ArgumentException("No retainer inventories available.");
        var resolved=new List<StorageRoute>();
        foreach(var rule in plan.Rules){
            if(rule.To!=AllRetainers){resolved.Add(rule);continue;}
            var owners=rule.Destinations?.Where(allOwners.Contains).Distinct().ToArray()??allOwners;
            if(owners.Length==0)continue;
            var groups=inventory.Where(x=>x.Key!=0&&(rule.From==StorageRouting.AllSources||rule.From==x.Key)).SelectMany(x=>x.Value.Select(s=>(Owner:x.Key,Stack:s)))
                .Where(x=>x.Stack.Item>0&&x.Stack.Quantity>0&&RetainerRetrieval.AllowsQuality(x.Stack.Hq,rule.Quality)&&(rule.AllItems||rule.Items.Contains(x.Stack.Item)||rule.Categories.Contains(category(x.Stack.Item))))
                .GroupBy(x=>x.Stack.Item);
            foreach(var group in groups){
                var existing=owners.Where(id=>inventory[id].Any(s=>s.Item==group.Key&&s.Quantity>0)).ToArray();
                // Regular organisation consolidates duplicates; it does not assign
                // a new category home or relocate unique stacks.
                if(rule.Destinations==null&&inventory.Where(x=>x.Key!=0).SelectMany(x=>x.Value).Count(s=>s.Item==group.Key&&s.Quantity>0&&RetainerRetrieval.AllowsQuality(s.Hq,rule.Quality))<2)continue;
                var to=existing.FirstOrDefault();
                if(to==0)to=owners.FirstOrDefault(id=>inventory[id].Any(s=>s.Container is >=10000 and <=10006&&s.CanDeposit&&s.Item==0));
                if(to==0)to=owners[0];
                // Existing partial stacks win, then assignment priority. The
                // transfer planner reports capacity that cannot be reached.
                resolved.Add(rule with{To=to,Categories=[],Items=[group.Key],AllItems=false,Destinations=rule.Destinations??existing});
            }
        }
        return plan with{Rules=resolved.ToArray()};
    }
    // Check every eligible retainer before reserving an empty slot. A stack
    // that fits the entire deposit wins, then the most room, then assignment order.
    private static (ulong Owner, ChestStack Slot, int Quantity)? EntrustTarget(
        ChestStack source, int amount, ulong[] eligible, Dictionary<ulong,List<ChestStack>> state,
        ulong previousHolder)
    {
        (ulong Owner, ChestStack Slot, int Quantity)? best = null;
        (ulong Owner, ChestStack Slot, int Quantity)? empty = null;
        var bestHome = -1;
        var crystal = CrystalStorage.IsItem(source.Item);
        foreach (var id in eligible)
        {
            var home = 0;
            ChestStack? spare = null;
            foreach (var slot in state[id])
            {
                if (crystal ? slot.Container != 12001 || !CrystalStorage.CanReceive(source, slot)
                            : slot.Container is < 10000 or > 10006) continue;
                if (slot.Item == source.Item && slot.Quantity > 0)
                {
                    home = Math.Max(home, slot.Hq == source.Hq ? 2 : 1);
                    if (slot.Hq != source.Hq || !slot.CanDeposit) continue;
                    var take = Math.Min(amount, slot.Limit - slot.Quantity);
                    if (take <= 0) continue;
                    if (take == amount) return (id, slot, take);
                    if (best == null || take > best.Value.Quantity) best = (id, slot, take);
                }
                else if (spare == null && slot.CanDeposit && slot.Quantity == 0 &&
                         (crystal ? slot.Limit > 0 : slot.Item == 0)) spare = slot;
            }
            // Keep overflow with the retainer we just filled when possible.
            if (id == previousHolder) home = 3;
            if (spare != null && home > bestHome)
            {
                bestHome = home;
                empty = (id, spare, Math.Min(amount, crystal ? spare.Limit : source.Limit));
            }
        }
        return best ?? empty;
    }

    public static RoutingResult Entrust(StorageRoutingPlan plan,IReadOnlyDictionary<ulong,ChestStack[]> inventories,Func<uint,uint> category)
    {
        var state=inventories.ToDictionary(x=>x.Key,x=>x.Value.ToList());
        if(!state.ContainsKey(0))throw new ArgumentException("Player inventory is required.");
        var owners=state.Keys.Where(x=>x!=0).ToArray();var moves=new List<RoutedMove>();var remaining=0;
        var spent=new Dictionary<(int Rule,uint Item),int>();var kept=new Dictionary<(uint Item,bool Hq),int>();
        var lastHolder = new Dictionary<(uint Item, bool Hq), ulong>();
        foreach(var original in inventories[0].Where(s=>s.Item>0&&s.Quantity>0)){
            var ruleIndex=Array.FindIndex(plan.Rules,r=>(r.From==0||r.From==StorageRouting.AllSources)&&RetainerRetrieval.AllowsQuality(original.Hq,r.Quality)&&
                (r.Duplicates?(r.Items.Length==0||r.Items.Contains(original.Item))&&owners.Any(id=>(r.To==AllRetainers||r.To==id)&&(r.Destinations==null||r.Destinations.Contains(id))&&inventories[id].Any(s=>s.Item==original.Item&&s.Hq==original.Hq&&s.Quantity>0)):(r.AllItems||r.Items.Contains(original.Item)||r.Categories.Contains(category(original.Item)))));
            if(ruleIndex<0)continue;var rule=plan.Rules[ruleIndex];
            var keepKey=(original.Item,original.Hq);var keep=Math.Min(original.Quantity,Math.Max(0,plan.KeepInBags-kept.GetValueOrDefault(keepKey)));kept[keepKey]=kept.GetValueOrDefault(keepKey)+keep;
            var amount=original.Quantity-keep;var amountKey=(ruleIndex,original.Item);
            if(rule.Amounts!=null)amount=Math.Min(amount,Math.Max(0,rule.Amounts.GetValueOrDefault(original.Item)-spent.GetValueOrDefault(amountKey)));
            // Reserve this allowance even if blocked, so later quality/stacks cannot exceed the requested total.
            spent[amountKey]=spent.GetValueOrDefault(amountKey)+amount;
            if (amount == 0) continue;
            var eligible = (rule.Destinations ?? owners)
                .Where(id => id != StorageRouting.Bags && state.ContainsKey(id) && (rule.To == AllRetainers || rule.To == id))
                .Where(id => !rule.Duplicates || inventories[id].Any(s =>
                    s.Item == original.Item && s.Hq == original.Hq && s.Quantity > 0))
                .Distinct().ToArray();
            while(amount>0){
                var source=state[0].First(s=>s.Container==original.Container&&s.Slot==original.Slot);
                if (EntrustTarget(source, amount, eligible, state, lastHolder.GetValueOrDefault(keepKey)) is not { Quantity: > 0 } target)
                {
                    remaining += amount;
                    break;
                }
                var qty = target.Quantity;
                lastHolder[keepKey] = target.Owner;
                moves.Add(new(target.Owner,new(source,target.Slot,qty),false));
                var si=state[0].FindIndex(s=>s.Container==source.Container&&s.Slot==source.Slot);var di=state[target.Owner].FindIndex(s=>s.Container==target.Slot.Container&&s.Slot==target.Slot.Slot);
                var left=source.Quantity-qty;state[0][si]=left==0&&source.Item>19?source with{Item=0,Quantity=0,Hq=false,Limit=0}:source with{Quantity=left};
                state[target.Owner][di]=target.Slot with{Item=source.Item,Hq=source.Hq,Quantity=target.Slot.Quantity+qty,Limit=target.Slot.Item==0?source.Limit:target.Slot.Limit};amount-=qty;
            }
        }
        return new(moves.ToArray(),remaining);
    }
}
