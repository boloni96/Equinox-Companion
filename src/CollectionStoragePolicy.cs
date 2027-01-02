namespace EquinoxCompanion;

[Flags]
internal enum CollectionStorageSource
{
    None = 0, Armoury = 1, Saddlebag = 2, PremiumSaddlebag = 4,
    FcChest = 8, Indoor = 16, Outdoor = 32
}

internal enum SaddlebagAction { Wait, Open, Read, Skip }

// Both saddlebag types share the same window. Some donors cannot open it at all.
// Count only time in which the character is ready to open inventory.
internal sealed class CollectionSaddlebagAccess
{
    private DateTimeOffset? requested;
    private bool retried;

    internal SaddlebagAction Observe(bool visible, bool busy, DateTimeOffset now)
    {
        if (visible || busy)
        {
            requested = null;
            retried = false;
            return visible ? SaddlebagAction.Read : SaddlebagAction.Wait;
        }
        if (requested is not {} start)
        {
            requested = now;
            return SaddlebagAction.Open;
        }
        if (now - start >= TimeSpan.FromSeconds(5)) return SaddlebagAction.Skip;
        if (retried || now - start < TimeSpan.FromSeconds(2)) return SaddlebagAction.Wait;
        retried = true;
        return SaddlebagAction.Open;
    }
}

internal enum CollectionChestObstacle { None, NoMembership, NoRoute, FailedInteraction }

// Only before opening the chest. A load, a change in the observed problem,
// or a long gap without a fresh idle observation starts a new grace period.
internal sealed class CollectionChestArrival
{
    private CollectionChestObstacle obstacle;
    private DateTimeOffset since, last;

    internal void Reset() => obstacle = CollectionChestObstacle.None;

    internal bool Unavailable(CollectionChestObstacle issue, bool idle, DateTimeOffset now)
    {
        if (!idle || issue == CollectionChestObstacle.None)
        {
            Reset();
            return false;
        }
        if (issue != obstacle || now < last || now - last > TimeSpan.FromSeconds(4))
        {
            obstacle = issue;
            since = now;
        }
        last = now;
        return now - since >= TimeSpan.FromSeconds(15);
    }

    internal static int SkipPages<T>(Queue<T> pages, Func<T, uint> type)
    {
        var before = pages.Count;
        while (pages.TryPeek(out var page) && CollectionStoragePolicy.Source(type(page)) == CollectionStorageSource.FcChest)
            pages.Dequeue();
        return before - pages.Count;
    }
}

internal enum CollectionTabAction { Wait, Select, SkipDenied, SkipUnavailable }

// Only a verified, idle chest can establish permissions. A different tab or
// a loading interval invalidates evidence from the previous observation.
internal sealed class CollectionChestAccess
{
    private uint observed;
    private CollectionTabAction reason;
    private DateTimeOffset since;

    internal void Reset() => observed = 0;

    internal CollectionTabAction Observe(uint page, bool ready, int access, bool selectable, DateTimeOffset now)
    {
        if (!ready || CollectionStoragePolicy.Source(page) != CollectionStorageSource.FcChest)
        {
            Reset();
            return CollectionTabAction.Wait;
        }
        if (access == 3 && selectable)
        {
            Reset();
            return CollectionTabAction.Select;
        }
        var blocked = access == 3 ? CollectionTabAction.SkipUnavailable : CollectionTabAction.SkipDenied;
        if (observed != page || reason != blocked)
        {
            observed = page;
            reason = blocked;
            since = now;
        }
        var delay = blocked == CollectionTabAction.SkipDenied ? 2 : 5;
        return now - since >= TimeSpan.FromSeconds(delay) ? blocked : CollectionTabAction.Wait;
    }
}

internal static class CollectionStoragePolicy
{
    // A successful heartbeat already includes the session. Avoid queueing a
    // second blocking read directly behind it during an active chest scan.
    internal static DateTimeOffset NextChestRead(DateTimeOffset received,DateTimeOffset heartbeat) =>
        heartbeat<=received.AddSeconds(3)?heartbeat:received.AddSeconds(2);

