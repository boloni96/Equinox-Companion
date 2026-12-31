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
        var fc=new Address("fc",5,339,4,42,0,false,false);
        void Interior(Address? location,bool? expected,uint world=5)
        {
            if(Plugin.GcAtFcInterior(fc,location,world)!=expected)
                throw new InvalidOperationException("FC scan interior · "+location);
            checks++;
        }
        Interior(fc,true);
        Interior(fc with{HouseId="chambers",Room=15},true);
        Interior(fc with{HouseId="workshop",Workshop=true},true);
        Interior(fc with{Apartment=true},false);
        Interior(fc with{Ward=5},false);
        Interior(fc with{Plot=43},false);
        Interior(fc with{TerritoryTypeId=340},false);
        Interior(fc with{WorldId=6},false);
        Interior(fc,false,6);
        Interior(null,null);
        Interior(fc with{TerritoryTypeId=0},null);
        Console.WriteLine($"GC scan FC arrival · {checks} checks passed");
    }
}
