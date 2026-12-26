using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class DeliveryStock942Tests
{
    [ModuleInitializer] internal static void Run()
    {
        var now=DateTimeOffset.UtcNow;
        var pilot=new SharedCharacter("first","New Pilot","Kraken","Dynamis","NA","One",[],FcMember:true,FcId:"71",ContentId:"42");
        var peer=pilot with{Id="second",World="Golem",ContentId="43"};
        var actor=new Actor("42","NEW PILOT",1,1,"kraken");
        var tanks=new SubmarineSupplies("71",220,100,55,140);
        var paired=new SharedSubmarineSupplies("first",now,tanks);
        var roster=new SharedRoster(1,now,[new SharedPerson("p","Player",[pilot,peer])],
            SubmarineSupplies:[paired],ItemLocations:Enumerable.Range(0,4)
                .Select(b=>new SharedItemLocation("first",pilot.Name,"bag:"+b,"Inventory",now,[],[])).ToArray());
        var reads=new DiscoveryReadIndex();
        var cache=new DeliveryStockCache();
        var history=new List<SyncEvent>();
        void Check(bool ok,string msg){if(!ok)throw new InvalidOperationException("Delivery stock · "+msg);}
        SyncEvent Supply(string id,int offset,int qty,string fc="71")=>new(id,"submarines.supplies",
            now.AddSeconds(offset),actor,null,Supplies:tanks with{Ceruleum=qty,FcId=fc});
        SyncEvent Page(string key,int offset,int qty)=>new(key,"storage.observed",now.AddSeconds(offset),
            actor,null,Storage:new StorageDetails(key,"Inventory",[10155],[new StorageStack(10155,qty,false,"Tank")]));
        for(var i=0;i<44000;i++)history.Add(new(i.ToString(),"other",now,actor,null));
        history.Add(Supply("tied",0,10));reads.Refresh(history);
        var first=cache.Read(roster,reads,false);
        Check(reads.SupplySamples.Count==1&&first.Supplies["first"].Data.Ceruleum==220,"indexed samples and tie");
        var normal=new TradeItemKey(10155,false);
        Check(first.Bags.Count("first",normal)==0&&first.Bags.Count("second",normal)==null,"unknown versus empty");
        history.Add(Page("retainer:1:10000",1,100));reads.Refresh(history);
        for(int i=0;i<3000;i++)Check(ReferenceEquals(first,cache.Read(roster,reads,false)),"unchanged saved bags");
        history.Add(Page("bag:0",2,315));reads.Refresh(history);
        var changed=cache.Read(roster,reads,false);
        Check(!ReferenceEquals(first,changed)&&changed.Bags.Count("first",normal)==315,"new bag page");
        Check(changed.Bags.Count("first",new(10155,true))==0,"quality separation");
        history.Add(Page("bag:0",1,90));reads.Refresh(history);
        Check(ReferenceEquals(changed,cache.Read(roster,reads,false)),"older page");
        history.Add(Supply("more",3,319));history.Add(Supply("different",4,1,"77"));reads.Refresh(history);
        var live=cache.Read(roster,reads,false);
        Check(live.Supplies.Count==1&&live.Supplies["first"].Data.Ceruleum==319,"identity and current FC");
        Check(!ReferenceEquals(live,cache.Read(roster,reads,true)),"forced refresh");
        var ambiguous=roster with{People=[new SharedPerson("p","Player",[pilot,peer with{World="Kraken"}])],SubmarineSupplies=[]};
        Check(cache.Read(ambiguous,reads,false).Supplies.Count==0,"ambiguous name and world");
        var moved=roster with{People=[new SharedPerson("p","Player",[pilot with{FcMember=false}])]};
        Check(cache.Read(moved,reads,false).Supplies.Count==0,"former member");
        var before=cache.Read(roster,reads,false);
        history.Clear();reads.Refresh(history);
        var pruned=cache.Read(roster,reads,false);
        Check(!ReferenceEquals(before,pruned)&&pruned.Bags.Count("first",normal)==0&&
            pruned.Supplies["first"].Data.Ceruleum==220,"pruning");
        history.Add(new("c","storage.observed",now,actor,null,Storage:new StorageDetails("bag:2001","Crystals",
            [2],[new StorageStack(2,156,false,"Shard")])));
        reads.Refresh(history);
        Check(cache.Read(roster,reads,false).Bags.Count("first",new(2,false))==156,"crystal page");
        Check(cache.Read(null,reads,false).Bags.Count("first",normal)==null,"unpaired");
        Console.WriteLine("PASS 942 · 44,000 unrelated records, 3,000 cached delivery refreshes, changed pages, identity and force checks");
    }
}