    // Start the first sample as soon as the game confirms both slots and
    // the expected bag delta. This never credits the move or sends another.
    internal static bool SeedChest(ChestSnapshotGate gate,ChestMove? expected,ChestMove actual,int moves,
        int before,int held,ulong owner,ulong company,uint world,uint page,ChestStack[] slots,DateTimeOffset now)
    {
        if(owner==0 || company==0 || world==0 || page!=actual.Source.Container ||
           !ConfirmedChestStep(expected,actual,moves) || !Confirmed(before,held,actual.Quantity,moves,actual.Quantity))
            return false;
        gate.AfterWithdrawal(actual);
        gate.Observe(owner,company,world,page,slots,now);
        return true;
    }

    // Only the scan's exact, already confirmed, single withdrawal ends the
    // chest operation early. The scan still verifies the total in the bags.
    internal static bool ConfirmedChestStep(ChestMove? expected, ChestMove actual, int moves) =>
        moves == 1 && expected == actual && actual.Quantity > 0 &&
        (actual.Source.Container is >= 20000 and <= 20004 && actual.Destination.Container <= 3 ||
         actual.Source.Container == 22001 && actual.Destination.Container == 2001);

    internal static bool ConfirmedSaddleStep(ChestMove? expected, ChestMove actual, int moves, int amount) =>
        moves == 1 && expected == actual && amount > 0 && amount == actual.Quantity &&
        actual.Quantity == actual.Source.Quantity && LocalStoragePolicy.Saddle(actual.Source.Container) &&
        actual.Destination.Container <= 3;

    internal static int SkipClosedSaddlebags<T>(Queue<T> pages, Func<T,uint> type)
    {
        var before = pages.Count;
        while (pages.TryPeek(out var page) && LocalStoragePolicy.Saddle(type(page)))
            pages.Dequeue();
        return before - pages.Count;
    }

    internal static CollectionStorageSource Source(uint page) => page switch
    {
        4000 or 4001 => CollectionStorageSource.Saddlebag,
        4100 or 4101 => CollectionStorageSource.PremiumSaddlebag,
        >= 20000 and <= 20004 or 22001 => CollectionStorageSource.FcChest,
        >= 27001 and <= 27011 => CollectionStorageSource.Indoor,
        27000 or 27200 => CollectionStorageSource.Outdoor,
        _ when LocalStoragePolicy.Armoury(page) => CollectionStorageSource.Armoury,
        _ => CollectionStorageSource.None
    };

    internal static int Count(IEnumerable<ChestStack> slots, TradeItemKey key) =>
        slots.Where(s => s.Item == key.Item && s.Hq == key.Hq).Sum(s => s.Quantity);

    // Stage one move at a time. Never split a local copy with MoveItemSlot, which
    // moves entire stacks. The FC chest has a separate quantity-aware operation.
    internal static ChestMove? Next(CollectionStorageSource selected, uint page,
        ChestStack[] slots, ChestStack[] bags, Func<TradeItemKey, int> remaining,
        Func<ChestStack, bool> eligible, out bool full, out bool partial)
    {
        full = partial = false;
        var source = Source(page);
        if ((source & selected) == 0) return null;
        var crystal = page == 22001;
        var targets = bags.Where(s => crystal ? s.Container == 2001 : s.Container <= 3).ToArray();
        foreach (var slot in slots)
        {
            if (slot.Container != page || slot.Item == 0 || slot.Quantity <= 0 ||
                slot.Limit <= 0 || !slot.CanDeposit || CrystalStorage.IsItem(slot.Item) != crystal ||
                crystal && (slot.Hq || slot.Slot != slot.Item - 2) || !eligible(slot)) continue;
            var key = new TradeItemKey(slot.Item, slot.Hq);
            var wanted = Math.Min(remaining(key), slot.Quantity);
            if (wanted <= 0) continue;

            if (source == CollectionStorageSource.FcChest)
            {
                var room = CrystalStorage.Withdrawable(slot.Item, Count(targets, key), wanted);
                var move = room > 0 ? ChestTransferPlanner.Send([slot], targets,
                    new Dictionary<uint, int> { [slot.Item] = room }, RetrievalQuality.Any) : null;
                if (move != null)
                {
                    full = false;
                    return move;
                }
            }
            else if (wanted < slot.Quantity)
            {
                partial = true;
                continue;
            }
            else if (targets.FirstOrDefault(b => b.Item == 0 && b.Quantity == 0) is {} target)
            {
                full = false;
                return new(slot, target, wanted);
            }
            full = true;
        }
        return null;
    }

    internal static bool Confirmed(int before, int after, int quantity, int moves, int receipt) =>
        moves == 1 && quantity > 0 && receipt == quantity && before >= 0 && after - before == quantity;
}
