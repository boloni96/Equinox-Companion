using EquinoxCompanion;
using System.Runtime.CompilerServices;
using System.Text.Json;

internal static class VoyageWearTests
{
    [ModuleInitializer]
    internal static void CheckWear()
    {
        static void Check(bool ok, string reason)
        {
            if (!ok) throw new Exception("Voyage wear: " + reason);
        }

        var history = new SubmarineWear();
        ushort[] build = [1, 2, 3, 4];
        uint[] trip = [7, 10, 0, 0, 0];
        int[] full = [30000, 30000, 30000, 30000];
        int[] after = [24000, 20000, 15000, 22000];
        PartService[] Forecast(long due) => history.Forecast("8", 1, 72, build, [7, 10], due, [1, 2, 3, 4]);
        bool Read(long now, long due, int[] health) => history.Observe("8", 1, 72, build, trip, due, health, now);
        Check(Forecast(0).All(p => p.Samples == 0 && p.Cost(3) == 3 * p.Kits), "conservative defaults");
        Check(!Read(4, 40, [0, 0]) && !Read(5, 40, [30001, 0, 0, 0]), "discard partial and invalid reads");
        Read(10, 0, full);
        Read(13, 40, after);
        Check(!Read(14, 40, after) && history.Profiles.Count == 0, "no repeated saves or premature samples");
        var snapshot = history.Snapshot();
        history = JsonSerializer.Deserialize<SubmarineWear>(JsonSerializer.Serialize(snapshot))!;
        Read(40, 40, after);
        var measured = Forecast(40);
        Check(measured.Select(x => x.Interval).SequenceEqual([5, 3, 2, 4]) &&
              measured.Select(x => x.Remaining).SequenceEqual(new int?[] {4, 2, 1, 3}), "part-specific wear across reload");
        Check(!Read(42, 40, after) && Forecast(40).All(x => x.Samples == 1) &&
              snapshot.Profiles.Count == 0, "one sample per receipt and independent snapshot");
        Check(history.Forecast("8", 1, 72, build, [10, 7], 40)[0].Samples == 0 &&
              history.Forecast("8", 1, 72, [5, 2, 3, 4], trip, 40)[0].Samples == 0 &&
              history.Forecast("8", 1, 73, build, trip, 40)[0].Samples == 0 &&
              history.Forecast("9", 1, 72, build, trip, 40)[0].Samples == 0 &&
              history.Forecast("8", 0, 72, build, trip, 40)[0].Samples == 0,
              "isolate route order, build, registration, company and slot");
        Check(Forecast(99)[0].Remaining == null, "unknown subsequent trip must invalidate current condition");

        Read(43, 0, after);
        Read(44, 70, after);
        Check(Forecast(70)[0].Remaining == 3, "reserve wear for voyage in progress");
        Read(46, 70, [18000, 10000, 0, 14000]);
        Check(Forecast(70)[0].Remaining == 3, "avoid double charging departure wear");
        Check(!history.Observe("8", 1, 72, build, trip, 0, after, 71, collected: 60),
              "wrong receipt cannot consume a pending measurement");
        history.Observe("8", 1, 72, build, [], 0, [18000, 10000, 0, 14000], 71, collected: 70);
        Check(Forecast(70).Select(p => p.Samples).SequenceEqual([2, 2, 1, 2]), "match cleared report and ignore clipped loss");
        Read(74, 0, [18000, 10000, 30000, 14000]);
        Check(Forecast(0)[2].Remaining == 2 && Forecast(0)[2].Samples == 1, "repair refreshes condition without teaching wear");

        Read(100, 140, full);
        Read(140, 140, full);
        Check(Forecast(140)[0].Samples == 2, "unchanged return can wait for condition refresh");
        Read(141, 140, after);
        Read(142, 140, full);
        Check(Forecast(140)[0].Samples == 3, "delayed damage observed once");
        Read(151, 199, after);
        Read(200, 199, [30000, 19000, 14000, 21000]);
        Check(Forecast(199)[0].Samples == 3 && Forecast(199)[1].Samples == 3, "reject repaired comparisons");
        Read(210, 230, full);
        Read(250, 249, after);
        Check(Forecast(249)[0].Samples == 3, "never infer a drop across different timers");
        for (int t = 300; t < 400; t += 10)
        {
            Read(t, t + 5, full);
            Read(t + 5, t + 5, [20000, 20000, 20000, 20000]);
        }
        Check(Forecast(395).All(x => x.Samples == 8 && x.Interval == 3), "use recent measurements only");

        VesselBudget[] fleet = [new(5, measured), new(3, [new(2, 2, 2)])];
        Check(VoyageBudget.Count(fleet, 80, 0) == 2 && VoyageBudget.Count(fleet, 80, 3) == 4 &&
              VoyageBudget.Count(fleet, 80, 5) == 5 && VoyageBudget.Count(fleet, 80, 7) == 6 &&
              VoyageBudget.Count(fleet, 15, 100) == 3, "staggered kits and fuel across mixed launches");
        Console.WriteLine("PASS voyage wear, route and build matching, reload, partial repairs and mixed fleet budgets");
    }
}
