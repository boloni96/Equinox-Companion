using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class CollectionEmptyRetainer1090Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        static void Check(string name,bool ok)
        {
            if(!ok)throw new Exception("Collection empty retainers: "+name);
            Console.WriteLine("PASS Collection empty retainers "+name);
        }
        static ChestStack[] Empty()=>Enumerable.Range(0,175)
            .Select(i=>new ChestStack((uint)(10000+i/25),i%25,0,0,false,0))
            .Concat(Enumerable.Range(0,18).Select(i=>new ChestStack(12001,i,(uint)i+2,0,false,9999))).ToArray();
        static ChestStack[] Crystal(uint id)
        {
            var slots=Empty();
            int i=175+(int)id-2;
            slots[i]=slots[i] with{Quantity=67};
            return slots;
        }
        var live=new Dictionary<ulong,int>{[5]=0,[4]=3,[8]=0,[1]=0,[7]=-1};
        int reads=0;
        ulong[] loaded=[];
        Dictionary<ulong,ChestStack[]> Records(ulong[] owners)
        {
            reads++;
            loaded=owners;
            var data=new Dictionary<ulong,ChestStack[]>{[5]=Crystal(2),[8]=Crystal(19),[1]=Empty()};
            return data.Where(x=>owners.Contains(x.Key)).ToDictionary(x=>x.Key,x=>x.Value);
        }
        ulong[] Visit(CollectionRule rule)
        {
            var policy=new CollectionPolicy(new("",CollectionPlan.Retainers,[rule]));
            DeliveryItem[] Select(ChestStack[] slots)=>slots.Where(x=>x.CanDeposit && x.Quantity>0 &&
                policy.Keep(new(x.Item,x.Hq),item=>item==19?58u:29u)>=0)
                .Select(x=>new DeliveryItem(x.Item,x.Hq,x.Quantity)).ToArray();
            return CollectionRetainersPolicy.Withdrawals(live,Select,Records);
        }
        CollectionRule normal=new("Ore",RetrievalQuality.Any,[[100,0]],[],[]);
        Check("zero-count withdrawals skipped in live order",Visit(normal).SequenceEqual(new ulong[]{4,7}));
        Check("ordinary withdrawal avoids storage lookups",reads==0);
        CollectionRule crystal=normal with{Items=[[2,0]]};
        Check("HQ-only and excluded crystals cannot trigger visits",
            Visit(crystal with{Quality=RetrievalQuality.HqOnly}).SequenceEqual(new ulong[]{4,7}) &&
            Visit(crystal with{Exclude=[2]}).SequenceEqual(new ulong[]{4,7}) && reads==0);
        Check("specific crystal preserves its holder",Visit(crystal).SequenceEqual(new ulong[]{5,4,7}));
        Check("one crystal lookup for empty retainers only",reads==1 && loaded.SequenceEqual(new ulong[]{5,8,1}));
        Check("category also protects the final crystal slot",
            Visit(normal with{Items=[],Categories=[[58,0]]}).SequenceEqual(new ulong[]{4,8,7}));
        live=new(){[3]=0,[1]=0};
        Check("no regular stock finishes this donor",Visit(normal).Length==0);
        Check("no crystal record leaves possible stock eligible",Visit(crystal).SequenceEqual(new ulong[]{3}));
        live=new(){[5]=1,[7]=-1};
        Check("nonempty or unknown counts need no probes",CollectionRetainersPolicy.Withdrawals(live,
            _=>throw new Exception("unexpected probe"),_=>throw new Exception("unexpected lookup"))
            .SequenceEqual(new ulong[]{5,7}));

        live=new(){[5]=0,[4]=1};
        var hints=CollectionRetainersPolicy.DepositHints([5,4],live,[new(100,false,3)],Records,Empty);
        Check("empty ordinary home is known without a scouting visit",
            loaded.SequenceEqual(new ulong[]{4}) && hints[5].Length==193 && !hints.ContainsKey(4));
        var allEmpty=CollectionRetainersPolicy.DepositHints([5],live,[new(100,false,3)],
            _=>throw new Exception("unexpected lookup"),Empty);
        var route=new CollectionEntrustRoute(allEmpty);
        (ulong Owner,ChestMove? Move) Pick(ulong active,ChestStack[]? actual)=>route.Next([5],
            [new(0,0,100,10,false,99)],[new(100,false,3)],[new(5,[],[100])],_=>0,[],active,actual);
        var first=Pick(0,null);
        Check("empty retainer remains a deposit destination",first.Owner==5 && first.Move==null);
        Check("live slot supersedes an empty hint",Pick(5,[new(10000,6,100,10,false,99)]).Move
            is {Quantity:3,Destination.Slot:6,Destination.Quantity:10});
        hints=CollectionRetainersPolicy.DepositHints([5],live,[new(2,false,3)],Records,Empty);
        Check("zero normal items never erases a crystal merge",hints[5][175].Quantity==67);
    }
}
