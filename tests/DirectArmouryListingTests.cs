using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Policy = EquinoxCompanion.VentureRewardPolicy;
using Slots = System.Collections.Generic.Dictionary<(int Bag, int Slot), uint>;

internal static class DirectArmouryListingTests
{
    [ModuleInitializer]
    internal static void Run()
    {
        static void Check(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException("Direct Armoury listing · " + reason);
        }

        var now = DateTimeOffset.FromUnixTimeSeconds(1798569255);
        var stamp = new SupplyStamp(101, 3201, 11, now.ToUnixTimeSeconds(), true, "Scout");
        var hood = new SupplyPiece(stamp.Item, stamp.Bag, stamp.Slot, "Above market ceiling", stamp, true)
            { PriceCandidate = true };
        var listed = new MarketStock(2, hood.Id, "Hood", false, 1, 34927, now, Materia: "");
        var before = new Slots { [(3201, 11)] = hood.Id };
        for (int bag = 0; bag < 4; bag++)
            for (int slot = 0; slot < 35; slot++) before[(bag, slot)] = 768;
        var after = new Slots(before) { [(3201, 11)] = 0 };
        bool Confirm(SupplyPiece piece, Slots live, MarketStock[] reopened) =>
            Policy.ListingConfirmed([], [listed], reopened, piece, listed.Price, live);
        Check(Confirm(hood, after, [listed]) && !Confirm(hood, before, [listed]) &&
            !Confirm(hood, after, []) && !Confirm(hood, after, [listed with { Price = 1 }]),
            "full bags, original Armoury slot, matching price and two matching reads");
        Check(Policy.ListingReturned(hood, before, [], []) && !Policy.ListingReturned(hood, after, [], []) &&
            !Policy.ListingReturned(hood, before, [], [listed]) && !Confirm(hood, before, []),
            "a returned item cannot count as listed");
        Check(!Confirm(hood, new Slots(after) { [(1, 5)] = hood.Id }, [listed]) &&
            !Confirm(hood with { Receipt = null }, after, [listed]) &&
            !Confirm(hood with { Slot = 10 }, after, [listed]), "moved or unverified items stay unconfirmed");
        var doubleDrop = hood with { VerifiedLocations = [(3201, 11), (1, 5)] };
        Check(Confirm(doubleDrop, new Slots(after) { [(1, 5)] = hood.Id }, [listed]) &&
            !Confirm(doubleDrop, after, [listed]) &&
            !Confirm(doubleDrop, new Slots(after) { [(2, 5)] = hood.Id }, [listed]),
            "the other verified copy must remain at its exact location");
        var manual = hood with { Receipt = null, OtherHq = true, OtherPostable = true };
        var hq = listed with { Hq = true };
        Check(Policy.ListingConfirmed([], [hq], [hq], manual, hq.Price, after, true) &&
            !Policy.ListingConfirmed([], [listed], [listed], manual, listed.Price, after, true) &&
            !Policy.ListingConfirmed([], [hq], [hq], manual, hq.Price, after),
            "manual HQ gear keeps its own scope and quality");
        foreach (var (bag, slot) in new[] { (3204, 0), (3400, 1), (10000, 1), (4, 0), (0, 35), (3200, 100), (3200, -1) })
        {
            var invalid = hood with { Bag = bag, Slot = slot, Receipt = stamp with { Bag = bag, Slot = slot } };
            Check(!Confirm(invalid, new Slots(after) { [(bag, slot)] = 0 }, [listed]), "unexpected container or slot");
        }
        Console.WriteLine("PASS Direct Armoury listing · full bags, recalls, exact slot, duplicates and manual HQ");
    }
}
