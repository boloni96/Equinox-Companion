namespace EquinoxCompanion;

// Saved inventory is a planning aid. Only a live recipient read may authorize a top-up.
internal sealed class DeliveryBagIndex
{
    private sealed record Page(DateTimeOffset At, StorageStack[]? Stacks);
    private readonly Dictionary<(string Owner, int Bag), Page> pages = [];

    internal void Observe(string owner, string key, DateTimeOffset at, uint[] items, StorageStack[]? stacks)
    {
        int bag = key switch { "bag:0" => 0, "bag:1" => 1, "bag:2" => 2, "bag:3" => 3, "bag:2001" => 4, _ => -1 };
        if (bag < 0 || string.IsNullOrEmpty(owner) || at == default) return;
        var id = (owner, bag);
        if (pages.TryGetValue(id, out var existing) && existing.At > at) return;
        // Old item-ID-only snapshots and incomplete pages do not establish quantities.
        if (stacks != null && (stacks.Any(s => s.Quantity <= 0) ||
            items.Any(item => !stacks.Any(s => s.ItemId == item)))) stacks = null;
        if (existing?.At == at && stacks == null) return;
        pages[id] = new(at, stacks);
    }

    internal int? Count(string owner, TradeItemKey key, int? supplyCount = null, DateTimeOffset supplyAt = default)
    {
        long quantity = 0;
        var latest = DateTimeOffset.MinValue;
        bool crystals = CrystalStorage.IsItem(key.Item);
        for (int bag = crystals ? 4 : 0; bag < (crystals ? 5 : 4); bag++)
        {
            if (!pages.TryGetValue((owner, bag), out var page) || page.Stacks == null) return supplyCount;
            if (page.At > latest) latest = page.At;
            foreach (var stack in page.Stacks)
                if (stack.ItemId == key.Item && stack.Hq == key.Hq) quantity += stack.Quantity;
        }
        if (supplyCount.HasValue && supplyAt >= latest) return supplyCount;
        return quantity <= int.MaxValue ? (int)quantity : null;
    }
}

internal readonly record struct DeliverySupplyTotal(long Needed, long Maximum, int Unknown, bool Estimated)
{
    internal static int? Missing(int target, int? seen) => seen is int count ? Math.Max(0, target - count) : null;

    internal DeliverySupplyTotal Add(int quantity, bool pending, int? seen)
    {
        var need = pending ? Missing(quantity, seen) : quantity;
        return new(Needed + (need ?? 0), Maximum + (need ?? quantity),
            Unknown + (need.HasValue ? 0 : 1), Estimated || pending);
    }
}

// A change of character may give the client a different observed account key.
// Keep the original server reservation and require proof of this exact assigned login.
internal sealed record DeliveryLoginProof(string Session, int Leg, int Slot, string Recipient, string ContentId)
{
    internal bool Matches(string session, int leg, int slot, bool sending, string expected,
        string loaded, string contentId) =>
        !sending && Slot is >= 0 and <= 15 && Slot == slot && Session == session && Leg == leg &&
        Recipient == expected && Recipient == loaded && ContentId.Length > 0 && ContentId == contentId;
}
