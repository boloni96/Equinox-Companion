using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class GcScan1032Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("GC daily scan · "+why);
            checks++;
        }
        var main=new SharedCharacter("1","Main","W","","","Main",[],AccountId:"a",GameAccountKey:"m",ContentId:"100");
        var a=main with{Id="2",Name="A",World="V",ContentId="101"};
        var b=a with{Id="3",Name="B",ContentId="102",AccountId="b",GameAccountKey="alt"};
        var person=new SharedPerson("p","Owner",[main,a,b]);
        var plan=new GcScanPlan("pair",72000,"p",main,[a,b],true,true);
        Check(plan.CanStart(person,main,100),"start without existing lists, origin need not be selected");
        Check(plan.Current("pair",71999) && !plan.Current("pair",72000) && !plan.Current("other",71999),
            "queued scan expires at daily reset and on a pairing change");
        Check(!plan.CanStart(person,a,101) && !plan.CanStart(person,main,101),"different starting character");
        Check(!plan.CanStart(person with {Id="q"},main,100) && !plan.CanStart(person with {Characters=[main,b]},main,100),
            "different person or missing character");
        Check(!(plan with {Targets=[a,a]}).CanStart(person,main,100) && !(plan with {Targets=[]}).CanStart(person,main,100),
            "duplicates and empty selections");
        Check(!(plan with {Targets=[a with {GameAccountKey="other"}]}).CanStart(person,main,100),
            "do not change account on queued start");
        Check((plan with {Targets=[main,a,b]}).CanStart(person,main,100),"all selected including the origin");
        var first=new GcRequest(8,200,10,false,false,0,0,3,0);
        var second=first with {Job=9,Owned=6,HqOwned=6};
        var done=first with {Job=10,Done=true};
        (SharedCharacter Character,GcRequest[] Rows)[] selected=[(main,[first]),(a,[first,done]),(b,[second])];
        var single=GcListSelection.ForDelivery(selected,"1","2");
        Check(single.Length==2 && single[0].Character==main && single[1].Character==a && single[1].Rows.SequenceEqual([first]),
            "only this recipient and a selected carrier reserve");
        Check(GcListSelection.ForDelivery(selected[1..],"1","3").Single().Character==b,
            "do not add an unselected sender");
        Check(GcListSelection.ForDelivery(selected,"1").Length==3,"all lists");

        Dictionary<uint,int> Count(int x)=>new(){{200,x}};
        var all=new GcMaterialSelection("1",[("2",[first,done]),("3",[second]),("1",[first])]);
        var amounts=all.Allocate(Count(17),Count(0),Count(4),Count(4)).Single();
        Check(amounts==new GcOutput(200,21,17,0,4,0,0),
            "reserve ten on main, supply seven NQ and withdraw four HQ for the other recipients");
        var solo=new GcMaterialSelection("1",[("1",[first])]);
        Check(solo.Allocate(Count(10),Count(6),Count(0),Count(0)).Single()==new GcOutput(200,10,6,0,0,0,4),
            "split stacks in the carrier bags cannot complete one ten-item request");
        var quality=solo.Allocate(Count(10),Count(6),Count(5),Count(4)).Single();
        Check(quality==new GcOutput(200,10,6,0,4,0,0),"withdraw the correct quality");
        var output=CraftingPreparation.Build([new RetrievalEntry(200,"Supply",10)],
            new Dictionary<uint,RetrievalRecipe[]>(),Count(10),Count(5),true,
            new Dictionary<uint,PreparationStockAllocation>{{200,new(quality.Bags,quality.WithdrawHq)}});
        Check(output.Withdraw.Single().Quantity==4 && output.Missing.Length==0,"workshop allocation respects reserved stacks");
        var full=new GcMaterialSelection("1",[("2",[first with{Owned=10}]),("3",[done])]);
        Check(full.Allocate(Count(0),Count(0),Count(0),Count(0)).Length==0,"omit covered and completed items");
        Console.WriteLine($"GC scan 1032 · {checks} checks passed");
    }
}
