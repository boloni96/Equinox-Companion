using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class MaterialShopping984Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new InvalidOperationException("Material shopping · " + why);
            checks++;
        }

        // One finished part is in bags. Only two crafts consume ingredients.
        const uint part = 100, ore = 101, darksteel = 102, crystal = 103;
        var recipes = new Dictionary<uint, RetrievalRecipe[]>
        {
            [part] = [new(1, part, 1, [
                new(ore, "Kamacite Ore", 3), new(darksteel, "Darksteel Ore", 4),
                new(crystal, "Fire Crystal", 2)], "BSM")]
        };
        var plan = CraftingPreparation.Build([new(part, "Test part", 3)], recipes,
            new Dictionary<uint, int> { [part] = 1, [ore] = 1, [darksteel] = 3 },
            new Dictionary<uint, int> { [ore] = 2, [darksteel] = 1, [crystal] = 4 }, true);
        var buy = new MarketShoppingRequest("Kamacite Ore", 3);
        var gather = new MarketShoppingRequest("Darksteel Ore", 4);
        var all = MarketShopping.MissingMaterials(plan);
        Check(all.Length == 2 && all.Contains(buy) && all.Contains(gather),
            "all missing uses net amounts and excludes covered ingredients and craftable outputs");
        var filtered = MarketShopping.MissingMaterials(plan, id => id == darksteel);
        Check(filtered.Length == 1 && filtered[0] == buy, "exclude gatherable shortages");
        Check(MarketShopping.MissingMaterials(plan, _ => true).Length == 0, "all gatherable");
        Check(MarketShopping.MissingMaterials(plan with { Missing = [] }).Length == 0, "no shortages");
        Check(MarketShopping.MissingMaterials(plan).SequenceEqual(all), "filter leaves preparation intact");

        var split = plan with { Missing = [
            new(ore, buy.Name, 1), new(ore, buy.Name, 2),
            new(crystal, "Fire Crystal", 0), new(darksteel, gather.Name, -1)] };
        var lookups = new List<uint>();
        var combined = MarketShopping.MissingMaterials(split, id => { lookups.Add(id); return false; });
        Check(combined.SequenceEqual(filtered) && lookups.Count == 1 && lookups[0] == ore,
            "combine repeated IDs and skip nonpositive rows before checking gatherability");

        var other = new MarketShoppingRequest("Other purchase", 7);
        var saved = MarketShopping.WithRequirements([other, gather, new("kamacite ore", 99)], filtered);
        Check(saved.Length == 3 && saved.Contains(other) && saved.Contains(gather) && saved.Contains(buy),
            "replace only matching shortages and preserve existing entries");
        Check(MarketShopping.WithRequirements(saved, filtered).SequenceEqual(saved),
            "repeated exports do not double purchases");
        Console.WriteLine($"PASS 984 · {checks} material shopping checks");
    }
}
