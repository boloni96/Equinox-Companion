using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class GatherEstimate935Tests
{
    private sealed record Material(uint ItemId);
    private sealed class Manager
    {
        public (Material Item,uint Quantity)[] ActiveItems {get;}=[(new(14),100),(new(15),75)];
        public Dictionary<Material,int> FallbackItems {get;}=new(){{new(16),40}};
        internal bool UsesRetainerInventory(Material item)=>item.ItemId==14;
    }
    private static class Extensions
    {
        public static int GetTotalCount(Material item)=>throw new InvalidOperationException("Wrong overload");
        public static int GetTotalCount(Material item,bool count)=>count?40:5;
    }
    [ModuleInitializer] internal static void Run()
    {
        void Check(bool ok,string label){
            if(!ok)throw new InvalidOperationException("Gather estimate · "+label);
        }
        var now=DateTimeOffset.UtcNow;
        var mgr=new Manager();
        var targets=GatherEstimateReader.Targets(mgr,"ActiveItems")!;
        var fallback=GatherEstimateReader.Targets(mgr,"FallbackItems")!;
        var live=GatherEstimateReader.LiveCounter(typeof(Extensions))!;
        var initial=GatherEstimateReader.Measure(targets,live);
        Check(initial.Key=="14x100,15x75" && initial.Left==130 && fallback[0].Id==16 && fallback[0].Goal==40,
            "read active, fallback and per-item retainer setting");
        Check(GatherEstimateReader.Measure(targets,_=>5).Left==165 && GatherEstimateReader.Targets(mgr,"Other")==null,
            "bag-only estimate and absent list");
        var actor=new Actor("42","Test",53,53);
        SyncEvent Page(string key,uint item,int amount,int offset=0,Actor? from=null)=>
            new(Guid.NewGuid().ToString("N"),"storage.observed",now.AddSeconds(offset),from??actor,null,
                Storage:new StorageDetails(key,"Test",[],amount==0?[]:[new(item,amount,false,"Test")]));
        var friend=actor with{ContentId="43"};
        SyncEvent[] events=[Page("retainer:2:10000",14,5,-120),Page("retainer:2:10000",14,11,-3),
            Page("retainer:2:10001",14,0,-1),Page("retainer:2:12001",15,4,-1),
            Page("retainer:2:12002",15,100),Page("retainer:2:11000",15,300),Page("retainer:2:10002",15,999,5),
            Page("retainer:9:10000",15,40,0,friend),Page("bag:0",14,800),Page("bag:4000",14,7),
            Page("bag:4101",14,6),Page("bag:4001",15,44,0,friend),Page("fc:77:20000",15,5,-5),
            Page("fc:77:20000",15,9,-1,friend),Page("fc:77:20001",14,8,-4),Page("fc:77:20001",14,0,-1),
            Page("fc:77:22001",14,3),Page("fc:78:20002",14,100),Page("fc:77:20003",15,999,0,friend with{HomeWorldId=54})];
        var slots=Enumerable.Range(0,175).Select(i=>new ChestStack((uint)(10000+i/25),i%25,0,0,false,999))
            .Concat(Enumerable.Range(0,18).Select(i=>new ChestStack(12001,i,0,0,false,9999))).ToArray();
        slots[0]=new(10000,0,14,250,false,999);
        slots[25]=new(10001,0,14,11,false,999);
        slots[50]=new(10002,0,14,4,false,999);
        RetainerInventoryRecord[] full=[new(42,2,now.AddSeconds(-100),slots),new(42,2,now.AddSeconds(-10),slots),new(43,3,now,slots)];
        var stock=GatherEstimateReader.Storage(42,77,53,full,events,events,now);
        Check(stock.Retainers[14]==15 && stock.Retainers[15]==4 && stock.Saddles[14]==13 && stock.Saddles.Count==1 &&
            stock.Company[15]==9 && stock.Company[14]==3,"freshest page per retainer and shared FC, empty tabs, regular and premium saddlebags");
        var bags=new Dictionary<uint,long>{{14,5},{15,10}};
        var have=GatherEstimateReader.Cover(targets,stock,bags,[]);
        Check(have.Need==116 && have.Retainers==19 && have.Saddles==13 && have.Company==12,"stock per target");
        bags[14]+=10;
        Check(GatherEstimateReader.Cover(targets,stock,bags,[]).Need==106,"gathering updates live bags");
        var current=GatherEstimateReader.Cover(targets,stock,bags,new Dictionary<uint,long>{{14,35}});
        Check(current.Need==86 && current.Retainers==39,"live retainer count replaces saved stock");
        bags[14]=200;
        Check(GatherEstimateReader.Cover(targets,stock,bags,[]).Need==52,"surplus never fills another item");
        var index=new DiscoveryReadIndex();
        List<SyncEvent> rows=[Page("bag:1",14,1,-4)];
        index.Refresh(rows);
        long revision=index.GatherStorageRevision;
        rows.Add(Page("bag:1",14,2,-3));index.Refresh(rows);
        Check(index.GatherStorageRevision==revision,"live bag update does not rebuild saved pages");
        rows.Add(Page("fc:77:20001",14,4));index.Refresh(rows);
        Check(index.GatherStorageRevision>revision,"FC storage refresh invalidates totals");
        var clock=new WorkshopEstimate(42,"GBR",initial.Key,130,now);
        clock.Sample(now.AddSeconds(6),110);
        Check(clock.Warmup=="Pace 1/2" && clock.RemainingSeconds(false)==null,"show warmup progress");
        clock.Sample(now.AddSeconds(12),100);
        Check(clock.Warmup=="Pace 12/20s","pace waiting for enough active time");
        clock.Sample(now.AddSeconds(20),90);
        Check(clock.RemainingSeconds(false)==45,"ETA from gathered quantities");
        Console.WriteLine("PASS 935 Goddess timer · live bags, GBR, active and fallback lists, retainers, saddles and FC stock");
    }
}
