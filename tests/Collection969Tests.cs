using System.Numerics;
using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class Collection969Tests
{
    [ModuleInitializer] internal static void Run()
    {
        var checks = 0;
        void Check(bool ok, string reason) {
            if (!ok) throw new InvalidOperationException("Collection estate approach · " + reason);
            checks++;
        }
        const int plot = 17, target = plot - 1;
        var placards = Enumerable.Range(1, 60).Select(i => new Vector3(500 + 30*i, -20, 400)).ToArray();
        var landings = placards.Select(p => (Vector3?)(p + 10*Vector3.UnitZ)).ToArray();
        bool Walk(Vector3 position, int? current = null) =>
            NativeHousingPolicy.CanWalkFromPlot(plot, current, position, placards, landings);

        // Goblet 16/17. First recorded outdoor point after teleport, plot entry goal
        // and live entrance interaction point from the report. The placard is synthetic.
        var street = new Vector3(62.319f, -20.000002f, -14.248f);
        placards[target] = new(61, -20, -13);
        landings[target] = new Vector3(71.01302f, -20, -4.480289f);
        Check(Walk(street), "street outside the FC can reach the door without a plot ID");
        Check(Walk(new(68.29471f, -20.000002f, -5.374495f), plot), "at the entrance on the FC plot");
        Check(!Walk(street, 16) && !Walk(street, 18), "a conflicting live plot overrides proximity");
        var distant = new Vector3(-100, -20, 150);
        Check(!Walk(distant) && Walk(distant, plot), "only a verified matching plot can bypass street range");

        var origin = new Vector3(10, -20, 10);
        Vector3 Offset(float x, float y = 0) => origin + new Vector3(x, y, 0);
        placards[target] = Offset(12);
        landings[target] = Offset(30);
        Check(Walk(origin), "placard at 12 yalms");
        placards[target] = Offset(12.1f);
        Check(!Walk(origin), "outside placard range");
        placards[target] = Offset(1, 3.1f);
        Check(!Walk(origin), "placard on another level");
        placards[target] = Offset(30);
        landings[target] = Offset(18);
        Check(Walk(origin), "landing at 18 yalms without a nearby placard");
        landings[target] = Offset(18.1f);
        Check(!Walk(origin), "outside landing range");
        landings[target] = Offset(1, -3.1f);
        Check(!Walk(origin), "landing on another level");
        landings[target] = Offset(1, -3);
        Check(Walk(origin), "three yalms of elevation are allowed");

        placards[target] = Offset(8);
        landings[target] = Offset(11);
        placards[target - 1] = Offset(-8);
        landings[target + 1] = Offset(-11);
        Check(!Walk(origin), "ties with neighbouring plots do not identify the estate");
        placards[target - 1] = Offset(-4);
        landings[target + 1] = Offset(-6);
        Check(!Walk(origin), "neighbours are closer on both marker types");
        landings[target + 1] = Offset(-13);
        Check(Walk(origin), "landing uniquely closest despite a nearer neighbouring placard");
        placards[target - 1] = Offset(-10);
        landings[target + 1] = Offset(-6);
        Check(Walk(origin), "placard uniquely closest despite a nearer neighbouring landing");
        placards[target] = Offset(20);
        placards[target - 1] = Offset(-25);
        Check(!Walk(origin), "a uniquely closest but distant placard cannot validate a disputed landing");

        Check(!NativeHousingPolicy.CanWalkFromPlot(0, null, origin, placards, landings) &&
              !NativeHousingPolicy.CanWalkFromPlot(61, null, origin, placards, landings), "invalid plot numbers");
        Check(NativeHousingPolicy.CanWalkFromPlot(60, null, placards[59], placards, landings),
            "last subdivision plot uses its own layout index");
        Check(!Walk(new(float.NaN, 0, 0), plot) && !Walk(new(0, 0, float.PositiveInfinity), plot),
            "non-finite position even with a matching plot");
        Check(!NativeHousingPolicy.CanWalkFromPlot(plot, plot, origin, placards[..target], landings) &&
              !NativeHousingPolicy.CanWalkFromPlot(plot, plot, origin, placards, landings[..target]),
            "missing target geometry");
        placards[target] = Offset(2);
        landings[target] = null;
        Check(!Walk(origin, plot) && !Walk(origin), "missing landing");
        landings[target] = new Vector3(float.NaN, 0, 0);
        Check(!Walk(origin, plot), "invalid landing");
        landings[target] = Offset(2);
        placards[target] = new(float.PositiveInfinity, 0, 0);
        Check(!Walk(origin, plot) && !Walk(origin), "invalid placard");
        Console.WriteLine($"PASS 969 Collection · {checks} checks · FC street approach, plot conflicts and geometry");
    }
}
