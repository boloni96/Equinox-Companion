using EquinoxCompanion;
using System.Runtime.CompilerServices;

internal static class CollectionStorageTests
{
    [ModuleInitializer]
    internal static void Run()
    {
        static void Check(bool value, string why)
        {
            if (!value) throw new Exception("Collection storage: " + why);
        }
        foreach (var page in new uint[] { 0, 1000, 3204, 10000, 22000, 25000, 25002, 25014, 25200, 27012 })
            Check(CollectionStoragePolicy.Source(page) == CollectionStorageSource.None,
                "equipped, placed, gil, unrelated and unrecognized pages are never scanned");
        Check(CollectionStoragePolicy.Source(3200) == CollectionStorageSource.Armoury &&
            CollectionStoragePolicy.Source(4000) == CollectionStorageSource.Saddlebag &&
            CollectionStoragePolicy.Source(4100) == CollectionStorageSource.PremiumSaddlebag &&
            CollectionStoragePolicy.Source(27011) == CollectionStorageSource.Indoor &&
            CollectionStoragePolicy.Source(27200) == CollectionStorageSource.Outdoor &&
            CollectionStoragePolicy.Source(22001) == CollectionStorageSource.FcChest, "independent checkboxes");

        var saddle = new ChestStack(4000, 1, 200, 8, true, 99);
        var empty = new ChestStack(0, 10, 0, 0, false, 0);
        var half = new ChestStack(1, 10, 200, 94, true, 99);
        var local = CollectionStorageSource.Saddlebag;
        var denied = saddle with { Slot = 2, CanDeposit = false };
        var other = saddle with { Slot = 3, Hq = false };
        var move = CollectionStoragePolicy.Next(local, 4000, [denied, other, saddle], [half, empty],
            k => k.Hq ? int.MaxValue : 0, _ => true, out var full, out _);
        Check(move == new ChestMove(saddle, empty, 8) && !full, "exact HQ tradable copy into an empty bag slot");
        Check(CollectionStoragePolicy.Next(local, 4000, [saddle], [half], _ => 99, _ => true,
            out full, out _) == null && full, "send a batch when local copies no longer fit");
        Check(CollectionStoragePolicy.Next(local, 4000, [saddle], [empty], _ => 4, _ => true,
            out full, out var partial) == null && !full && partial, "no local stack split or over-withdrawal");
        Check(CollectionStoragePolicy.Next(local, 4000, [saddle], [empty], _ => 99, _ => false,
            out full, out _) == null && !full, "never take protected gear");
        Check(CollectionStoragePolicy.Next(CollectionStorageSource.PremiumSaddlebag, 4000,
            [saddle], [empty], _ => 99, _ => true, out _, out _) == null, "unselected sources stay untouched");

        var fc = CollectionStorageSource.FcChest;
        var from = saddle with { Container = 20000 };
        Check(CollectionStoragePolicy.Next(fc, 20000, [from], [half], _ => 8, _ => true,
            out full, out _) == new ChestMove(from, half, 5) && !full, "FC stacks can merge up to capacity");
        Check(CollectionStoragePolicy.Next(fc, 20000, [from], [half], _ => 3, _ => true,
            out _, out _)?.Quantity == 3, "honor remaining plan amounts");
        var shards = new ChestStack(22001, 4, 6, 1000, false, 9999);
        var wallet = shards with { Container = 2001, Quantity = 9995 };
        Check(CollectionStoragePolicy.Next(fc, 22001, [shards], [empty, wallet], _ => 1000, _ => true,
            out full, out _) == new ChestMove(shards, wallet, 4) && !full, "use the matching crystal slot only");
        Check(CollectionStoragePolicy.Next(fc, 22001, [shards], [empty, wallet with { Quantity = 9999 }],
            _ => 1000, _ => true, out full, out _) == null && full, "trade at the crystal cap");
        Check(CollectionStoragePolicy.Confirmed(4, 12, 8, 1, 8) &&
            !CollectionStoragePolicy.Confirmed(4, 13, 8, 1, 8) &&
            !CollectionStoragePolicy.Confirmed(4, 12, 8, 2, 8) &&
            !CollectionStoragePolicy.Confirmed(4, 12, 8, 1, 6),
            "only one verified move and the exact bag delta qualify for delivery");
        Console.WriteLine("Collection storage source boundaries, quantities, capacity and receipts passed.");
    }
}
