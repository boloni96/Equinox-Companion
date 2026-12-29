using System.Runtime.CompilerServices;
using EquinoxCompanion;
using HoverRule = EquinoxCompanion.TradeInventoryHover;

internal static class TradeInventoryHoverTests
{
    [ModuleInitializer]
    internal static void Run()
    {
        static void Check(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException("Trade inventory hover · " + reason);
        }

        var add = HoverRule.Action(true, false, false);
        var remove = HoverRule.Action(false, true, false);
        Check(add == 1 && remove == -1 && HoverRule.Action(false, false, false) == 0 &&
            HoverRule.Action(true, true, false) == 0 && HoverRule.Action(true, false, true) == 0 &&
            HoverRule.Action(false, true, true) == 0, "only Shift or Alt alone can change the selection");

        for (var page = 0; page < 4; page++)
        {
            Check(HoverRule.BagPage("InventoryGrid", page) == page &&
                HoverRule.BagPage($"InventoryGrid{page % 2}", page / 2) == page &&
                HoverRule.BagPage($"InventoryGrid{page}E", 0) == page, $"all inventory layouts, page {page + 1}");
        }
        Check(HoverRule.BagPage("InventoryGrid", -1) == -1 && HoverRule.BagPage("InventoryGrid", 4) == -1 &&
            HoverRule.BagPage("InventoryGrid0", 2) == -1 && HoverRule.BagPage("InventoryGrid4E", 0) == -1 &&
            HoverRule.BagPage("RetainerGrid", 0) == -1, "ignore invalid tabs and other inventories");

        var map = new TradeItemKey(6689, false);
        var nq = new TradeItemKey(100, false);
        var hq = new TradeItemKey(100, true);
        Check(HoverRule.FromHoveredItem(100) == nq && HoverRule.FromHoveredItem(1_000_100) == hq &&
            HoverRule.FromHoveredItem(500_100) == default && HoverRule.FromHoveredItem(1_500_100) == default &&
            HoverRule.FromHoveredItem(0) == default && HoverRule.FromHoveredItem(ulong.MaxValue) == default,
            "decode only ordinary or HQ items from the current hover");
        TradeBagSlot[] bags = [
            new(0, 20, map.Item, false, 1, 1, true),
            new(0, 0, nq.Item, false, 23, 999, true), new(3, 8, nq.Item, false, 40, 999, true),
            new(1, 2, hq.Item, true, 7, 999, true), new(2, 3, nq.Item, false, 9, 999, false),
            new(2, 4, nq.Item, false, -1, 999, true), new(10000, 0, nq.Item, false, 50, 999, true),
            new(2001, 0, 2, false, 234, 9999, true)
        ];
        var selected = new Dictionary<TradeItemKey, int>();
        bool Hover(TradeItemKey key, int action) => HoverRule.Apply(selected, key, action, HoverRule.Available(bags, key));
        Check(Hover(map, add) && selected[map] == 1 && Hover(map, remove) && !Hover(map, remove),
            "add and remove one map without duplicate changes");
        Check(Hover(nq, add) && selected[nq] == 63 && Hover(hq, add) && selected[hq] == 7 &&
            HoverRule.Available(bags, new(2, false)) == 234, "count only tradable bag stacks of the same quality and crystals");
        selected[nq] = 5;
        Check(!Hover(nq, add) && selected[nq] == 5, "repeated Shift preserves an edited quantity");
        Check(HoverRule.Apply(selected, hq, remove, 0) && selected.Count == 1 && selected[nq] == 5,
            "Alt removes only the chosen quality even after its stock drops to zero");
        Check(!HoverRule.Apply(selected, default, add, 1) && !HoverRule.Apply(selected, new(1, false), add, 1) &&
            !HoverRule.Apply(selected, hq, add, 0) && !HoverRule.Apply(selected, hq, add, -1) &&
            !Hover(nq, 0) && !Hover(hq, 2) && selected.Count == 1 && selected[nq] == 5,
            "invalid gestures, unavailable items, gil and empty slots do nothing");
        Console.WriteLine("PASS Trade inventory hover · modifiers, layouts, stacks, quality and edited quantities");
    }
}
