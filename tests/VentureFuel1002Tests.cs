using System.Runtime.CompilerServices;
using EquinoxCompanion;
using B=EquinoxCompanion.SubmarineBuildSearch;
using F=EquinoxCompanion.VentureFuelPolicy;
using C=EquinoxCompanion.VentureCreditPolicy;

internal static class VentureFuel1002Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Fleet fuel estimate · "+reason);
            checks++;
        }
        // Two nearby one-stop alternatives. Distance allows one stop per trip.
        // EXP chooses 1, the next registration slot requires 10.
        var levels=new B.Level[31];
        levels[30]=new(30,40,0,0,0,0,0);
        var parts=new B.Part[5];
        for(ushort id=1;id<=4;id++)parts[id]=new(id,1,5,25,5,0,0,0,0);
        F.Tables tables=new(levels,new(parts,[
            new(0,1,new(0,0,0),0,0,0,0),
            new(1,1,new(0,0,0),15,100,1,500),
            new(10,1,new(0,0,0),15,100,20,100),
            new(11,1,new(0,0,0),15,100,20,800)
        ],[]),new(){[1]=1,[10]=3,[11]=9});
        F.TankVessel ship=new("A",new(0,1,30,"Level up",false),[3,4,1,2],"Level up",[],
            [1,10],10,[],[],false);
        double once=86400d/(43200+4200);
        bool Near(double a,double b)=>Math.Abs(a-b)<.000001;
        var unlock=ship with{Order="Level up + unlock"};
        var assigned=ship with{Order="Plan",Assigned=[10]};
        var redeploy=ship with{Order="Redeploy",Last=[1],Current=true};
        var off=ship with{Boat=ship.Boat with{Mode="Off"}};
        Check(Near(F.Compute(tables,[ship]).Total.Daily,once),"rank, build, EXP, range and locked sector");
        Check(Near(F.Compute(tables,[unlock]).Total.Daily,3*once),"prioritize a reachable submarine slot");
        Check(Near(F.Compute(tables,[assigned]).Total.Daily,3*once),"custom plan without a prior trip");
        Check(F.Compute(tables,[redeploy]).Total.Estimated==0,"honor the last recorded trip");
        var older=assigned with{Assigned=[11],Older=[1]};
        var fallback=F.Compute(tables,[older]).Total;
        Check(Near(fallback.Daily,once) && fallback.Estimated==1,"use the legal older route for a locked plan");
        Check(F.Compute(tables,[off]).Total==(0d,0,0,0),"skip disabled submarines");
        Check(F.Compute(tables,[ship with{Parts=[0,4,1,2]},assigned with{Assigned=[1,10]}]).Total.Unknown==2,
            "flag missing builds and out-of-range plans");
        var fleet=F.Compute(tables,Enumerable.Range(0,81).Select(i=>i<4?redeploy:
            ship with{Fc="B"+(i/4)}).ToArray());
        Check(fleet.Total.Ships==81 && fleet.Total.Unknown==0 && fleet.Total.Estimated==77 &&
            Near(fleet.Total.Daily,81*once) && Near(fleet.ByFc["A"].Daily,4*once),
            "model a whole fleet without charging unrelated FCs in local mode");

        var budget=new VentureCreditBudget{DailyOverride=true,DailyIncome=66087,IncomeTeam=10};
        const double tanks=749.011;
        double rate=C.PerQuick(budget,default);
        Check(budget.Scope==1 && C.RequiredQuick(tanks,100,rate)==12,"whole fleet and measured break-even");
        Check(C.Project(7,rate*10,tanks,100,158580)==(462609L,5244L,-61791L,(long?)96789),
            "one-week balance uses whole tank purchases");
        Check(C.Project(30,rate*10,tanks,100,158580).Balance==-105910 &&
            C.Project(30,rate*12,tanks,100,158580).Balance==290612,"reserve more retainers without inflating income");
        Check(C.ReserveDays(158580,rate*10,tanks,100) is >17.9 and <18 &&
            C.ReserveDays(158580,rate*12,tanks,100)==null && C.ReserveDays(-1,0,tanks,100)==null,
            "days until empty only for a known balance with a deficit");
        Check(C.PerQuick(budget with{DailyOverride=false},new(10,1,2,1000,5,false,false))==500,
            "return to automatic pricing without applying manual income twice");
        Console.WriteLine($"PASS Companion 1002 · {checks} fleet fuel and FC balance checks");
    }
}
