using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Policy = EquinoxCompanion.VentureRewardPolicy;

internal static class GearPriceFallback994Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        static void Check(bool ok, string why)
        {
            if (!ok) throw new InvalidOperationException("Gear quality fallback · " + why);
        }

        const uint item = 35061, home = 410;
        const int limit = 25000;
        var now = DateTimeOffset.FromUnixTimeSeconds(1798569255);
        var opened = now.AddSeconds(-5);
        var rules = new SellerSettings { Enabled = true, PercentUndercut = true, UndercutPercent = 1, RoundTo = 1 };
        var own = new HashSet<ulong> { 17 };
        var high = new SellerOffer(4, 40000, true, 1);
        var normal = new SellerOffer(5, 50000, false, 1);
        var live = new SellerComparison(item, home, now, true, [high], true, []);
        var history = Enumerable.Repeat(new SellerSale(46000, true, 1, now.AddDays(-1)), 5).ToArray();
        foreach (bool manual in new[] { false, true })
        {
            SellerDecision Price(SellerComparison quote, bool hq = false) =>
                Policy.Price(item, home, limit, quote, own, rules, now, false, out _, hq, manual);
            var sale = Policy.Price(item, home, limit, live, own, rules, now, false, out var calculated,
                hq: false, other: manual);
            Check(sale.CanApply && sale.Price == 40000 && calculated == sale.Price, "match a live HQ reference exactly");
            Check(Price(live with { Offers = [high, normal] }).Price == 40000 &&
                !Price(live with { Offers = [high, normal with { Price = 20000 }] }).CanApply,
                "match lower HQ, keep normal rules for cheaper NQ");
            Check(Price(live with { Offers = [high with { RetainerId = 17 }] }).Price == 40000,
                "match an owned retainer without undercutting it");
            Check(!Price(live with { Offers = [normal] }, true).CanApply &&
                !Price(live with { Offers = [], History = history }).CanApply,
                "HQ pieces require their own quality and HQ history alone cannot price NQ gear");
            Check(!Price(live with { Offers = [normal with { Materia = null }, high] }).CanApply &&
                !Price(live with { Offers = [high with { Mannequin = true }] }).CanApply,
                "unknown NQ materia and mannequin listings are unsafe");
            Check(!Price(live with { Complete = false }).CanApply && !Price(live with { WorldId = home + 1 }).CanApply &&
                !Price(live with { ItemId = item + 1 }).CanApply && !Price(live with { At = now.AddMinutes(-6) }).CanApply &&
                !Price(live with { Offers = [high with { Quantity = 0 }] }).CanApply, "invalid live comparison");
            Check(Price(live with { Offers = [high with { Price = 25100 }] }).Price == 25100, "exact HQ avoids crossing the threshold by undercut");
            rules.MinimumPrices[item] = 50000;
            Check(!Price(live with { Offers = [high with { Price = limit }] }).CanApply, "minimum cannot promote a low HQ ask");
            rules.MinimumPrices.Clear();
        }

        var stamp = new SupplyStamp(item, 0, 3, now.ToUnixTimeSeconds(), true, "Scout");
        var piece = new SupplyPiece(item, 0, 3, "", null, true) { Rarity = 2, PriceCandidate = true, OtherPostable = true };
        var reward = piece with { Receipt = stamp };
        var low = live with { Offers = [high with { Price = 18000 }],
            History = Enumerable.Repeat(new SellerSale(18000, false, 1, now.AddDays(-1)), 5).ToArray() };
        VentureMarket.BellPrice? Proof(SellerComparison quote) => VentureMarket.FromBell(123, home, reward, limit, quote, opened, now);
        Check(Proof(low)?.Quote is { Asking: null, HqAsking: 18000 } &&
            Proof(low with { Offers = [normal with { Price = 18000 }] }) != null &&
            Proof(low with { History = history }) == null,
            "a low HQ listing cannot override an expensive HQ sales median");
        var listed = new MarketStock(2, item, "Gear", false, 1, 40000, now, Materia: "");
        bool Confirm(MarketStock row) => Policy.ListingConfirmed([], [row], [row], reward, listed.Price,
            new Dictionary<(int, int), uint> { [(0, 3)] = 0 });
        Check(Confirm(listed) && !Confirm(listed with { Hq = true }), "an HQ reference must still produce an NQ listing");

        var worlds = new Dictionary<uint, string> { [home] = "Rafflesia", [411] = "Seraph" };
        var local = new MarketListing("Dynamis", home, worlds[home], true, 40000, 1, "", now.ToUnixTimeSeconds());
        var dc = local with { WorldId = 411, World = worlds[411], Price = 33000, Hq = false };
        var dcHigh = dc with { Price = 30000, Hq = true };
        MarketResult Data(params MarketListing[] rows) => new(rows, [], now) { PlainItem = item };
        MarketListing? Ask(MarketResult result, bool hq = false) => Policy.OtherAsk(result, item, home, hq, worlds, now);
        SellerDecision Other(MarketResult result, bool hq = false) =>
            Policy.OtherReference(piece with { OtherHq = hq }, home, limit, result, worlds, opened, rules, now);
        Check(Ask(Data(dc, local)) == local && Other(Data(dc, local)).Price == 40000, "home HQ ahead of cheaper DC NQ");
        Check(Ask(Data(dcHigh, dc)) == dcHigh && Other(Data(dcHigh, dc)).Price == 30000 &&
            Other(Data(dcHigh)).Price == 30000, "DC matches the lower or only HQ ask");
        Check(Ask(Data(dc), true) == null && !Other(Data(dc), true).CanApply, "HQ gear cannot use DC NQ");
        foreach (int price in new[] { 15000, limit - 1, limit, limit + 1, 25100, 30000 })
        {
            var offer = dcHigh with { Price = price };
            var sale = Policy.ReferencePrice(item, home, limit, Data(offer), opened, rules, now, out var handIn);
            bool Expected(SellerDecision result) => price > limit ? result.CanApply && result.Price == price : !result.CanApply;
            Check((price < limit ? handIn?.Listing == offer : handIn == null) && Expected(sale),
                "a sole foreign HQ single can support GC below the ceiling and a sale above it");
            Check(Expected(Other(Data(offer))) && Expected(Other(Data(offer, dc))) &&
                Expected(Other(Data(local with { Price = price }, dc))),
                "Other Gear applies the same ceiling at home and on the DC");
        }
        rules.MinimumPrices[item] = 35000;
        Check(!Other(Data(dcHigh with { Price = limit })).CanApply &&
            !Other(Data(local with { Price = 15000 }, dc)).CanApply,
            "a minimum above the ceiling cannot promote a low HQ reference in Other Gear");
        Console.WriteLine("PASS 994 gear price fallback · live offers, DC priority, exact quality and GC protection");
    }
}
