using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;

internal static class ShoppingBook985Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new InvalidOperationException("Shopping lists · " + why);
            checks++;
        }

        var book = new MarketShoppingBook();
        var ore = new MarketShoppingRequest("Kamacite Ore", 12);
        var crystal = new MarketShoppingRequest("Fire Crystal", 5);
        var done = crystal with { Quantity = 0 };
        book.Restore([], [ore, done, new(" ", 10), new("Broken", -1)]);
        Check(book.Lists.Count == 1 && book.Active!.Items.SequenceEqual([ore, done]),
            "migrate unfinished legacy list and preserve completed rows");
        var original = book.Active!;
        book.Add("Balmung Clay", [ore, crystal]);
        var all = book.Active!;
        book.Add("Balmung Clay", [ore]);
        var filtered = book.Active!;
        Check(filtered.Name == "Balmung Clay #2" && book.Lists.Count == 3,
            "repeat imports become independent selections");
        book.Select(all);
        Check(!book.UpdateActive([ore with { Quantity = 3 }, done]) &&
            all.Items[0].Quantity == 3 && filtered.Items.Single().Quantity == 12 && original.Items[0].Quantity == 12,
            "partial purchase only affects the selected list");

        var loaded = new MarketShoppingBook();
        var json = JsonSerializer.Serialize(book.Lists);
        loaded.Restore(JsonSerializer.Deserialize<List<MarketShoppingList>>(json), [crystal]);
        Check(loaded.Lists.Count == 3 && loaded.Active!.Name == all.Name && loaded.Active!.Items.SequenceEqual(all.Items),
            "restore selected list first and ignore old single-list data");
        var next = loaded.Lists[1];
        Check(loaded.UpdateActive([ore with { Quantity = 0 }, done]) && loaded.Active == next &&
            next.Name == filtered.Name && next.Items.Single() == ore, "all zero removes only the completed list");
        Check(loaded.UpdateActive([]) && loaded.Lists.Count == 1, "removing all rows also retires a list");

        var before = loaded.Active;
        try
        {
            loaded.Add("Too big", Enumerable.Range(0, MarketShopping.MaxItems + 1).Select(i => new MarketShoppingRequest($"Item {i}", 1)));
            throw new InvalidOperationException("Oversized shopping list accepted");
        }
        catch (ArgumentException) { }
        Check(loaded.Active == before && loaded.Lists.Count == 1, "invalid import leaves previous selection intact");
        loaded.Add("Plan##hidden\n", [ore]);
        Check(!loaded.Active!.Name.Contains("##") && !loaded.Active!.Name.Any(char.IsControl), "safe list labels");
        loaded.Restore([new() { Name = "Done", Items = [done] }], [ore]);
        Check(loaded.Active == null, "completed saved lists do not resurrect old quantities");
        loaded.Restore(null, [done]);
        Check(loaded.Active == null && !loaded.UpdateActive([]), "completed legacy list stays empty");
        loaded.Add(new string('x', 96), [ore]);
        loaded.Add(new string('x', 96), [crystal]);
        var names = loaded.Lists.Select(x => x.Name).ToArray();
        loaded.Restore(loaded.Lists, null);
        Check(names.Distinct().Count() == 2 && loaded.Lists.Select(x => x.Name).SequenceEqual(names),
            "repeated long names keep the same suffix across reloads");

        Check(book.Purchase(filtered, "kamacite ore", 2) && filtered.Items.Single().Quantity == 10 &&
            book.Active == all && all.Items[0].Quantity == 3, "delayed purchase stays with its original list");
        Check(!book.Purchase(filtered, crystal.Name, 1) && !book.Purchase(filtered, ore.Name, 0) &&
            !book.Purchase(all, crystal.Name, 2), "ignore unrelated, zero and already completed purchases");
        Check(book.Purchase(filtered, ore.Name, uint.MaxValue) && filtered.Items.Single().Quantity == 0 &&
            book.Lists.Count == 2 && book.Active == all && all.Items[0].Quantity == 3,
            "retire an inactive list without spilling excess to the active one");
        Check(book.Purchase(all, ore.Name, 4) && book.Active == original && original.Items[0].Quantity == 12,
            "completing the active list selects the next without applying excess");
        var stale = new MarketShoppingList { Name = original.Name, Items = [ore] };
        Check(!book.Purchase(stale, ore.Name, 10) && original.Items[0].Quantity == 12,
            "a stale reference with the same name cannot affect another list");
        Console.WriteLine($"PASS 985 · {checks} independent shopping list checks");
    }
}
