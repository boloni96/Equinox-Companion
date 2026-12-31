using System.Runtime.CompilerServices;
using EquinoxCompanion;
using W=EquinoxCompanion.WeeklySparePlan;

internal static class FleetProjection1050Tests
{
    [ModuleInitializer] internal static void Run()
    {
        static void Check(bool ok,string message)
        {
            if(!ok)throw new InvalidOperationException("Fleet projections · "+message);
        }

        const string key="fc:9234567890123456789:20000";
        var time=DateTimeOffset.UtcNow;
        var actor=new Actor("42","Test Pilot",1,1);
        var records=new List<SyncEvent>();
        var index=new DiscoveryReadIndex();
        index.Refresh(records);
        var pages=new W.RecordedPages();
        var paired=new[]{new SharedItemLocation("a","Pilot",key,"Chest",time,[21799],[new(21799,1,false,"Part")])};
        var live=pages.Read(paired,index);
        live.Observe(key,time.AddSeconds(10),[],[]);
        Check(live.Latest(key).Stacks?.Length==0 && pages.Read(paired,index).Latest(key).Stacks?.Length==1,
            "a live tab must not overwrite the saved snapshot");
        records.Add(new("page","storage.observed",time.AddSeconds(1),actor,null,
            Storage:new StorageDetails(key,"Chest",[21799],[new(21799,4,false,"Part")])));
        index.Refresh(records);
        Check(pages.Read(paired,index).Latest(key).Stacks?.Single().Quantity==4,"newer local page");
        records.Clear();
        index.Refresh(records);
        Check(pages.Read(paired,index).Latest(key).Stacks?.Single().Quantity==1,"pruned local history");
        Check(pages.Read([paired[0] with{Items=[],Stacks=[]}],index).Latest(key).Stacks?.Length==0,
            "replaced shared inventory");
        Check(pages.Read(null,index).Latest(key).Stacks==null,"unpaired inventory");
        var ids=Enumerable.Range(1,2000).Select(i=>(uint)i).ToArray();
        var stacks=ids.Reverse().Select(id=>new StorageStack(id,1,false,"Item")).ToArray();
        Check(DeliveryBagIndex.CompleteStacks(ids,stacks),"complete unordered page");
        Check(!DeliveryBagIndex.CompleteStacks(ids,stacks[..^1]),"missing stack");
        Check(DeliveryBagIndex.CompleteStacks([1,1],[new(1,1,false,"Item")]),"repeated item ID");
        Check(!DeliveryBagIndex.CompleteStacks([],[new(1,0,false,"Item")]),"invalid quantity");
        Console.WriteLine("PASS 1050 · inventory and FC chest projection refresh");
    }
}
