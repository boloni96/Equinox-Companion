using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Cap=EquinoxCompanion.WorkshopCapacityPolicy;
using Batch=EquinoxCompanion.WorkshopBatchPolicy;

internal static class WorkshopCapacityTests
{
    [ModuleInitializer] internal static void Run()
    {
        int n=0;
        void Check(bool ok,string why){
            if(!ok)throw new InvalidOperationException("Capacity · "+why);
            n++;
        }
        const uint ore=801,bar=802,part=803,shard=2;
        int Size(uint id)=>id==part?1:999;
        ChestStack[] slots=[new(10000,0,ore,980,false,999),new(10000,1,ore,990,true,999),
            new(10000,2,0,0,false,0),new(12001,0,shard,9990,false,9999)];
        Check(Cap.Empty(slots)==1 && CrystalStorage.Room(shard,slots)==9,"crystal pockets are not bag slots");
        Check(Cap.Extra(slots,[(ore,false,19),(ore,true,9)],Size)==0,"partial stacks credited by quality");
        Check(Cap.Extra(slots,[(ore,false,20),(ore,true,10)],Size)==2,"NQ and HQ overflow separately");
        Check(Cap.Extra(slots,[(ore,false,10),(ore,false,10)],Size)==1,"one stack cannot accept the same remainder twice");
        Check(Cap.Extra(slots,[(part,false,40)],Size)==40,"non-stackable parts need one slot each");
        var free=Enumerable.Range(0,12).Select(i=>new ChestStack(0,i,0,0,false,0)).ToArray();
        var stock=new WorkshopCapacitySnapshot(free.Append(new(2001,0,shard,9000,false,9999)).ToArray(),
            slots,free,1,1,1,1,[]);
        Dictionary<uint,RetrievalRecipe[]> recipes=new(){
            [bar]=[new(1,bar,1,[new(ore,"Ore",2),new(shard,"Shard",3)],"Smith")]};
        var all=Batch.Prepare([new(bar,"Bars",2,1)],0,[],[],[],recipes,true);
        var space=Batch.Space(all,free,[],Size,1,2);
        string Advice(WorkshopCapacitySnapshot s,int qty=1,bool grouped=false,bool can=true,WorkshopSpace? estimate=null)=>
            Cap.Recommend(s,all,estimate??space,[new(part,"Hull",qty)],Size,true,grouped,can,1).Label;
        Check(Advice(stock).Contains("Regular"),"one small batch fits");
        Check(Advice(stock,40).Contains("Big Split") && Advice(stock,40).Contains("chest"),"finished parts can limit capacity");
        Check(Advice(stock,grouped:true).Contains("Big Split"),"preserve a previously applied group");
        Check(Advice(stock,estimate:space with{Free=1}).Contains("Big Split"),"too few bag slots");
        Check(Advice(stock,estimate:space with{Free=1},can:false).Contains("Regular"),"an ineligible queue has no split shortcut");
        Check(Advice(stock with{KnownRetainers=0}).Contains("partial records"),"unknown retainer slots stay unknown");
        Check(Advice(stock with{Bags=[new(2001,0,shard,9995,false,9999)]}).Contains("Big Split"),
            "raw shortage and buffer exceed the remaining crystal room");
        Check(Cap.Staging(slots,all,Size)==2,"allow mixed crafted qualities in storage");
        var queue=new WorkshopQueueSave{Character=1,Items=[new(part,"Hull",1)]};
        var trip=new WorkshopJourney(queue,2,3,0){SplitReturn=true};
        trip.Depart();
        Check(trip.SplitReturn && trip.Step(true,false)==WorkshopJourneyStep.Wait,"do not craft during travel");
        Check(trip.Step(false,false)==WorkshopJourneyStep.Stop,"no crafting after a failed trip");
        trip.ConfirmArrival();
        Check(trip.Step(false,false)==WorkshopJourneyStep.Wait && trip.Step(false,true)==WorkshopJourneyStep.Resume,
            "the yard or main house is insufficient, require verified workshop arrival");
        Check(!trip.Matches(queue,1,2,4) && !trip.Matches(queue,9,2,3),"do not switch companies or characters");
        Console.WriteLine($"PASS · {n} workshop capacity and return checks");
    }
}
