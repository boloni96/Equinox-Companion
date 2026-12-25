using EquinoxCompanion;
using System.Runtime.CompilerServices;
using V=EquinoxCompanion.VenturePlanReport;

internal static class VenturePlanReportTests
{
    [ModuleInitializer]
    internal static void Run()
    {
        var profile=new VentureProfile(new("1","Retainer",16,90,1,200));
        var order=new VentureOrder(true,VentureMode.Plan,"Ore","restart");
        var plan=new VenturePlan([new(1,1),new(2,1)],VentureEnd.Stop,"v");
        var progress=new VentureProgress("vrestart",1,1,200);
        var task=new V.TaskInfo(2,"Ore",1,40,"");
        V.Prediction Predict(VentureProfile? p=null,VentureOrder? o=null,VentureProgress? saved=null,
            int free=8,int tokens=3,V.TaskInfo? work=null,bool cap=false)=>
            V.Predict(p??profile,100,o??order,(o??order).Mode==VentureMode.Plan?plan:null,
                saved??progress,work??task,cap,false,free,tokens,new SupplyForecast(2,tokens,1,0),new(Enabled:true));
        var upcoming=Predict();
        if(upcoming.Assigned!=1 || upcoming.Length!=2 || upcoming.Check!="" || !upcoming.Action.Contains("On return") ||
            upcoming.Assignment?.Name!="Ore" || progress.Assigned!=1 ||
            Predict(o:order with{Enabled=false}).Action!="Off" ||
            Predict(o:order with{Reset="another"}).Assigned!=0 ||
            !Predict(saved:progress with{Assigned=2}).Action.Contains("finished") ||
            !Predict(o:new(true,VentureMode.Collect)).Action.Contains("Collect only") ||
            !Predict(tokens:2).Check.Contains("reserve") || !Predict(tokens:0).Check.Contains("Insufficient") ||
            !Predict(free:1).Check.Contains("bag") || !Predict(p:new(profile.Row,"Market")).Check.Contains("bell") ||
            !Predict(o:new(true,VentureMode.Level),cap:true).Check.Contains("cap") ||
            !Predict(work:task with{Requirement="Requires gathering 900"}).Check.Contains("900"))
            throw new Exception("Incorrect saved assignment, completion, verification, funding or recovery preview");
        Console.WriteLine("PASS venture plans: steps, resets, collect, level cap, gear, reserve, bags and bell verification");
    }
}
