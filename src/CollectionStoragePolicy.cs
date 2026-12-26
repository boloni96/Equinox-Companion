namespace EquinoxCompanion;

[Flags]
internal enum CollectionStorageSource
{
    None = 0, Armoury = 1, Saddlebag = 2, PremiumSaddlebag = 4,
    FcChest = 8, Indoor = 16, Outdoor = 32
}

internal static class CollectionStoragePolicy
{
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
