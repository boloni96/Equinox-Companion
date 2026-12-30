using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class WorkshopBuffer1008Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Workshop buffer · "+label);
            checks++;
        }
        Check(new WorkshopQueueSave().MaterialBufferPercent==5,"new queues default to five percent");
        var recipes=new Dictionary<uint,RetrievalRecipe[]>{
            [201]=[new(101,201,1,[new(200,"Ore",10)],"BSM")],
            [202]=[new(102,202,2,[new(200,"Ore",3)],"ARM")]};
        var exact=WorkshopBatchPolicy.Prepare([new(201,"Ingot",10,20)],0,new(){{200,100}},new(),
            [new(200,250,false,false),new(200,150,false,true)],recipes,true).Plan;
        var padded=WorkshopGatherList.WithBuffer(exact,5);
        Check(padded.Missing is [{ItemId:200,Quantity:1600}],
            "2,000 ore plus 5% less 100 in bags, 250 on retainers and 150 in the chest");
        Check(exact.Missing is [{ItemId:200,Quantity:1500}] &&
            exact.Rows.Single(r=>r.ItemId==200) is {Required:2000,Missing:1500} &&
            exact.Steps is [{ItemId:201,Crafts:200}] && padded.Steps.SequenceEqual(exact.Steps) &&
            exact.Withdraw is [{ItemId:200,Quantity:400}] && padded.Withdraw.SequenceEqual(exact.Withdraw),
            "the original shortages, Artisan counts and withdrawals stay exact");
        var gbr=WorkshopGatherList.Build(padded.Missing,true,_=>true,_=>new(100,250));
        Check(gbr.Materials.Single().Target==1950,
            "GBR adds back only counted bags and retainers, leaving FC chest stock credited");
        Check(MarketShopping.MissingMaterials(padded) is [{Name:"Ore",Quantity:1600}] &&
            MarketShopping.MissingMaterials(padded,_=>true).Length==0,
            "shopping uses the net amount and still respects non-gatherable only");
        Check(WorkshopGatherList.WithBuffer(exact,0).Missing.SequenceEqual(exact.Missing),
            "zero percent restores exact ore shortages");

        PreparationPlan Raw(int required,int bags,int stored)=>CraftingPreparation.Build(
            [new(200,"Ore",required)],recipes,new Dictionary<uint,int>{{200,bags}},
            new Dictionary<uint,int>{{200,stored}},true);
        Check(WorkshopGatherList.WithBuffer(Raw(2000,0,2100),5).Missing.Length==0 &&
            WorkshopGatherList.WithBuffer(Raw(2000,80,2000),5).Missing is [{Quantity:20}],
            "do not gather another 100 ore when storage already covers all or part of the reserve");
        Check(WorkshopGatherList.WithBuffer(Raw(21,0,0),5).Missing.Single().Quantity==23 &&
            WorkshopGatherList.WithBuffer(Raw(1,0,0),5).Missing.Single().Quantity==2,
            "round fractional extra materials up to whole units");
        Check(WorkshopGatherList.WithBuffer(Raw(100,60,40),5).Missing.Single().Quantity==5 &&
            WorkshopGatherList.WithBuffer(Raw(100,60,42),5).Missing.Single().Quantity==3 &&
            WorkshopGatherList.WithBuffer(Raw(100,106,0),5).Missing.Length==0,
            "credit all surplus and stop once the target is met");

        PreparationPlan ExportOre(int chest)=>WorkshopGatherList.WithBuffer(WorkshopBatchPolicy.Prepare(
            [new(201,"Ingot",10,20)],0,new(){{200,500}},new(),
            [new(200,1250,false,false),new(200,chest,false,true)],recipes,true).Plan,5);
        var fromStorage=ExportOre(300);
        Check(fromStorage.Missing is [{Quantity:50}] &&
            MarketShopping.MissingMaterials(fromStorage) is [{Quantity:50}] &&
            WorkshopGatherList.Build(fromStorage.Missing,true,_=>true,_=>new(500,1250)).Materials.Single().Target==1800 &&
            WorkshopGatherList.Build(fromStorage.Missing,true,_=>true,_=>new(500,0)).Materials.Single().Target==550,
            "credit 2,050 in bags and storage, even when GBR itself only counts bags");
        Check(ExportOre(330).Missing is [{Quantity:20}] && ExportOre(350).Missing.Length==0 &&
            WorkshopGatherList.WithBuffer(Raw(2502,0,2763),5).Missing.Length==0 &&
            WorkshopGatherList.WithBuffer(Raw(2502,0,2502),5).Missing is [{Quantity:126}],
            "the final 20 ore, exact coverage, and the reported surplus are all credited");
        Check(Newtonsoft.Json.JsonConvert.DeserializeObject<WorkshopQueueSave>("{}")!.MaterialBufferPercent==5 &&
            Newtonsoft.Json.JsonConvert.DeserializeObject<WorkshopQueueSave>("{\"MaterialBufferPercent\":0}")!.MaterialBufferPercent==0,
            "old saves opt into the default, while an explicit zero stays off");

        var shared=CraftingPreparation.Build(
            [new(201,"Ingot",2),new(202,"Plate",3),new(203,"Resin",1),new(26508,"Frame",3)],
            recipes,new Dictionary<uint,int>{{201,1}},new Dictionary<uint,int>(),true);
        var mixed=WorkshopGatherList.WithBuffer(shared,5);
        Check(mixed.Missing.Length==2 && mixed.Missing.Single(e=>e.ItemId==200).Quantity==17 &&
            mixed.Missing.Single(e=>e.ItemId==203).Quantity==2,
            "aggregate 10 and 6 ore after allocating one ingot and rounding plate yield, then pad once");
        Check(MarketShopping.MissingMaterials(mixed,id=>id==200) is [{Name:"Resin",Quantity:2}],
            "purchased materials receive the same allowance as gathered ones");
        Check(shared.Missing.Any(e=>e.ItemId==26508) &&
            !WorkshopGatherList.WithBuffer(shared,0).Missing.Any(e=>WorkshopFrames.IsFrame(e.ItemId)) &&
            !mixed.Missing.Any(e=>WorkshopFrames.IsFrame(e.ItemId)),
            "frames remain in the exact queue and never enter material exports");
        var stocked=CraftingPreparation.Build([new(201,"Ingot",10)],recipes,
            new Dictionary<uint,int>{{201,10}},new Dictionary<uint,int>(),true);
        Check(WorkshopGatherList.WithBuffer(stocked,5).Missing.Length==0,
            "a stocked craftable is not treated as a raw material or expanded into ingredients");
        var split=WorkshopBatchPolicy.Prepare([new(200,"Ore",5,2)],0,new(){{200,10}},new(){{200,2}},
            [],recipes,true).Plan;
        Check(WorkshopGatherList.WithBuffer(split,5).Missing is [{ItemId:200,Quantity:2}] &&
            WorkshopGatherList.WithBuffer(split,0).Missing is [{ItemId:200,Quantity:2}],
            "8 NQ plus 2 HQ still needs two NQ for the second set of five");
        Console.WriteLine($"PASS Companion 1008 · {checks} workshop buffer checks");

        checks=0;
        var queue=new WorkshopQueueSave{Completed=3,PendingCollection=21795,ReadyToCollect=21795};
        Check(WorkshopPolicy.Collect(queue,true) && queue.Completed==4 && queue.PendingDeposit==21795 &&
            queue.PendingCollection==0 && queue.DepositInFlight==0,"fourth stern collected, deposit pending");
        var exit=new WorkshopStationExit();
        var t=DateTimeOffset.UnixEpoch;
        Check(!exit.Ready(t,false) && !exit.Ready(t.AddMilliseconds(980),true) &&
            !exit.Ready(t.AddMilliseconds(1000),false) && !exit.Ready(t.AddMilliseconds(2400),false) &&
            exit.Ready(t.AddMilliseconds(2500),false),"wait through delayed station menu after the receipt");
        Check(WorkshopStationExit.ExitIndex(["View company crafting log.","Nothing."])==1 &&
            WorkshopStationExit.ExitIndex(["Nothing."])==-1 &&
            WorkshopStationExit.ExitIndex(["Other","Nothing."])==-1 &&
            WorkshopStationExit.ExitIndex(["View company crafting log.","Discontinue project.","Nothing."])==-1,
            "exit only the finished project's exact menu");
        Check(!exit.Ready(t.AddSeconds(4),true) && exit.TryClose(t.AddSeconds(4)) &&
            !exit.TryClose(t.AddMilliseconds(4100)) && exit.TryClose(t.AddSeconds(5)) &&
            !exit.Ready(t.AddMilliseconds(5200),false) && exit.Ready(t.AddSeconds(7),false),
            "a second menu while walking resets the delay and debounces callbacks");
        Check(queue.Completed==4 && WorkshopPolicy.CanDeposit(queue,true) && !WorkshopPolicy.CanDeposit(queue,false),
            "resume the pending deposit without collecting again");
        Console.WriteLine($"PASS Companion 1008 · {checks} workshop station checks");
    }
}
