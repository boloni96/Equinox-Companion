namespace EquinoxCompanion;

// Use item IDs for physical stacks and component IDs only for voyage moves.
// Cached pages may rule out a visit, but only a live survey can supply a slot.
internal static class SubmarinePartCopies
{
    internal readonly record struct Tip(uint Item,uint Source,uint Index,bool Shown,bool Binding);
    // ItemDetail inventories 48..51 correspond to the four ordinary bags.
    // Some menus only provide the rendered item header. Accept that only
    // after a fresh appearance of the exact named item and binding label.
    internal static bool BoundTip(uint item,Tip before,Tip tip,IReadOnlyList<ChestStack> copies)
    {
        if(!tip.Shown || tip.Item!=item || item==0 || before==tip)return false;
        if(tip.Source is >=48 and <=51){
            if(before.Item==tip.Item && before.Source==tip.Source && before.Index==tip.Index && before.Shown)return false;
            return copies.Any(s=>s.Item==item && s.Container==tip.Source-48 && s.Slot==tip.Index &&
                Single(s) && !s.CanDeposit);
        }
        return tip.Shown && tip.Binding && (!before.Shown || before.Item!=item || !before.Binding) &&
            copies.Any(s=>s.Container<4 && s.Item==item && Single(s) && !s.CanDeposit);
    }

    internal static bool Single(ChestStack s)=>s.Item!=0 && s.Quantity==1 && !s.Hq;
    internal static bool Mixed(IEnumerable<ChestStack> bags,uint item)
    {
        bool plain=false,bound=false;
        foreach(var s in bags.Where(s=>s.Container<4 && s.Item==item && Single(s))){
            if(s.CanDeposit)plain=true;
            else bound=true;
        }
        return bound && plain;
    }

    // Existing bag targets cover mandatory stock. Only use space LEFT after
    // those withdrawals to replace a tradable copy for a confirmed job.
    internal static void PreferBound(Dictionary<uint,int> goals,IReadOnlyDictionary<uint,int> required,
        IReadOnlyList<ChestStack> bags,IReadOnlyList<ChestStack> stock,int room)
    {
        foreach(var (item,count) in required.ToArray()){
            if(room<=0)return;
            if(item==0 || item==SubmarineKits.Credit || count<=0)continue;
            int held=0,bound=0;
            foreach(var s in bags.Where(s=>s.Container<4 && s.Item==item && Single(s))){
                held++;
                if(!s.CanDeposit)bound++;
            }
            int incoming=Math.Max(0,goals.GetValueOrDefault(item)-held);
            if(held==bound || bound+incoming>=count)continue;
            int available=stock.Count(s=>s.Container is >=20000 and <=20004 && s.Item==item && Single(s) && !s.CanDeposit);
            int extra=Math.Min(room,Math.Min(available-incoming,count-bound-incoming));
            if(extra<=0)continue;
            goals[item]=held+incoming+extra;
            room-=extra;
        }
    }

    internal static bool PreferVisit(IEnumerable<uint> requested,ChestStack[] bags,Func<uint,bool> possible)
    {
        if(!bags.Any(b=>b.Container<4 && b.Item==0))return false;
        foreach(var g in requested.Where(id=>id!=0 && id!=SubmarineKits.Credit).GroupBy(id=>id)){
            var matching=bags.Where(s=>s.Container<4 && s.Item==g.Key && Single(s)).ToArray();
            if(matching.Any(s=>s.CanDeposit) && matching.Count(s=>!s.CanDeposit)<g.Count() && possible(g.Key))
                return true;
        }
        return false;
    }

    // Plan against all readable pages at once. Tab order must not let an
    // earlier tradable satisfy the goal before the bound slot is visited.
    internal static ChestStack[] Sources(IReadOnlyDictionary<uint,int> goals,
        IEnumerable<ChestStack> stock,IReadOnlyList<ChestStack> bags)
    {
        var selected=new List<ChestStack>();
        var byItem=stock.Where(s=>s.Container is >=20000 and <=20004 &&
            goals.ContainsKey(s.Item) && s.Quantity>0 && !s.Hq).ToLookup(s=>s.Item);
        foreach(var (item,goal) in goals){
            int left=goal-bags.Where(b=>b.Container<4 && b.Item==item && !b.Hq).Sum(b=>b.Quantity);
            foreach(var s in byItem[item].OrderBy(s=>s.CanDeposit).ThenBy(s=>s.Container).ThenBy(s=>s.Slot)){
                if(left<=0)break;
                if(s.Item!=SubmarineKits.Credit && !Single(s))continue;
                selected.Add(s);
                left-=s.Quantity;
            }
            if(left>0)throw new InvalidOperationException("Submarine stock changed. Check the FC chest before withdrawing.");
        }
        return selected.ToArray();
    }

    // An outgoing component becomes available immediately after that step.
    // A part just taken off the other sub should never trigger a new pickup.
    internal static Dictionary<ushort,int> StartingCopies(IEnumerable<VoyageFit> moves)
    {
        var held=new Dictionary<ushort,int>();
        var need=new Dictionary<ushort,int>();
        foreach(var move in moves){
            int available=held.GetValueOrDefault(move.To);
            if(available>0)held[move.To]=available-1;
            else need[move.To]=need.GetValueOrDefault(move.To)+1;
            held[move.From]=held.GetValueOrDefault(move.From)+1;
        }
        return need;
    }
}
