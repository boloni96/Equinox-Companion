using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class CollectionCapacity970Tests
{
    [ModuleInitializer] internal static void Run()
    {
        var checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new InvalidOperationException("Collection capacity · " + why);
            checks++;
        }
        static TradeBagSlot Empty(int i) => new((uint)(i / 35), i % 35, 0, false, 0, 0, false);
        static DeliveryItem[] Take(DeliveryItem[] offered, TradeBagSlot[] bags) =>
            CollectionPolicy.FitBatch(offered, bags, _ => 99);

        // Fifteen empty slots and thirty more items that appear to fit partial stacks.
        // The first three five-row trades can fill the bags before the remaining trades.
        var offer = Enumerable.Range(0, 45).Select(i => new DeliveryItem((uint)(1000+i), i%2 == 0, 18)).ToArray();
        var full = Enumerable.Range(0, 140).Select(i => new TradeBagSlot((uint)(i/35), i%35,
            (uint)(1015+i), i%2 != 0, 1, 99, true)).ToArray();
        TradeBagSlot[] Free(int slots) => full.Take(140-slots).Concat(Enumerable.Range(140-slots, slots).Select(Empty)).ToArray();
        var initial = Free(15);
        Check(CollectionPolicy.Fit(offer, initial, _ => 99).Length == 45, "ordinary capacity estimate includes partial stacks");
        var first = Take(offer, initial);
        Check(first.Length == 15 && first.SequenceEqual(offer.Take(15)), "first handoff uses only the fifteen fresh slots");
        Check(!CollectionPolicy.NeedsUnload(offer, initial), "free slots allow an initial handoff");
        var rest = offer[first.Length..];
        var after = initial.Take(125).Concat(first.Select((item, i) =>
            new TradeBagSlot(3, i+20, item.ItemId, item.Hq, item.Quantity, 99, true))).ToArray();
        Check(after.Length == 140 && Take(rest, after).Length == 0 && CollectionPolicy.NeedsUnload(rest, after),
            "unload before negotiating another batch, even with thirty matching stacks");
        var second = Take(rest, Free(8));
        var third = Take(rest[second.Length..], Free(22));
        Check(second.Length == 8 && third.Length == 22 && first.Concat(second).Concat(third).SequenceEqual(offer),
            "fresh capacity resumes the residual offer exactly once");
        Check(!CollectionPolicy.NeedsUnload([], full) && Take([], full).Length == 0, "no unloading for an empty donor");

        TradeBagSlot[] wallet = [..full, new(2001, 1, 3, false, 9997, 9999, true),
            new(2001, 2, 4, false, 9999, 9999, true)];
        DeliveryItem[] crystals = [new(3, false, 30), new(4, false, 2)];
        Check(!CollectionPolicy.NeedsUnload(crystals, wallet) &&
              Take(crystals, wallet).SequenceEqual(new DeliveryItem[] { new(3, false, 2) }),
            "crystal-only offers use dedicated capacity even when regular bags are full");
        Check(Take(crystals, Free(140)).Length == 0, "ordinary space cannot substitute for crystal slots");
        DeliveryItem[] mixed = [offer[0], ..crystals, offer[1]];
        Check(CollectionPolicy.NeedsUnload(mixed, wallet) && Take(mixed, wallet).SequenceEqual(Take(crystals, wallet)),
            "mixed offers still need ordinary capacity");
        Check(Take(mixed, [Empty(0), ..wallet[1..]]).SequenceEqual(new DeliveryItem[] { offer[0], new(3, false, 2) }),
            "a crystal does not consume a regular slot");
        TradeBagSlot[] other = [..full, new(4, 0, 0, false, 0, 0, false), new(4000, 0, 0, false, 0, 0, false)];
        Check(CollectionPolicy.NeedsUnload(offer, other) && Take(offer, other).Length == 0,
            "container IDs beyond the four bags do not create trade capacity");

        DeliveryItem[] qualities = [new(500, true, 99), new(500, false, 1)];
        Check(Take(qualities, Free(1)).SequenceEqual(qualities.Take(1)) &&
              Take(qualities, Free(2)).SequenceEqual(qualities), "HQ and normal copies each need their own slot");
        Check(Take([new(500, true, 100), new(501, false, 1)], Free(2)).Single() == new DeliveryItem(500, true, 100),
            "a partial second stack uses the whole remaining slot");
        Check(Take([new(500, true, 999999)], Free(140)).Single() == new DeliveryItem(500, true, 140*99),
            "a large requested amount is capped by all four bags");
        Check(CollectionPolicy.FitBatch([new(500, false, 8)], Free(3), _ => 1).Single().Quantity == 3,
            "unstackable items use one slot per copy");
        Check(CollectionPolicy.FitBatch([new(500, false, 8)], Free(3), _ => 0).Length == 0,
            "unknown stack size cannot authorize a trade");
        Console.WriteLine($"PASS 970 Collection capacity · {checks} checks · fresh slots, unload, resume and crystals");
    }
}
