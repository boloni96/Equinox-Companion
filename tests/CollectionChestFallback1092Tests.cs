using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class CollectionChestFallback1092Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int count = 0;
        void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException("Collection chest fallback · " + name);
            count++;
        }

        var gate = new CollectionChestArrival();
        const CollectionChestObstacle missing = CollectionChestObstacle.NoRoute;
        bool At(int second, CollectionChestObstacle why = CollectionChestObstacle.NoRoute, bool idle = true) =>
            gate.Unavailable(why, idle, DateTimeOffset.UnixEpoch.AddSeconds(second));
        bool Wait(int start, CollectionChestObstacle why) =>
            Enumerable.Range(start, 15).All(s => !At(s, why));

        foreach (var why in new[] { missing, CollectionChestObstacle.NoMembership, CollectionChestObstacle.FailedInteraction })
        {
            gate.Reset();
            Check(Wait(0, why) && At(15, why), "wait for stable " + why);
        }
        gate.Reset();
        Check(Wait(0, missing) && !At(15, idle: false) && Wait(16, missing), "movement, transfer or UI interrupts");
        gate.Reset();
        Check(Wait(0, missing) && Wait(15, CollectionChestObstacle.NoMembership), "new reason has its own grace");
        gate.Reset();
        Check(Wait(0, missing) && Wait(30, missing), "no time counted while unobserved");
        gate.Reset();
        Check(Wait(0, missing) && !At(15, CollectionChestObstacle.None) && Wait(16, missing), "a reachable chest resets");
        gate.Reset();
        Check(Wait(0, missing) && Wait(0, missing), "clock changed");
        Queue<uint> pages = new(new uint[] { 20000, 20001, 20002, 20003, 20004, 22001, 27001, 27000 });
        Check(CollectionChestArrival.SkipPages(pages, t => t) == 6 &&
              pages.SequenceEqual(new uint[] { 27001, 27000 }), "preserve later storerooms");
        Check(CollectionChestArrival.SkipPages(pages, t => t) == 0 && pages.Count == 2, "other pages untouched");
        pages = new(new uint[] { 22001 });
        Check(CollectionChestArrival.SkipPages(pages, t => t) == 1 && pages.Count == 0, "only crystals left");
        Check(CollectionChestArrival.SkipPages(pages, t => t) == 0, "already drained");
        Console.WriteLine($"Collection chest fallback · {count} checks passed");
    }
}
