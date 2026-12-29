using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Step = EquinoxCompanion.ShoppingBoardStep;

internal static class ShoppingDeparture988Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new InvalidOperationException("Shopping departure · " + why);
            checks++;
        }

        var start = new DateTimeOffset(2026, 12, 29, 7, 0, 0, TimeSpan.Zero);
        var visible = new HashSet<string>(StringComparer.Ordinal);
        var gate = new ShoppingBoardDeparture();
        ShoppingBoardDecision At(int ms, bool occupied = false, bool retainer = false, bool inventory = false) =>
            gate.Check(start.AddMilliseconds(ms), visible.Contains, retainer, inventory, occupied);

        Check(At(0).Step == Step.Ready, "leave immediately with no board open");
        visible.Add("UnrelatedWindow");
        Check(At(10).Step == Step.Ready && At(20, occupied:true).Step == Step.Settle,
            "never close unrelated windows or leave while occupied");
        visible.Add("ItemSearch");
        visible.Add("ItemSearchResult");
        foreach (var prompt in new[] { "SelectYesno", "SelectOk", "Request", "InputNumeric" })
        {
            visible.Add(prompt);
            Check(At(30, occupied:true).Step == Step.Confirmation, "protect " + prompt);
            visible.Remove(prompt);
        }
        foreach (var window in new[] { "RetainerSell", "RetainerSellList", "RetainerList" })
        {
            visible.Add(window);
            Check(At(40, occupied:true).Step == Step.Retainer, "preserve " + window);
            visible.Remove(window);
        }
        Check(At(50, retainer:true).Step == Step.Retainer, "retain control during retainer work");
        Check(At(60, inventory:true).Step == Step.Busy, "wait for inventory updates before closing results");

        gate = new ShoppingBoardDeparture();
        string[] children = ["ItemHistory", "ItemSearchHistory", "ItemSearchFilter", "ItemSearchSetting",
            "ItemSearchResult", "ItemSearch"];
        visible.UnionWith(children);
        int time = 0;
        foreach (var child in children)
        {
            var close = At(time, occupied:true);
            Check(close.Step == Step.Close && close.Addon == child, "close " + child + " before its parent");
            visible.Remove(child);
            time += 1100;
        }
        int last = time - 1100;
        Check(At(last + 999).Step == Step.Settle, "wait for the final window to settle");
        Check(At(last + 1100, occupied:true).Step == Step.Settle, "wait until the game releases control");
        Check(At(last + 1200).Step == Step.Ready, "depart with unrelated windows untouched");

        gate = new ShoppingBoardDeparture();
        visible.Add("ItemSearchResult");
        foreach (var ms in new[] { 0, 1000, 2000 })
        {
            var close = At(ms);
            Check(close.Step == Step.Close && close.Addon == "ItemSearchResult", "retry the same board window");
            Check(At(ms + 999).Step == Step.Settle, "throttle close attempts for one second");
        }
        Check(At(3000).Step == Step.Blocked, "stop after three unconfirmed closes");
        gate = new ShoppingBoardDeparture();
        Check(At(3100).Step == Step.Close, "a fresh travel request has its own retry budget");
        visible.Add("SelectYesno");
        Check(At(4200, occupied:true).Step == Step.Confirmation, "a purchase prompt takes priority over retry");
        Console.WriteLine($"PASS 988 · {checks} shopping departure checks");
    }
}
