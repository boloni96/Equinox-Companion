using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class MarketSort987Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new InvalidOperationException("Market table sorting · " + why);
            checks++;
        }
        static string Center(uint id) => id switch
        {
            1 => "Dynamis", 2 => "Mana", 3 => "Crystal", 4 => "Chaos", _ => "Unknown"
        };

        // 1,982 Peacock Ore. On Marilith the cheapest unit stack increases
        // total spend, so both purchase options must sort as independent rows.
        MarketListing[] source = [
            new("NA", 1, "Marilith", false, 200, 2025, "B", 10),
            new("JP", 2, "Hades", true, 100, 9, "C", 20),
            new("NA", 3, "Diabolos", false, 200, 1, "D", 0),
            new("EU", 4, "Ragnarok", true, 300, 1982, "A", 40),
            new("NA", 1, "Marilith", false, 10, 5, "E", 30)
        ];
        var original = source.ToArray();
        var plans = MarketShopping.Plans(source, 1982);
        var recommended = plans.ToArray();
        var view = new MarketPlanOrder();
        MarketPlanRow[] Rows(int column, bool descending = false) =>
            view.Rows(plans, new MarketTableSort(column, descending), Center);
        static string Order(MarketPlanRow[] rows) =>
            string.Concat(rows.Select(r => r.UnitPrice ? "u" : r.Plan.World[..1]));

        Check(Order(Rows(-1)) == "MuRDH", "initial order keeps complete plans ahead of partial stock");
        var byPrice = Rows(4);
        Check(Order(byPrice) == "HuMDR", "average price includes partial worlds and preserves tied order");
        Check(ReferenceEquals(byPrice, Rows(4)), "avoid resorting unchanged plan rows");
        var alt = byPrice[1];
        Check(alt.Plan.WorldId == 1 && alt.Quantity == 2030 && alt.Cost == 405050 &&
            alt.GilPerItem == 405050m / 2030 && alt.Stacks.SequenceEqual([source[4], source[0]]),
            "unit-first row uses its own whole stacks and actual quantity");
        Check(byPrice[2].Quantity == 2025 && byPrice[2].Cost == 405000 &&
            byPrice[2].Stacks.SequenceEqual([source[0]]), "View retains the lower total option");
        Check(Order(Rows(4, true)) == "RMDuH", "reverse price with stable ties");
        Check(Order(Rows(0)) == "DHMuR" && Order(Rows(1)) == "RDMuH", "world and data center");
        Check(Order(Rows(2)) == "MRDHu" && Order(Rows(6)) == "MRDHu", "option and stack count");
        Check(Order(Rows(3)) == "DHRMu" && Order(Rows(5)) == "DHMuR", "numeric quantity and total");
        Check(Order(Rows(-1)) == "MuRDH" && plans.SequenceEqual(recommended),
            "reset restores original choice order without changing recommendations");
        Check(view.Rows([], new MarketTableSort(-1), Center).Length == 0, "clear cached plans on refresh");

        var table = new MarketListingOrder();
        int[] Indices(int column, bool descending = false) =>
            table.Indices(source, new MarketTableSort(column, descending), Center);
        var unit = Indices(0);
        Check(unit.SequenceEqual([4, 1, 0, 2, 3]) && ReferenceEquals(unit, Indices(0)), "cached unit price indices");
        Check(Indices(0, true).SequenceEqual([3, 0, 2, 1, 4]), "reverse unit prices with stable ties");
        Check(Indices(1).SequenceEqual([2, 4, 1, 3, 0]) && Indices(2).SequenceEqual([4, 2, 1, 0, 3]),
            "listing stack size and price");
        Check(Indices(3).SequenceEqual([1, 3, 0, 2, 4]), "quality");
        Check(Indices(4).SequenceEqual([2, 1, 0, 4, 3]) && Indices(5).SequenceEqual([3, 2, 0, 4, 1]),
            "listing world and data center");
        Check(Indices(6).SequenceEqual([3, 4, 1, 0, 2]) && Indices(6, true).SequenceEqual([0, 1, 4, 3, 2]),
            "age orders by review time and leaves unknown ages last");
        Check(Indices(7).SequenceEqual([3, 0, 1, 2, 4]), "retainer location");
        Check(Indices(-1).SequenceEqual([0, 1, 2, 3, 4]) && source.SequenceEqual(original),
            "reset preserves the underlying listing array");
        Check(table.Indices([source[3]], new MarketTableSort(-1), Center).SequenceEqual([0]),
            "refresh invalidates stale listing indices");
        Console.WriteLine($"PASS 987 · {checks} market table sorting checks");
    }
}
