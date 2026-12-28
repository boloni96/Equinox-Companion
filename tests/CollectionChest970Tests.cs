using System.Runtime.CompilerServices;
using EquinoxCompanion;
using static EquinoxCompanion.CollectionTabAction;

internal static class CollectionChest970Tests
{
    [ModuleInitializer] internal static void Run()
    {
        var checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new InvalidOperationException("Collection FC chest · " + why);
            checks++;
        }
        var start = DateTimeOffset.UnixEpoch.AddMinutes(1);
        var gate = new CollectionChestAccess();
        CollectionTabAction Tick(int ms, uint page, int access, bool selectable = true, bool ready = true) =>
            gate.Observe(page, ready, access, selectable, start.AddMilliseconds(ms));

        // One donor with a mixture of no access, view, deposit, withdrawal and a hidden tab.
        for (int access = 0; access < 3; access++)
        {
            var page = 20000u + (uint)access;
            var at = access * 3000;
            Check(Tick(at, page, access, false) == Wait &&
                Tick(at + 1999, page, access, false) == Wait &&
                Tick(at + 2000, page, access, false) == SkipDenied, $"permission {access} on tab {access + 1}");
        }
        Check(Tick(9000, 20003, 3) == Select, "full access after three denied tabs");
        Check(Tick(9100, 20004, 3, false) == Wait && Tick(14099, 20004, 3, false) == Wait &&
            Tick(14100, 20004, 3, false) == SkipUnavailable, "hidden allowed tab has a separate five-second wait");
        Check(Tick(14200, 22001, 3) == Select, "accessible crystals after missing item tab");
        Check(Tick(14300, 22001, 2) == Wait && Tick(16300, 22001, 2) == SkipDenied,
            "a visible deposit-only crystal tab cannot authorize withdrawals");

        gate = new CollectionChestAccess();
        Check(Tick(0, 20000, 0) == Wait && Tick(1999, 20000, 3) == Select &&
            Tick(2000, 20000, 0) == Wait, "loading permissions can resolve and selection resets the timer");
        Check(Tick(4000, 20000, 0, ready:false) == Wait && Tick(6000, 20000, 0) == Wait &&
            Tick(8000, 20000, 0) == SkipDenied, "busy time cannot confirm a denial");
        Check(Tick(8100, 20001, 3, ready:false) == Wait, "a locked window cannot select a visible tab");
        Check(Tick(8200, 20001, 3, false) == Wait && Tick(13300, 20001, 3, false, false) == Wait &&
            Tick(14000, 20001, 3, false) == Wait && Tick(18000, 20001, 3) == Select,
            "busy chest resets missing controls and a late control can be selected");
        Check(Tick(18100, 20002, 0) == Wait && Tick(20000, 20002, 3, false) == Wait &&
            Tick(24000, 20002, 3, false) == Wait && Tick(24999, 20002, 1) == Wait &&
            Tick(26998, 20002, 1) == Wait && Tick(26999, 20002, 1) == SkipDenied,
            "denied and missing control timers never carry into one another");
        Check(Tick(27000, 20003, 3, false) == Wait && Tick(32000, 22001, 3, false) == Wait &&
            Tick(37000, 22001, 3, false) == SkipUnavailable, "crystal tab starts a fresh missing control timer");
        Check(Tick(38000, 20003, 1) == Wait && Tick(40000, 20004, 1) == Wait,
            "denied times are scoped to one page");
        var time = 42000;
        foreach (uint other in new uint[] { 0, 4000, 20005, 22000, 27000 })
        {
            Check(Tick(time, other, 3) == Wait && Tick(time + 1, 20004, 1) == Wait,
                $"non-chest page {other} cannot be selected and clears the previous wait");
            time += 2500;
        }
        gate = new CollectionChestAccess();
        Check(Tick(time, 20004, 1) == Wait, "next donor gets independent access checks");

        var source = new ChestStack(20000, 7, 200, 8, true, 99);
        var target = new ChestStack(0, 4, 200, 94, true, 99);
        var move = new ChestMove(source, target, 5);
        bool Confirm(ChestMove step) => CollectionStoragePolicy.ConfirmedChestStep(step, step, 1);
        Check(CollectionStoragePolicy.ConfirmedChestStep(move, new(source, target, 5), 1),
            "an identical live withdrawal may complete the step");
        Check(Confirm(new(source with { Container = 20004 }, target with { Container = 3 }, 5)),
            "last item tab and fourth bag are valid");
        Check(!CollectionStoragePolicy.ConfirmedChestStep(null, move, 1) &&
            !CollectionStoragePolicy.ConfirmedChestStep(move, move, 0) &&
            !CollectionStoragePolicy.ConfirmedChestStep(move, move, 2), "exactly one expected move");
        Check(!Confirm(move with { Quantity = 0 }) && !Confirm(move with { Quantity = -1 }),
            "no zero or negative withdrawal");
        foreach (var changed in new[] {
            move with { Source = source with { Slot = 8 } },
            move with { Source = source with { Hq = false } },
            move with { Destination = target with { Slot = 1 } },
            move with { Quantity = 4 }
        })
            Check(!CollectionStoragePolicy.ConfirmedChestStep(move, changed, 1), "exact source, target, quality and quantity");
        foreach (uint invalid in new uint[] { 4000, 19999, 20005, 22000, 27000 })
            Check(!Confirm(move with { Source = source with { Container = invalid } }), $"reject source {invalid}");
        Check(!Confirm(move with { Destination = target with { Container = 4 } }) &&
            !Confirm(move with { Destination = target with { Container = 2001 } }),
            "regular items only go to bags");
        var shards = new ChestStack(22001, 4, 6, 1000, false, 9999);
        var wallet = shards with { Container = 2001, Quantity = 9995 };
        Check(Confirm(new(shards, wallet, 4)) && !Confirm(new(shards, target, 4)),
            "crystals only go to the crystal inventory");
        Console.WriteLine($"PASS 970 Collection chest · {checks} checks · permissions, tab readiness and one confirmed withdrawal");
    }
}
