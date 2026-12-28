using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class BarracksApproach978Tests
{
    [ModuleInitializer] internal static void Run()
    {
        var flames=VentureRewardPolicy.Barracks(3)!;
        var lapse=TimeSpan.FromMilliseconds(250);
        if(!flames.KeepApproach(130,42,42,lapse) || flames.KeepApproach(130,42,41,lapse) ||
            flames.KeepApproach(130,0,0,lapse) || flames.KeepApproach(535,42,42,lapse) ||
            flames.KeepApproach(130,42,42,TimeSpan.FromSeconds(8)))
            throw new InvalidOperationException("Keep only a briefly obscured barracks approach to the same entrance.");
        Console.WriteLine("PASS 978 barracks approach · 5 target, zone and timeout checks");
    }
}
