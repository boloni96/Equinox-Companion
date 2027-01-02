using EquinoxCompanion;
using System.Runtime.CompilerServices;

internal static class GardenFallback1092Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int count=0;
        void Check(bool ok,string why){
            if(!ok)throw new InvalidOperationException("Garden fallback · "+why);
            count++;
        }
        var main=new GardenTender("main",2);
        var assigned=new GardenTender("assigned",2);
        var unavailable=main with {LoginBlocked=true};
        string Pick(bool prefer,params GardenTender[] candidates)=>
            GardenAdventureJobs.Tender("main","assigned",2,candidates,prefer);
        Check(Pick(false,main,assigned)=="main","care prefers the starting character");
        Check(Pick(true,main,assigned)=="assigned","assigned visitor still preferred");
        Check(Pick(false,unavailable,assigned)=="assigned","visitor fallback after a login restriction");
        Check(Pick(true,main,assigned with {LoginBlocked=true})=="main","blocked preferred inspector");
        Check(Pick(false,unavailable,new("visitor",2))=="visitor","other verified visitor");
        Check(Pick(false,unavailable,assigned with {LoginBlocked=true})=="","no visitor available");
        Check(Pick(false,unavailable,new("wrong-region",1))=="","no visitor in reach");
        Check(Pick(false,unavailable)=="","switching disabled");
        Check(GardenAdventureJobs.ValidPlot("Mist",1,1),"main division");
        Check(GardenAdventureJobs.ValidPlot("Mist",30,60),"subdivision");
        Check(!GardenAdventureJobs.ValidPlot(null,1,1),"missing district");
        Check(!GardenAdventureJobs.ValidPlot("unknown",1,1),"unsupported district");
        Check(!GardenAdventureJobs.ValidPlot("Mist",0,1),"missing ward");
        Check(!GardenAdventureJobs.ValidPlot("Mist",1,61),"invalid plot");
        Check(!GardenAdventureJobs.AssignedReachable(1,2),"unreachable gardener");
        Check(!GardenAdventureJobs.AssignedReachable(0,2),"unconfirmed home");
        Check(GardenAdventureJobs.AssignedReachable(2,2),"same region");
        Check(GardenAdventureJobs.AssignedReachable(3,4),"Oceania");
        Console.WriteLine($"Garden fallback · {count} checks passed");
    }
}
