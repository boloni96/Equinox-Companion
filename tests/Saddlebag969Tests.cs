using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class Saddlebag969Tests
{
    [ModuleInitializer] internal static void Run()
    {
        var checks = 0;
        void Check(bool ok, string reason) {
            if (!ok) throw new InvalidOperationException("Collection saddlebags · " + reason);
            checks++;
        }
        var start = DateTimeOffset.UnixEpoch.AddMinutes(1);
        var access = new CollectionSaddlebagAccess();
        SaddlebagAction Tick(int ms, bool visible = false, bool busy = false) =>
            access.Observe(visible, busy, start.AddMilliseconds(ms));

        Check(Tick(0) == SaddlebagAction.Open && Tick(0) == SaddlebagAction.Wait &&
            Tick(1999) == SaddlebagAction.Wait, "only one initial open");
        Check(Tick(2000) == SaddlebagAction.Open && Tick(2001) == SaddlebagAction.Wait &&
            Tick(4000) == SaddlebagAction.Wait && Tick(4999) == SaddlebagAction.Wait, "one retry at two seconds");
        Check(Tick(5000) == SaddlebagAction.Skip, "five seconds from the first request");
        var nextDonor = new CollectionSaddlebagAccess();
        Check(nextDonor.Observe(false, false, start.AddSeconds(5)) == SaddlebagAction.Open &&
            nextDonor.Observe(false, false, start.AddSeconds(11)) == SaddlebagAction.Skip,
            "independent donor and a late tick past the deadline");

        access = new CollectionSaddlebagAccess();
        Check(Tick(0, busy:true) == SaddlebagAction.Wait && Tick(6000) == SaddlebagAction.Open,
            "busy time does not start the timer");
        Check(Tick(8000, busy:true) == SaddlebagAction.Wait && Tick(14000, busy:true) == SaddlebagAction.Wait &&
            Tick(14001) == SaddlebagAction.Open, "busy resets a pending retry");
        Check(Tick(15000, visible:true) == SaddlebagAction.Read && Tick(15001) == SaddlebagAction.Open,
            "visible pages read immediately and reset the timer");
        Check(Tick(21000, visible:true, busy:true) == SaddlebagAction.Read &&
            Tick(21001, visible:true) == SaddlebagAction.Read && Tick(21002) == SaddlebagAction.Open,
            "visibility takes priority over busy and timeout");

        void Pages(uint[] input, int skipped, uint[] expected) {
            var pages = new Queue<uint>(input);
            Check(CollectionStoragePolicy.SkipClosedSaddlebags(pages, p => p) == skipped &&
                pages.SequenceEqual(expected), "page order for [" + string.Join(",", input) + "]");
        }
        Pages([], 0, []);
        Pages([4000,4001,4100,4101,20000,22001,27000], 4, [20000,22001,27000]);
        Pages([4001,4100,4101,20004], 3, [20004]);
        Pages([4100,4101], 2, []);
        Pages([4000,4001], 2, []);
        Pages([4101,27001,4000], 1, [27001,4000]);
        Pages([20001,4000,4100], 0, [20001,4000,4100]);
        Pages([0,4101], 0, [0,4101]);
        Console.WriteLine($"PASS 969 Saddlebags · {checks} checks · visibility, busy, retry limits and page order");
    }
}
