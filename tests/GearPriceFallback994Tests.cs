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
        Check(Proof(low) == null && Proof(low with { Offers = [normal with { Price = 18000 }] }) != null,
            "only an actual low NQ offer can corroborate a GC hand-in");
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
        foreach (int price in new[] { 18000, limit, 25100, 30000 })
        {
            var sale = Policy.ReferencePrice(item, home, limit, Data(dcHigh with { Price = price }), opened,
                rules, now, out var handIn);
            Check(handIn == null && sale.Price == price && sale.CanApply,
                "another world's HQ price can authorize a sale but never a GC hand-in");
        }
        Console.WriteLine("PASS 994 gear price fallback · live offers, DC priority, exact quality and GC protection");
    }
}
