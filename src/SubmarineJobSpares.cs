using A = EquinoxCompanion.SubmarineJobOptimizer;
using X = EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

// Component row IDs (not Item IDs). Only ordinary local swap spares can change
// identity. Dedicated stock is excluded from both the search and its receipts.
internal static class SubmarineJobSpares
{
    internal static uint Flag(ushort id) => id is >= 1 and <= 20 ? 1u << id : 0;

    // A preview has accessible chest counts. A live comparison has bag
    // counts and a receipt for the physical copies left behind. The receipt
    // never expands the set of parts that can be fitted from bags.
    private static bool Covered(A.Stock stock, ushort id, int delta, bool live, int farmer=0)
    {
        int extra = stock.ConfirmedSpareStock?[id] ?? (live ? 0 : stock.Chest[id]);
        return stock.Bags[id] + delta + extra > (stock.HeldForGil?[id] ?? 0) + farmer;
    }

    // The source list is scoped to a single visit, with hard commitments
    // excluded and each confirmed pickup removed by its physical slot.
    internal static int[] Remaining(IEnumerable<ChestStack> stock, IReadOnlyDictionary<uint,ushort> ids,
        A.Stock bags, Func<uint,bool> verified)
    {
        var counts = new int[41];
        var seen = new HashSet<(uint,int)>();
        foreach (var s in stock)
        {
            if (s.Container is <20000 or >20004 || !SubmarinePartCopies.Single(s) ||
                !ids.TryGetValue(s.Item,out var id) || (bags.LocalSpares & Flag(id)) == 0 ||
                !seen.Add((s.Container,s.Slot)) || !verified(s.Container)) continue;
            counts[id]++;
        }
        for (ushort id=1; id<=20; id++)
            counts[id]=Math.Max(0,counts[id]-(bags.Owed?[id]??0));
        return counts;
    }

    // Scoped to one operator's workshop run. A finished, empty parts search
    // can avoid another speculative visit. It never authorizes a withdrawal.
    internal sealed class PartCheck
    {
        private DateTimeOffset? emptyAt;
        internal int Read { get; private set; }
        internal void Finish(DateTimeOffset now, int read, IEnumerable<uint> seen, Func<ushort,uint> item)
        {
            emptyAt = null;
            Read = read;
            if (read <= 0) return;
            var found = seen.ToHashSet();
            for (ushort id = 1; id <= 40; id++)
            {
                uint key = item(id);
                if (key == 0 || found.Contains(key)) return;
            }
            emptyAt = now;
        }
        internal bool JustChecked(DateTimeOffset now) => emptyAt is {} at &&
            now >= at && now - at < TimeSpan.FromSeconds(60);
    }

    internal static A.Stock Inventory(int[] held, int[] committed, uint local, bool loose,
        int[]? claims=null,int[]? protectedCounts=null)
    {
        var free = new int[41];
        var owed = new int[41];
        int[]? due=null,hard=null;
        if(loose && claims!=null && protectedCounts!=null){due=new int[41];hard=new int[41];}
        for (int id = 1; id <= 40; id++)
        {
            free[id] = Math.Max(0, held[id] - committed[id]);
            owed[id] = Math.Max(0, committed[id] - held[id]);
            if(due==null || claims![id]<=0)continue;
            int keep=protectedCounts![id];
            free[id]=Math.Max(free[id],Math.Min(claims[id],Math.Max(0,held[id]-keep)));
            due[id]=Math.Max(0,claims[id]-free[id]);
            hard![id]=Math.Max(0,keep-held[id]);
            // Copies released from a bag commitment must not be released a
            // second time when the FC chest is inspected.
            owed[id]=Math.Max(0,committed[id]-held[id]+free[id]);
        }
        return new(free, new int[41], 0, loose) { LocalSpares = local, Owed = owed,LocalDue=due,HardDue=hard };
    }

    // A candidate must still fit as a temporary component with the OTHER
    // components of the finished builds, including partners outside this pair.
    private static bool Compatible(A.Request q, A.Change change, ushort spare, int home)
    {
        int slot = (spare + 1) % 4;
        bool Fits(A.Vessel boat)
        {
            var parts = (home & (1 << boat.Slot)) == 0 ? boat.Parts :
                boat.Slot == q.Gil.Slot ? change.Gil.Parts :
                boat.Slot == q.Level.Slot ? change.Level.Parts : boat.Parts;
            int room = boat.Rank.Capacity;
            for (int i = 0; i < 4; i++)
            {
                var id = i == slot ? spare : parts[i];
                var part = q.Data.Parts[id];
                if (part.Id != id || part.Rank > boat.Rank.Rank || (room -= part.Cost) < 0) return false;
            }
            return true;
        }
        if (!Fits(q.Gil) || (q.Level.Slot != q.Gil.Slot && !Fits(q.Level))) return false;
        foreach (var boat in q.Fleet)
            if (boat.Slot != q.Gil.Slot && boat.Slot != q.Level.Slot && !Fits(boat)) return false;
        return true;
    }

