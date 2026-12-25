using System.Runtime.CompilerServices;
using EquinoxCompanion;
using W=EquinoxCompanion.WeeklySparePlan;
using L=EquinoxCompanion.SubmarineLevelKits;
using P=EquinoxCompanion.SubmarineProgression;

internal static class WeeklySpare922Tests
{
    private static void Check(bool value,string label)
    {
        if(!value)throw new InvalidOperationException("2+2 workshop · "+label);
    }

    [ModuleInitializer] internal static void Run()
    {
        const long start=1700000000;
        var weekly=P.TwoPlusTwo(start);
        P.Boat[] crew=[new(0,1,128,P.Best,true),new(1,2,127,P.Best,true),
            new(2,3,128,P.Best,true),new(3,4,43,"Level up + unlock",false)];
        var current=P.PlanFleet(crew,weekly,145,start);
        var next=P.NextShift(crew,current,145,start+P.Week-1);
        Check(current.Farmers.SetEquals([0,1]) && current.Unlocker==2 &&
            next.Farmers.SetEquals([0,2]) && next.Order(crew[1])=="Level up + unlock" &&
            next.Order(crew[3])=="Level up" && P.AfterSharing(crew,next)==next,"Bayberry Bank shift at boundary");
        crew[2]=crew[2] with{Fit=false};
        var fallback=P.NextShift(crew,current,145,start);
        var planned=P.AfterSharing(crew,fallback);
        Check(fallback.Farmers.SetEquals([0,1]) && planned.Farmers.SetEquals([0,2]) && planned.Unlocker==1 &&
            crew[2].Mode==P.Best,"conditional handoff shows both orders and preserves saved BEST");
        ushort[] old=[23,24,37,34],susu=[3,8,1,6],starter=[3,4,1,6],modified=[39,32,21,26];
        var gil=P.GilKit();
        WorkshopFitSelection Fit(int i,ushort[] before,ushort[] after,string fc="A")=>new(fc,"Boat "+i,i,(uint)i+1,before,after);
        var two=new[]{Fit(0,old,gil),Fit(1,old,gil)};
        Check(W.Changes(two) is [31,25,31,25] && W.LooseAfterFit(two).Length==0,"reuse S+ stern and C+ bridge");
        var shipment=W.Cargo(two,id=>id,[4,4],new(){{25,1}});
        Check(shipment is [{ItemId:4,Quantity:1},{ItemId:25,Quantity:1},{ItemId:31,Quantity:2}],
            "delivery includes one shared spare, subtracts chest once and omits frame originals");
        var four=new[]{Fit(0,modified,gil),Fit(1,modified,gil),Fit(2,susu,gil),Fit(3,susu,gil)};
        Check(W.SameBuild(four.Select(f=>f.Target)) && W.LooseAfterFit(four).SequenceEqual(susu.Concat(susu)) &&
            !W.SameBuild([gil,gil,gil,starter]),"all-four refit releases both old sets");
        var mixed=new[]{Fit(0,starter,gil),Fit(1,modified,gil),Fit(2,susu,L.Balanced()),Fit(3,susu,L.Balanced())};
        Check(W.ReuseForTraining(mixed) is [4] && W.Changes(mixed).Count(id=>id==4)==1 &&
            W.LooseAfterFit(mixed).All(id=>id!=4) &&
            W.ReuseForTraining([mixed[0],mixed[2] with{Fc="B"}]).Length==0,"each loose original has one destination within its FC");
        var choice=W.MixedChoice(weekly,crew,[gil,gil,susu,starter],145,start+P.Week);
        Check(choice.WeeklyFrom==start && choice.Target(start+P.Week)==3 &&
            choice.Target(start+P.Week*2)==12 && choice.OneUnlocker && choice.BestGil,
            "initial pair follows installed kits across odd weeks");
        int[] counts=[14,14,11,10],frames=[0,1,2,0];
        Check(counts.Select((n,i)=>W.Allocate(n,0,frames[i],0,0,0,0,0).Bases).Sum()==46 &&
            counts.Sum()==49 && W.Allocate(0,11,2,0,0,9,0,1)==new W.Budget(9,0,1) &&
            W.Allocate(0,11,2,0,0,10,0,1)==new W.Budget(9,0,0) &&
            W.Allocate(1,0,0,0,0,1,1,1)==new W.Budget(1,1,1),"95 projects, no spare double count, repeat review");
        var batch=W.Batch([new(4,"Stern",2)],[new(4,"Stern",1)],[new(24,"Modified stern",2)]);
        var q=new WorkshopQueueSave{Items=batch,Completed=1};
        Check(batch.Length==2 && batch[0].Quantity==3 && W.Pending(q)[4]==2,"one batch with completed prefix");
        q.UpgradeBatches=[new(DateTimeOffset.UtcNow,[Fit(0,starter,gil)],[],[],[],[])];
        Check(W.AvailableForReview(q,[Fit(1,starter,gil)],[],id=>id)[24]==1 &&
            W.AvailableForReview(q,[Fit(0,starter,gil)],[],id=>id)[24]==2,"only the same slot can reuse its queued upgrade");
        var now=DateTimeOffset.UtcNow;
        var pages=new W.Pages();
        pages.Observe("fc:A:20000",now,[25],[new(25,2,false,"Bow")]);
        pages.Observe("fc:A:20001",now.AddDays(-9),[25],[new(25,4,false,"Bow")]);
        pages.Observe("fc:A:20002",now,[25],[new(25,1,false,"Bow")]);
        Check(pages.Accessible("A",3,now)[25]==2 && pages.Accessible("A",null,now).Count==0 &&
            pages.Locations("A",3,true,now,true)[25] is [1],"only fresh accessible tabs count for delivery");
        Console.WriteLine("PASS 2+2 upgrades, spares, delivery and next week");
    }
}
