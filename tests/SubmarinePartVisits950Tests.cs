using System.Runtime.CompilerServices;
using EquinoxCompanion;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using B=EquinoxCompanion.SubmarineBuildSearch;
using P=EquinoxCompanion.SubmarineProgression;
using S=EquinoxCompanion.SubmarineJobSpares;
using V=EquinoxCompanion.SubmarinePartVisits;

internal static class SubmarinePartVisits950Tests
{
    [ModuleInitializer] internal static void Run()
    {
        static void Check(bool valid,string name){
            if(!valid)throw new InvalidOperationException("FC parts · "+name);
        }
        var now=DateTimeOffset.FromUnixTimeSeconds(1800000000);
        var ids=Enumerable.Range(1,40).ToDictionary(i=>(uint)(1000+i),i=>(ushort)i);
        var access=new FleetAccess(true,3,now);
        var local=new Dictionary<string,FleetChestPage>();
        var shared=new WeeklySparePlan.Pages();
        V.Survey? Read(FleetAccess? rights=null,string fc="10")=>V.Read(fc,rights??access,now,local,shared,ids);
        const string first="fc:10:20000",second="fc:10:20001";
        local[first]=new(now.AddHours(-40),5,7){Parts=[]};
        Check(Read()==null && Read(access with{ChestMask=1})?.Empty==true,"unknown tabs and operator masks");
        local[second]=new(now.AddHours(-38),0,0){Parts=[1008]};
        var known=Read()!;
        Check(known.Tabs==2 && known.Counts[8]==1 && Read(fc:"20")==null,"saved parts across visits, scoped by company");
        Check(Read(new FleetAccess())==null && Read(access with{ChestMask=0})==null &&
            Read(access with{ChestAt=now.AddDays(-5)})==null,"unknown, revoked or old permission");
        Check(known.CanComplete([[1004,1008]],id=>id==1004?1:0,ids) &&
            !known.CanComplete([[1004,1008]],_=>0,ids),"assigned build needs a complete set in bags and chest");
        shared.Observe(second,now.AddHours(-10),[],[]);
        Check(Read()?.Empty==true,"latest withdrawal clears old records");
        shared.Observe(second,now.AddHours(-11),[1008],[new(1008,3,false,"Stern",[])]);
        Check(Read()?.Empty==true,"older counts cannot resurrect a part");
        shared.Observe(second,now.AddHours(-8),[1008],[new(1008,2,false,"Stern",[])]);
        Check(Read()?.Counts[8]==2,"paired depositor supersedes local record without double counting");
        var hidden=access with{ChestMask=31,Unavailable=28,SurveyedAt=now.AddHours(-5)};
        Check(Read(hidden)?.Tabs==2 && Read(hidden with{SurveyedAt=now.AddDays(-4)})==null &&
            hidden.WithRights(7,now).Unavailable==0,"completed survey distinguishes hidden tabs and expires");
        shared.Observe("fc:10:20002",now.AddHours(-4),[1008],[new(1008,1,false,"Stern",[])]);
        Check(Read(hidden)?.Counts[8]==3,"new observation reveals previously hidden tab");
        shared.Observe(second,now.AddHours(-3),[1008],null);
        Check(Read()==null,"unquantified shared stock forces live check");
        local[second]=new(now.AddHours(-1),0,0){Parts=[1008],PartsPending=now};
        Check(Read()==null && V.Refresh(local[second],now),"unconfirmed movement cannot suppress a visit");
        local[second]=new(now,0,0){Parts=[1008]};
        Check(Read()?.Counts[8]==1 && V.Refresh(local[first],now) && !V.Refresh(local[second],now),
            "confirmed local receipt, only older tabs need refreshing during loot");
        local[first]=local[first] with{At=now.AddHours(-73)};
        Check(Read()==null && V.Parts([new(1008,2,false,"Stern",[]),new(10155,99,false,"Tanks",[])],ids)!
            .SequenceEqual(new uint[]{1008,1008}),"stale page and compact part-only inventory");
        var parts=new B.Part[41];
        foreach(var part in new B.Part[]{
            new(1,1,5,10,-20,50,40,15,1),new(2,1,5,20,20,20,20,20,1),
            new(3,1,5,20,40,-10,30,20,1),new(4,1,5,60,30,-30,20,15,1),
            new(8,15,9,30,40,15,0,25,2),new(24,50,20,70,35,-25,25,25,6)})parts[part.Id]=part;
        var chart=new A.Chart(parts,[new(0,1,default,0,0,0,0),new(1,1,default,15,60,1,100),
            new(2,1,default,78,60,1,450)],[new(new("OJ",1200,10000),[1],[0,0,0,0,0]),
            new(new("JORZ",1200,30000),[2],[0,0,0,0,0])]);
        var boat=new A.Vessel(3,new(43,40,0,0,0,0,0),[3,4,1,2]);
        var bags=S.Inventory(new int[41],new int[41],0,true);
        var q=new A.Request(chart,boat,boat,bags,true,false){SoloOrder="Level up",Home=8};
        var supply=V.Available(known,bags,1,false,0);
        var farmer=boat with{Rank=boat.Rank with{Rank=128}};
        Check(V.Needed([q],8,supply) && V.Needed([q with{Level=farmer,Gil=farmer,SoloOrder=P.Best}],8,supply),
            "a useful EXP or gil upgrade still triggers live verification");
        var owed=new int[41];owed[8]=1;
        Check(!V.Needed([q],8,V.Available(known,bags with{Owed=owed},1,false,0)) &&
            !V.Needed([q],8,supply with{Room=0}) && !V.Needed([q],8,supply with{Loose=false}),
            "no detour for committed or unusable parts");
        var irrelevant=new int[41];irrelevant[4]=1;
        Check(!V.Needed([q],8,V.Available(known with{Counts=irrelevant},bags,1,false,0)),
            "stock exists but same build has no improvement");
        var stock=new int[41];stock[4]=1;
        var pair=q with{Gil=farmer with{Slot=0},Level=farmer with{Slot=2,Parts=[3,8,1,2]},
            Data=chart with{Routes=[chart.Routes[0] with{Limits=[0,60,0,0,0]}],
                Sites=[chart.Sites[0],chart.Sites[1]]},Home=5,SoloOrder=null};
        var loan=V.Available(known with{Counts=stock},bags with{Loose=false},1,true,0);
        Check(V.Needed([pair],5,loan) && !V.Needed([pair],5,loan with{Spares=new int[41]}),
            "a temporary loan can justify a visit without a permanent withdrawal");
        Console.WriteLine("PASS 950 · recorded FC tabs, cross-client updates, access, expiry, upgrade gains and swap loans");
    }
}
