using System.Runtime.CompilerServices;
using EquinoxCompanion;
using A = EquinoxCompanion.PlanHoverAction;

internal static class OrganizerHover962Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks = 0;
        void Check(bool ok, string reason) {
            if (!ok) throw new InvalidOperationException("Inventory plan hover · " + reason);
            checks++;
        }

        const string plan = "Entrust Everything";
        var view = new OrganizerPlanRows();
        var items = Enumerable.Range(1, 3745).Select(i => new RetrievalEntry((uint)i, $"Item {i}", 1)).ToArray();
        items[10] = new(11, "Rosewood Log", 3);
        items[2200] = new(2201, "Hidden item", 7, 71, true);
        var selected = items.Select(e => e.ItemId).ToHashSet();
        Dictionary<uint,uint> recipes = new() { [2201] = 71 };
        var entrust = new EntrustSelection(new() { [2201] = 35 }, new() { [8] = 10 }, [5]);
        var temporary = new Dictionary<uint,int> { [2201] = 42 };
        const uint prism = 5071;
        var hq = ItemContextPolicy.Normalize(1_000_000 + prism);

        Check(view.Search(items, "wood").Single().ItemId == 11, "active search");
        Check(view.InventoryHover(true, items, 2201, 1) == A.Ignore &&
              view.InventoryHover(true, items, prism, -1) == A.Ignore, "no duplicate or missing-item fallthrough");
        Check(view.InventoryHover(true, items, hq, 1) == A.Add, "item outside the search from a different inventory");
        items = [..items, OrganizerPlanRows.InventoryEntry(prism, "Magicked Prism", 99, entrust)];
        Check(items[^1].Quantity == 1 && entrust.Keep.GetValueOrDefault(prism) == 0 &&
              view.Search(items, "wood").Length == 1, "Entrust default and retained search");
        Check(Enumerable.Range(0, 600).All(_ => view.InventoryHover(true, items, prism, 1) == A.Ignore),
            "held Shift, repeated stacks and HQ share a single entry");
        Check(OrganizerPlanRows.InventoryEntry(prism, "Prism", 12, null).Quantity == 12, "withdrawal quantity");

        Check(view.InventoryHover(true, items, 2201, -1) == A.Remove, "Alt targets the whole plan");
        var removed = RemovedPlanItem.Remove(plan, items, 2201, selected, recipes, entrust)!;
        items = removed.After;
        Check(view.InventoryHover(true, items, 2201, -1) == A.Ignore && !entrust.Keep.ContainsKey(2201) &&
              !selected.Contains(2201) && !recipes.ContainsKey(2201), "one removal while holding Alt");
        Check(view.InventoryHover(true, items, 2201, 1) == A.Add &&
              removed.Undo(plan, ref items, selected, recipes, entrust) &&
              items[2200].Quantity == 7 && items[2200].ReadyMaterial && recipes[2201] == 71 &&
              selected.Contains(2201) && entrust.Keep[2201] == 35, "immediate re-add restores item and settings");
        Check(entrust.CategoryKeep[8] == 10 && entrust.Protected.Single() == 5, "category and protection unchanged");
        Check(view.InventoryHover(false, items, 2201, -1) == A.SelectInventory &&
              view.InventoryHover(false, items, prism, 1) == A.SelectInventory &&
              TemporaryInventorySelection.Pick(temporary, 2201, -1, []) && items.Length == 3746,
            "Done restores temporary selections without changing plan");
        Check(view.InventoryHover(true, [], 2201, 1) == A.Add &&
              view.InventoryHover(true, [], 2201, -1) == A.Ignore, "empty plan and switching plans");
        var large = Enumerable.Range(1, 50_000).Select(i => new RetrievalEntry((uint)i,"Item",1)).ToArray();
        Check(view.InventoryHover(true, large, 50001, 1) == A.Add &&
              view.InventoryHover(true, large, prism, 1) == A.Ignore && view.InventoryHover(true, large, prism, -1) == A.Remove,
            "large plans accept new entries and preserve duplicate and removal behavior");
        Check(view.InventoryHover(true, items, 0, 1) == A.Ignore &&
              view.InventoryHover(true, items, prism, 0) == A.Ignore, "invalid input");
        Console.WriteLine($"PASS 962 Organizer inventory hover · {checks} checks · plan editing, temporary selection, Keep, undo and large plans");
    }
}
