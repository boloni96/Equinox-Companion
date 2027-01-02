using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class CollectionChestPacing1088Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int count = 0;
        void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException("Collection chest pacing · " + name);
            count++;
        }

        var start = DateTimeOffset.UnixEpoch;
        DateTimeOffset At(int ms) => start.AddMilliseconds(ms);
        const uint page = 20001;
        var source = new ChestStack(page, 0, 65, 20, false, 999);
        var neighbour = new ChestStack(page, 1, 87, 10, false, 999);
        var bag = new ChestStack(1, 4, 65, 8, false, 999);
        var move = new ChestMove(source, bag, 20);
        var empty = new ChestStack(page, 0, 0, 0, false, 0, false);
        ChestStack[] after = [empty, neighbour];

        ChestSnapshotGate Prime(ChestStack[] rows)
        {
            var gate = new ChestSnapshotGate();
            var tab = rows[0].Container;
            if (gate.Observe(1, 2, 3, tab, rows, At(0)) || !gate.Observe(1, 2, 3, tab, rows, At(750)))
                throw new InvalidOperationException("Could not settle the original collection tab.");
            return gate;
        }

        void Fast(ChestMove step, ChestStack[] before, ChestStack[] slots, string name)
        {
            var gate = Prime(before);
            var tab = step.Source.Container;
            int held = step.Destination.Quantity;
            Check(CollectionStoragePolicy.SeedChest(gate, step, step, 1, held, held + step.Quantity,
                      1, 2, 3, tab, slots, At(1000)) &&
                  !gate.Observe(1, 2, 3, tab, slots, At(1199)) &&
                  gate.Observe(1, 2, 3, tab, slots, At(1200)), name);
        }
        Fast(move, [source, neighbour], after, "full withdrawal into an existing bag stack");
        Fast(move with { Quantity = 7 }, [source, neighbour], [source with { Quantity = 13 }, neighbour],
            "exact remainder from a split stack");
        var crystal = new ChestStack(22001, 0, 2, 20, false, 9999);
        Fast(new(crystal, crystal with { Container = 2001, Quantity = 9979 }, 20),
            [crystal], [crystal with { Quantity = 0 }], "crystal slot retains its identity at zero");

        void Slow(ChestStack[] slots, string name, ulong owner = 1, ulong company = 2, uint world = 3)
        {
            var gate = Prime([source, neighbour]);
            CollectionStoragePolicy.SeedChest(gate, move, move, 1, 8, 28, owner, company, world, page, slots, At(1000));
            Check(!gate.Observe(owner, company, world, page, slots, At(1749)) &&
                  gate.Observe(owner, company, world, page, slots, At(1750)), name);
        }
        Slow([empty, neighbour with { Quantity = 9 }], "neighbour changed");
        Slow([source, neighbour], "stale chest after confirmed bag gain");
        Slow([source with { Quantity = 1 }, neighbour], "unexpected remainder");
        Slow(after, "new character", owner: 4);
        Slow(after, "new company", company: 4);
        Slow(after, "different world", world: 4);

        var drift = Prime([source, neighbour]);
        CollectionStoragePolicy.SeedChest(drift, move, move, 1, 8, 28, 1, 2, 3, page, after, At(1000));
        ChestStack[] changed = [empty, neighbour with { CanDeposit = false }];
        Check(!drift.Observe(1, 2, 3, page, changed, At(1190)) &&
              !drift.Observe(1, 2, 3, page, changed, At(1939)) &&
              drift.Observe(1, 2, 3, page, changed, At(1940)), "new permission change restarts settling");

        bool Accepted(ChestMove? expected, ChestMove actual, int moves = 1, int before = 8, int held = 28,
            ulong owner = 1, ulong company = 2, uint world = 3, uint tab = page) =>
            CollectionStoragePolicy.SeedChest(Prime([source, neighbour]), expected, actual, moves, before,
                held, owner, company, world, tab, after, At(1000));
        Check(!Accepted(null, move), "missing expected transfer");
        Check(!Accepted(move, move with { Destination = bag with { Slot = 5 } }), "different bag target");
        Check(!Accepted(move, move with { Source = source with { Hq = true } }), "quality changed");
        Check(!Accepted(move, move, moves: 0) && !Accepted(move, move, moves: 2), "exactly one transfer");
        Check(!Accepted(move, move, held: 27) && !Accepted(move, move, held: 29), "exact bag gain");
        Check(!Accepted(move, move, before: -1, held: 19), "invalid starting bag count");
        Check(!Accepted(move, move, owner: 0) && !Accepted(move, move, company: 0) &&
              !Accepted(move, move, world: 0), "missing identity");
        Check(!Accepted(move, move, tab: 20002), "receipt from a different tab");
        var saddle = move with { Source = source with { Container = 4000 } };
        Check(!Accepted(saddle, saddle, tab: 4000), "saddlebag cannot seed a chest");

        var received = At(12000);
        void Next(int heartbeatMs, int expectedMs)
        {
            var next = CollectionStoragePolicy.NextChestRead(received, received.AddMilliseconds(heartbeatMs));
            Check(next == received.AddMilliseconds(expectedMs), $"heartbeat at {heartbeatMs} ms");
        }
        Next(0, 0);
        Next(1500, 1500);
        Next(2000, 2000);
        Next(2500, 2500);
        Next(3000, 3000);
        Next(3001, 2000);
        Next(10000, 2000);
        Console.WriteLine($"Collection chest pacing · {count} checks passed");
    }
}
