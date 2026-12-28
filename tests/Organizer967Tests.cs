using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class Organizer967Tests
{
    [ModuleInitializer] internal static void Run()
    {
        var checks = 0;
        void Check(bool ok, string reason) {
            if (!ok) throw new InvalidOperationException("Organizer display · " + reason);
            checks++;
        }
        var view = new OrganizerPlanRows();
        const uint item = 8_904;
        RetrieverStock[] stock = [
            new(1, "One", item, "Ore", 7, null),
            new(2, "Two", item, "Ore", 3, null, true),
            new(1, "One", 60, "Wood", 2, null)
        ];
        var hover = view.HolderDetails(stock, RetrievalQuality.Any, item);
        Check(hover == "One: 7\nTwo: 3", "matching retainers only");
        Check(Enumerable.Range(0, 600).All(_ => ReferenceEquals(hover,
            view.HolderDetails(stock, RetrievalQuality.Any, item))), "unchanged hover reuses text");
        Check(view.HolderDetails(stock, RetrievalQuality.HqOnly, item) == "Two: 3" &&
              view.HolderDetails(stock, RetrievalQuality.NqOnly, item) == "One: 7", "quality refresh");
        Check(view.HolderDetails(stock, RetrievalQuality.NqOnly, 60) == "One: 2", "hover changed");
        Check(view.HolderDetails([stock[2] with {Quantity=9}], RetrievalQuality.NqOnly, 60) == "One: 9" &&
              view.HolderDetails([], RetrievalQuality.NqOnly, 60) == "", "new stock or character");

        var plan = Enumerable.Range(1, 50_000).Select(i => new RetrievalEntry((uint)i, "Item", 1)).ToArray();
        var calls = 0;
        uint target = 50_000;
        StorageRoute[] Resolve() {
            calls++;
            return PlanItemScope.Restrict([new(0, 1, [], [target])], plan.Select(e => e.ItemId), _ => 0);
        }
        Check(Enumerable.Range(0, 600).All(_ => view.HasMovements(0, plan, Resolve)) && calls == 1,
            "one rule calculation across 600 identical frames");
        target++;
        Check(!view.HasMovements(1, plan, Resolve) && calls == 2, "changed filters refresh button");
        Check(!view.HasMovements(1, plan, Resolve) && calls == 2, "empty result cached");
        plan = [..plan, new(target, "Added", 1)];
        Check(view.HasMovements(1, plan, Resolve) && calls == 3, "replaced plan refreshes button");
        Console.WriteLine($"PASS 967 Organizer · {checks} checks · bell tooltips and 50,000-item movement scope");
    }
}