    // Net moves matter. A borrowed placeholder returns to its source, and a
    // component passed straight to the partner never becomes a spare.
    internal static A.Change? Protect(A.Request q, A.Change change)
    {
        var stock = q.Items;
        if (stock.LocalSpares == 0) return change;
        int home = change.Linked ? 15 : q.Home;
        Span<int> delta = stackalloc int[41];
        delta.Clear();
        foreach (var move in change.Moves)
        {
            if ((home & (1 << move.Slot)) == 0) continue;
            delta[move.From]++;
            delta[move.To]--;
        }
        Dictionary<ushort, ushort>? replacements = null;
        int AwaitingGil(ushort part)
        {
            int slot=(part+1)%4;
            return q.GilPriority!=0 && (home&(1<<q.Gil.Slot))==0 &&
                q.Gil.Parts[slot]!=part && change.Gil.Parts[slot]==part ? 1 : 0;
        }
        for (ushort id = 1; id <= 20; id++)
        {
            if ((stock.LocalSpares & Flag(id)) == 0 || delta[id] >= 0 || Covered(stock,id,delta[id],false,AwaitingGil(id))) continue;
            ushort chosen = 0;
            // Prefer the removed part. A spare already protected in bags for
            // this component type can also cover both local reservations.
            for (int pass = 0; pass < 2 && chosen == 0; pass++)
            for (ushort candidate = X.Shark((id + 1) % 4); candidate <= 20; candidate += 4)
            {
                if (pass == 0 ? delta[candidate] <= 0 : (stock.LocalSpares & Flag(candidate)) == 0) continue;
                if (stock.Bags[candidate] + delta[candidate] <=
                    (stock.Owed?[candidate] ?? 0) + (stock.HeldForGil?[candidate] ?? 0) + AwaitingGil(candidate)) continue;
                if (!Compatible(q, change, candidate, home)) continue;
                chosen = candidate;
                break;
            }
            if (chosen == 0) return null;
            (replacements ??= [])[id] = chosen;
        }
        return replacements == null ? change : change with { Replacements = replacements };
    }

    // Recheck current commitments just before the first actual fitting. The
    // exchange stage separately verifies exact bag counts and installed parts.
    internal static bool CanStart(A.Stock stock, VoyageExchange plan)
    {
        Span<int> delta = stackalloc int[41];
        delta.Clear();
        foreach (var move in plan.Moves)
        {
            delta[move.From]++;
            delta[move.To]--;
        }
        for (ushort id = 1; id <= 40; id++)
        {
            if (delta[id] >= 0) continue;
            int left = stock.Bags[id] + delta[id];
            if (left < (stock.HeldForGil?[id] ?? 0)) return false;
            if (plan.SpareChanges == null || !plan.SpareChanges.TryGetValue(id, out var spare))
            {
                if ((stock.LocalSpares & Flag(id)) != 0 && !Covered(stock,id,delta[id],true)) return false;
                continue;
            }
            if (Flag(spare) == 0 || spare % 4 != id % 4 || spare == id ||
                stock.Bags[spare] + delta[spare] <=
                    (stock.Owed?[spare] ?? 0) + (stock.HeldForGil?[spare] ?? 0)) return false;
        }
        return true;
    }

    internal static uint[]? Confirm(VoyageExchange plan, int stage, A.Stock current,
        uint[] previous, Func<ushort, uint> item)
    {
        if (stage != plan.Moves.Length || plan.SpareChanges is not { Count: > 0 } changes) return null;
        var next = previous.ToHashSet();
        foreach (var (old, replacement) in changes)
        {
            if (Flag(old) == 0 || Flag(replacement) == 0 || old == replacement || old % 4 != replacement % 4 ||
                item(old) == 0 || item(replacement) == 0 || current.Bags[replacement] <= 0 ||
                !plan.Stock.ContainsKey(replacement) || !plan.Moves.Any(m => m.To == old)) return null;
            next.Remove(item(old));
            next.Add(item(replacement));
        }
        return next.Order().ToArray();
    }
}
