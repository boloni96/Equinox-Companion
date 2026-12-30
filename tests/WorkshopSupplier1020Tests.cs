using System.Numerics;
using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class WorkshopSupplier1020Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool result,string reason)
        {
            if(!result)throw new InvalidOperationException("Workshop supplier · "+reason);
            checks++;
        }
        // IDs are ENpcBase, not LGB instance IDs or map markers. Coordinates
        // in the older districts come from both divisions' Level rows.
        (uint Zone,uint Npc,Vector3 Main,Vector3 Sub)[] districts=[
            (339,1005633,new(-10.3723f,6.49953f,7.38385f),new(-711.384f,6.49953f,-714.372f)),
            (340,1005647,new(34.3029f,66.455f,-146.051f),new(-557.949f,66.455f,-669.697f)),
            (341,1005640,new(-14.1904f,-7.54962f,-114.338f),new(-589.662f,-7.54962f,-718.19f)),
            (641,1019101,new(-37,20,49),new(-753,20,-741)),
            (979,1039487,new(-51.5f,-21,49),new(-753,-21,-755.5f))];
        foreach(var d in districts)
        {
            foreach(int plot in new[]{1,30,31,60})
            {
                var route=HousingFrameSupplier.ForPlot(d.Zone,plot)!;
                var expected=plot<=30?d.Main:d.Sub;
                var other=plot<=30?d.Sub:d.Main;
                Check(route.BaseId==d.Npc,"district supplier identity");
                Check(Vector3.Distance(route.Approach([]),expected)<0.01f,"missing Level and layout rows");
                var liveLayout=expected+new Vector3(0.45f,0.2f,0.3f);
                Check(route.Approach([other,liveLayout,expected+new Vector3(8,0,9)])==liveLayout,
                    "prefer the closest same-division placement");
                Check(route.Approach([Vector3.Zero,new(float.NaN,1,1),other])==route.Landmark,
                    "ignore invalid and opposite-division data");
            }
        }
        Check(HousingFrameSupplier.ForPlot(649,1)==null,"no route in a workshop interior");
        Check(HousingFrameSupplier.ForPlot(641,0)==null && HousingFrameSupplier.ForPlot(641,61)==null,
            "reject invalid plots");
        Console.WriteLine($"PASS Companion 1020 · {checks} workshop supplier checks");
    }
}
