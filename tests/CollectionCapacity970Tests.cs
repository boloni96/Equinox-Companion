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
        static DeliveryItem[] Take(DeliveryItem[] offered, TradeBagSlot[] bags, bool requireSpace = false) =>
            CollectionPolicy.FitBatch(offered, bags, _ => 99, requireSpace);

        // An early group of fifteen new items must not fill the bags before the
        // thirty later matching partial stacks are topped up.
        var offer = Enumerable.Range(0, 45).Select(i => new DeliveryItem((uint)(1000+i), i%2 == 0, 18)).ToArray();
        var full = Enumerable.Range(0, 140).Select(i => new TradeBagSlot((uint)(i/35), i%35,
            (uint)(1015+i), i%2 != 0, 1, 99, true)).ToArray();
        TradeBagSlot[] Free(int slots) => full.Take(140-slots).Concat(Enumerable.Range(140-slots, slots).Select(Empty)).ToArray();
        var initial = Free(15);
        var merges = offer[15..];
        var fresh = offer[..15];
        Check(CollectionPolicy.Fit(offer, initial, _ => 99).Length == 45, "ordinary capacity estimate includes partial stacks");
        Check(CollectionPolicy.FitBatch(offer, initial, _ => 99).SequenceEqual(merges),
            "merge all thirty matching rows first despite fifteen free slots");
        Check(Take(offer, full).SequenceEqual(merges), "full 140-slot inventory accepts top-ups");
        Check(Take(fresh, full).Length == 0 && Take([], full).Length == 0, "no room for fresh items or an empty offer");
        Check(Take(fresh, initial).SequenceEqual(fresh), "remaining offer uses the available fresh slots");
        var first = Take(fresh, Free(8));
        var rest = Take(fresh[first.Length..], Free(7));
        Check(first.Length == 8 && rest.Length == 7 && first.Concat(rest).Concat(merges).SequenceEqual(offer),
            "a partial take plus a new capacity check finishes without duplicating a row");

        var partial = new TradeBagSlot(0, 0, 500, true, 97, 99, true);
        DeliveryItem[] split = [new(500, false, 8), new(500, true, 150), new(501, false, 1)];
        Check(Take(split, [partial, Empty(1)]).Single() == new DeliveryItem(500, true, 2),
            "fill only the existing HQ stack before negotiating fresh slots");
        Check(Take([new(500, true, 1)], [partial]).Single().Quantity == 1, "a top-up never exceeds the offer");
        Check(Take([new(500, false, 1)], [partial]).Length == 0, "NQ cannot use an HQ stack");
        Check(Take([new(500, true, 7)], [partial, partial with { Slot = 1, Quantity = 96 }]).Single().Quantity == 5,
            "multiple matching partial stacks share the same offer limit");
        Check(Take([new(500, true, 150)], [partial with { Quantity = 99 }, Empty(1)]).Single().Quantity == 99,
            "after a merge fills the existing stack, overflow needs a fresh slot");
        foreach (var invalid in new[] { partial with { Tradable = false }, partial with { Quantity = 0 },
                 partial with { Quantity = 99 }, partial with { Container = 4 }, partial with { Container = 4000 } })
            Check(Take(split, [invalid]).Length == 0, "only usable, occupied partial stacks in regular bags can merge");
        Check(Take(fresh, [..full, Empty(140), Empty(0) with { Container = 4000 }]).Length == 0,
            "empty non-bag slots do not increase capacity");

        TradeBagSlot[] wallet = [..full, new(2001, 1, 3, false, 9997, 9999, true),
            new(2001, 2, 4, false, 9999, 9999, true), new(2001, 3, 5, false, 0, 9999, true)];
        DeliveryItem[] crystals = [new(3, false, 30), new(4, false, 2), new(5, false, 20)];
        DeliveryItem[] allowed = [new(3, false, 2), new(5, false, 20)];
        Check(Take(crystals, wallet).SequenceEqual(allowed), "wallet limits apply even when all ordinary slots are full");
        Check(Take(crystals, Free(140)).Length == 0, "ordinary space cannot substitute for crystal slots");
        DeliveryItem[] mixed = [fresh[0], ..crystals, merges[0]];
        Check(Take(mixed, [..initial, ..wallet[140..]]).SequenceEqual(allowed.Append(merges[0])),
            "crystals and ordinary merges precede fresh stacks");
        Check(Take(offer, full, true).Length == 0 && Take(offer, initial, true).SequenceEqual(fresh),
            "after a rejected merge, wait for empty slots and use only their capacity");
        Check(Take(mixed, wallet, true).SequenceEqual(allowed),
            "requiring ordinary space preserves dedicated crystal capacity");
        Check(Take([new(500, true, 150)], [partial, Empty(1)], true).Single().Quantity == 99,
            "a rejected top-up cannot add its estimated room to the fresh slot");

        Check(Take([new(500, true, 100), new(501, false, 1)], Free(2)).Single() == new DeliveryItem(500, true, 100),
            "a partial second stack uses the whole remaining slot");
        Check(Take([new(500, true, 999999)], Free(140)).Single() == new DeliveryItem(500, true, 140*99),
            "a large requested amount is capped by all four bags");
        Check(CollectionPolicy.FitBatch([new(500, false, 8)], Free(3), _ => 1).Single().Quantity == 3,
            "unstackable items use one slot per copy");
        Check(CollectionPolicy.FitBatch([new(500, false, 8)], Free(3), _ => 0).Length == 0,
            "unknown stack size cannot authorize a trade");
        var large = full.Select(s => new DeliveryItem(s.Item, s.Hq, 1)).ToArray();
        Check(Take(large, full).SequenceEqual(large.Take(100)), "merge manifest respects the 100-row limit");
        Check(Take(large, Free(140)).SequenceEqual(large.Take(100)), "fresh manifest respects the 100-row limit");
        var rejected = merges.Take(5).Select(i => new TradeItemKey(i.ItemId, i.Hq)).ToHashSet();
        Check(CollectionPolicy.FitBatch(offer, full, _ => 99, rejected: rejected).SequenceEqual(merges.Skip(5)),
            "a rejected group does not block other matching stacks in full bags");
        Check(CollectionPolicy.FitBatch(merges[..5], full, _ => 99, rejected: rejected).Length == 0 &&
              CollectionPolicy.FitBatch(merges[..5], Free(5), _ => 99, rejected: rejected).SequenceEqual(merges.Take(5)),
            "the rejected group waits until a fresh slot is available");
        Check(CollectionPolicy.FitBatch(split, [partial], _ => 99, rejected: new HashSet<TradeItemKey> { new(500,false) })
            .Single().Quantity == 2, "a rejected NQ line does not block HQ");

        const string receiver="Trade not complete. Insufficient inventory space.";
        const string sender="Trade not complete. Other PlayerWorld does not have sufficient inventory space.";
        Check(CollectionPolicy.SpaceMessage(receiver,false) && CollectionPolicy.SpaceMessage(sender,true),
            "recognize each side's explicit inventory rejection");
        Check(!CollectionPolicy.SpaceMessage(receiver,true) && !CollectionPolicy.SpaceMessage(sender,false) &&
            !CollectionPolicy.SpaceMessage("0 slots remaining",false) && !CollectionPolicy.SpaceMessage("Trade canceled.",true),
            "unrelated messages and the wrong role cannot authorize an automatic check");
        var key = new DeliveryTradeKey("round","round:1:0");
        var start = DateTimeOffset.UnixEpoch;
        var failure = new CollectionSpaceFailure(key,7,start);
        var now = start.AddSeconds(12);
        Check(failure.Matches("round",1,0,key,7,now), "same trade after settling");
        Check(!failure.Matches("else",1,0,key,7,now) && !failure.Matches("round",2,0,key,7,now) &&
            !failure.Matches("round",1,1,key,7,now), "reject another session, stop or attempt");
        Check(!failure.Matches("round",1,0,null,7,now) && !failure.Matches("round",1,0,key,8,now),
            "no automatic check after a manual or subsequently confirmed trade");
        Check(!failure.Matches("round",1,0,key,7,start.AddMinutes(2)), "expire stale trades");
        Console.WriteLine($"PASS 971 Collection capacity · {checks} checks · merge priority, full bags, rejections and crystals");
    }
}
