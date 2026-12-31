using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Step=EquinoxCompanion.Plugin.GcParkingStep;

internal static class GcParkingTests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool? here,bool attempted,bool? available,Step expected)
        {
            if(Plugin.GcParkingDecision(here,attempted,available)!=expected)
                throw new InvalidOperationException($"FC scan landing · expected {expected} for {here}/{attempted}/{available}");
            checks++;
        }
        Check(true,false,false,Step.Arrived);
        Check(null,false,true,Step.Wait);
        Check(false,false,null,Step.Wait);
        Check(false,false,false,Step.Unavailable);
        Check(false,false,true,Step.Teleport);
        Check(null,true,null,Step.Wait);
        Check(true,true,null,Step.Arrived);
        Check(false,true,true,Step.Unavailable);
        Check(false,true,null,Step.Unavailable);
        Console.WriteLine($"GC scan FC arrival · {checks} checks passed");
    }
}
