using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class ShoppingTotal1047Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new InvalidOperationException("Shopping estimate · " + why);
            checks++;
        }
        static MarketListing Stack(uint world, long price, int count) =>
            new("NA", world, $"World {world}", false, price, count, "", 0);
        static MarketWorldPlan[] One(long cost) => MarketShopping.Plans([Stack(1, cost, 1)], 1);

        ShoppingEstimate empty = default;
        var waiting = empty.Include(1, []);
        Check(waiting.Needed == 1 && waiting.Priced == 0 && waiting.Label.Contains("—"),
            "pending prices must not look like a free purchase");
        var partial = empty;
        foreach (var cost in new[] { 59_895, 64_200, 220_710, 26_334 })
            partial = partial.Include(1, One(cost));
        for (int i = 4; i < 23; i++) partial = partial.Include(1, []);
        Check(partial == new ShoppingEstimate(23, 4, 371_139) && partial.Label.Contains("4/23 priced") &&
            partial.Label.Contains("Subtotal"), "only the four complete quotes contribute");
        Check(partial.Include(0, One(500)) == partial, "completed rows are ignored even if shown");

        MarketListing[] listings = [Stack(1, 1, 2), Stack(2, 2, 70), Stack(2, 4, 10), Stack(3, 5, 10)];
        var plans = MarketShopping.Plans(listings, 9);
        var best = ShoppingEstimate.Cheapest(plans);
        Check(best is { WorldId: 2, Cost: 40, BuyQuantity: 10, HasUnitPriceAlternative: true },
            "prefer full coverage and pay for the actual stack, not the cheapest unit");
        var order = new MarketPlanOrder();
        order.Rows(plans, new MarketTableSort(5, true), _ => "");
        var priced = empty.Include(9, plans);
        Check(priced == new ShoppingEstimate(1, 1, 40) && priced.Label.Contains("Total") &&
            ShoppingEstimate.Cheapest(plans) == best, "sorting stack alternatives cannot change the estimate");
        Check(empty.Include(2, MarketShopping.Plans(listings, 2)).Gil == 2,
            "a smaller remaining quantity can change the cheapest world");
        Check(empty.Include(100, MarketShopping.Plans(listings, 100)) == waiting,
            "insufficient listings on every world stay unpriced");

        var shards = MarketShopping.Plans([Stack(1, 20, 80_000), Stack(1, 25, 10_000)], 87_617);
        Check(empty.Include(87_617, shards).Gil == 1_850_000, "large requests include overbuy");
        var huge = One(long.MaxValue);
        Check(empty.Include(1, huge).Include(1, huge).Gil == 2m * long.MaxValue,
            "valid large row totals cannot wrap to negative gil");
        Check(10_007L * VentureMaterialPolicy.UnitSeals(5530) + 4138L * VentureMaterialPolicy.UnitSeals(5119)
            + 439L * VentureMaterialPolicy.UnitSeals(5501) == 2_916_800 && VentureMaterialPolicy.UnitSeals(21072) == 0,
            "31 submarine kits · only eligible material rows count towards seals");
        Console.WriteLine($"Shopping total 1047 · {checks} checks passed");
    }
}
