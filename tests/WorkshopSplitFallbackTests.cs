using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Batch=EquinoxCompanion.WorkshopBatchPolicy;
using Fallback=EquinoxCompanion.WorkshopSplitFallbackPolicy;

internal static class WorkshopSplitFallbackTests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Split gathering fallback · "+reason);
            checks++;
        }
        const uint ore=501,bar=502,cloth=503,shop=504,shard=2,crystal=8;
        static ChestStack[] Free(int n)=>Enumerable.Range(0,n).Select(i=>new ChestStack(0,i,0,0,false,0)).ToArray();
        static int Count(Fallback.Load? load,uint item)=>
            load?.Materials.Plan.Missing.Where(e=>e.ItemId==item).Sum(e=>e.Quantity)??0;
        static WorkshopAmounts Raw(WorkshopSupply[] supplies,Dictionary<uint,int>? bags=null,int quality=0)=>
            Batch.Prepare(supplies,quality,bags??[],[],[],new Dictionary<uint,RetrievalRecipe[]>(),true);

        // One delivered hand-in, an existing ingot, three carried ores,
        // three stored ores and two FC ores. The other FC is out of range.
        const uint kit=21794,part=24361;
        RetrievalEntry[] queue=[new(kit,"Hull",1){WorkshopGroup="A"},new(kit,"Hull",1){WorkshopGroup="B"},
            new(part,"Part",1){WorkshopGroup="C"}];
        var saved=queue.ToArray();
        var scope=WorkshopSplitScope.Run(queue,"B");
        Dictionary<uint,WorkshopProject> projects=new(){
            [kit]=new(1,kit,"Hull",[[new(bar,"Bar",1,4),new(shop,"Purchase",1,1)]]),
            [part]=new(2,part,"Part",[[new(cloth,"Cloth",1,100)]])};
        Dictionary<uint,RetrievalRecipe[]> recipes=new(){
            [bar]=[new(44,bar,2,[new(ore,"Ore",5)],"Smith")]};
        var supplies=scope.Supplies(projects,new(kit,0,1,[new(bar,"Bar",1,4,1),new(shop,"Purchase",1,1)]),"A");
        Dictionary<uint,int> held=new(){[ore]=3};
        WorkshopAmounts Full(int stored)=>Batch.Prepare(supplies.SelectMany(s=>s),0,held,[],
            [new(bar,1,false,false),new(ore,3+stored,false,false),new(ore,2,false,true)],recipes,true);
        ChestStack[] slots=[new(0,0,ore,3,false,4),new(0,1,0,0,false,0),new(0,2,0,0,false,0)];
        Fallback.Load? Read(int stored,long previous=long.MaxValue)=>Fallback.Next(Full(stored),slots,held,
            _=>4,1,id=>id!=shop,previous:previous);
        var first=Read(0)!;
        Check(first.Remaining==7 && first.Materials.Plan.Missing is [{ItemId:ore,Quantity:5}],
            "one combined net demand, use one partial stack and keep a spare slot");
        Check(first.Materials.Plan.Withdraw.Length==0 && first.Materials.Plan.Steps.Length==0 &&
            first.Materials.Outputs.Length==0 && queue.SequenceEqual(saved) && held[ore]==3,
            "no withdrawal, crafting, collection, inventory or queue mutation");
        Check(WorkshopMaterialReturn.Reserve([],slots,first.Materials,false) is [{Item:ore,Nq:3,Hq:0}],
            "pre-existing bag stock remains protected from the deposit");
        var raw=WorkshopGatherList.WithBuffer(first.Materials.Plan,0);
        Check(raw.Missing.SequenceEqual(first.Materials.Plan.Missing) &&
            WorkshopGatherList.Build(raw.Missing,true,_=>true,_=>new(3,3)).Materials.Single().Target==11,
            "GBR adds its own counted stock once and excludes FC chest stock");
        Check(Read(0,first.Remaining)==null && Read(0,6)==null,"unchanged or larger shortage cannot repeat");
        var second=Read(5,first.Remaining)!;
        Check(second.Remaining==2 && Count(second,ore)==2,"next load credits the confirmed first deposit");
        Check(Read(7,second.Remaining)==null,"only a non-gatherable purchase remains");

        var empty=new Dictionary<uint,int>();
        var two=Raw([new(ore,"Ore",4,1),new(cloth,"Cloth",4,1)]);
        var buffered=Fallback.Next(two,Free(2),empty,_=>5,0,_=>true,100);
        Check(buffered?.Remaining==8 && Count(buffered,ore)==5 && Count(buffered,cloth)==5,
            "required materials get space before optional buffer");
        Check(Fallback.Next(Raw([new(ore,"Ore",4,1)],new(){[ore]=4}),Free(2),
            new Dictionary<uint,int>{{ore,4}},_=>10,0,_=>true,100)==null,"no buffer-only trip");
        Check(Fallback.Next(two,[new(0,0,ore,1,true,5),new(10000,0,0,0,false,0)],empty,
            _=>5,0,_=>true)==null,"HQ stacks and empty retainer slots do not count as NQ bag space");
        var other=new Dictionary<uint,uint>{{ore,99}};
        var privateLoad=Fallback.Next(two,Free(1),empty,_=>5,0,_=>true,other:other);
        Check(privateLoad?.Remaining==4 && Count(privateLoad,cloth)==4 && Count(privateLoad,ore)==0 &&
            other[ore]==99,"leave other enabled orders and their future deposits alone");
        Check(Fallback.Next(Raw([new(26508,"Frame",1,1)]),Free(1),empty,_=>99,0,_=>true)==null,
            "a frame is never a gathering order");
        Check(Fallback.Next(Raw([new(ore,"Ore",2,1)],quality:2),Free(1),empty,_=>99,0,_=>true)==null,
            "an HQ-only turn-in cannot be gathered");
        var shared=Batch.Prepare([new(ore,"Ore",2,1),new(bar,"Bar",1,1)],2,[],[],[],recipes,true);
        Check(Count(Fallback.Next(shared,Free(1),empty,_=>99,0,_=>true),ore)==5,
            "raw ingredient portion remains eligible alongside an HQ-only turn-in");

        var crystals=new Dictionary<uint,int>{{shard,9997},{crystal,9999}};
        var large=Raw([new(shard,"Shard",20_000,1),new(crystal,"Crystal",15_000,1)],crystals);
        var last=Fallback.Next(large,[],crystals,_=>999,0,_=>true,5);
        Check(Count(last,shard)==2 && Count(last,crystal)==0,
            "independent crystal pockets stop at 9,999 without using bag slots");
        crystals[shard]=9999;
        Check(Fallback.Next(large,[],crystals,_=>999,0,_=>true)==null,"full crystal pockets cannot spin");
        ChestStack[] nearlyFull=[new(10000,2,ore,9,false,10),new(12001,0,shard,9996,false,9999)];
        var storageLoad=Fallback.Next(two,Free(5),empty,_=>10,0,_=>true,storage:nearlyFull);
        Check(Count(storageLoad,ore)==1 && Count(storageLoad,cloth)==0,
            "only fill known retainer stack room");
        Check(Count(Fallback.Next(large,[],empty,_=>999,0,_=>true,storage:nearlyFull),shard)==3,
            "respect destination crystal space as well as the bag limit");
        Check(Fallback.Next(two,Free(2),empty,_=>10,0,_=>true,storage:[])==null,
            "no ordinary storage space prevents an impossible trip");
        var sharedSlot=Fallback.Next(two,Free(3),empty,_=>10,0,_=>true,storage:[new(10000,0,0,0,false,0)]);
        Check(Count(sharedSlot,ore)+Count(sharedSlot,cloth)==4,
            "different items cannot reserve the same empty retainer slot");
        var huge=Raw([new(ore,"Ore",1_000_000,1)],new(){[ore]=999_997});
        Check(Count(Fallback.Next(huge,Free(1),empty,_=>99,0,_=>true),ore)==2,
            "absolute GBR target stays at or below 999,999");
        Console.WriteLine($"PASS Big Split fallback · {checks} checks");
    }
}
