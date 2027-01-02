using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Batch=EquinoxCompanion.WorkshopBatchPolicy;
using Split=EquinoxCompanion.WorkshopSplitPolicy;
using Forecast=EquinoxCompanion.WorkshopLoadForecast;

internal static class WorkshopLoadForecast1097Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Workshop load forecast · "+why);
            checks++;
        }
        const uint shard=2,ore=500,bar=501,gear=502;
        var kit=new RetrievalEntry(21794,"Hull",1){WorkshopGroup="Kits 1–10"};
        var window=new WorkshopWindow([..Enumerable.Repeat(kit,40),kit with{WorkshopGroup="Kits 11–20"}],
            Enumerable.Repeat(WorkshopChapter.Registration,41).ToArray());
        var free=Enumerable.Range(0,16).Select(i=>new ChestStack(0,i,0,0,false,0)).ToArray();
        var empty=new Dictionary<uint,int>();
        var stock=new Batch.StockTotals([]);
        Dictionary<uint,RetrievalRecipe[]> recipes=new(){
            [gear]=[new(41,gear,1,[new(shard,"Shard",3)],"Smith")],
            [bar]=[new(42,bar,1,[new(shard,"Shard",1)],"Smith")]};
        WorkshopAmounts Make(int n)=>Batch.Prepare([new(gear,"Gear",n,1)],0,[],[],[],recipes,true);
        WorkshopArtisanBatch Fit(WorkshopAmounts a,int max=int.MaxValue,int buffer=0)=>
            Split.Fit(window,a,recipes,empty,m=>Batch.SpaceIndexed(m,free,stock,_=>999,1,0),max,buffer);
        int? Count(WorkshopAmounts a,WorkshopArtisanBatch first,int buffer=0)=>
            Forecast.Count(a,first,recipes,empty,free,stock,_=>999,0,buffer,null,0);

        var group=Make(16665);
        var selected=Fit(group);
        Check(window.GroupLength==40 && selected.Materials.Plan.Steps.Single().Crafts==3333,"40 projects, 3333 crafts in first list");
        Check(Count(group,selected)==5,"five loads limited by shards");
        Check(Forecast.Total(1,5)==5 && Forecast.Total(2,4)==5 && Forecast.Total(5,1)==5,"count active load only once");
        Check(Forecast.Label(1,5)=="Crafting load 1/5 (est.)","display");
        Check(Forecast.Label(2,Forecast.Total(2,2))=="Crafting load 2/3 (est.)","revised estimate");
        Check(Forecast.Label(3,null)=="Crafting load 3" && Forecast.Label(3,1)=="Crafting load 3","legacy save or stale estimate");
        Check(Forecast.Total(0,1)==null && Forecast.Total(1,null)==null && Forecast.Total(4,0)==null,"no invented count");
        Check(Forecast.Total(int.MaxValue,2)==null && Forecast.Total(1,129)==null,"range guard");
        Check(Forecast.Total(1,1)==1 && Forecast.Label(1,1)=="Crafting load 1/1 (est.)","new group resets");
        Check(Count(Make(3333),Fit(Make(3333)))==1,"last load");
        Check(Count(Make(3334),Fit(Make(3334)))==2,"one craft over capacity");
        Check(Count(Make(3333),Fit(Make(3333),buffer:1),1)==2,"planned buffer affects capacity");
        Check(Count(Make(3334),Fit(Make(3334),1))==2,"short first load does not limit future loads");
        var uneven=Batch.Prepare([new(gear,"Gear",3333,1),new(bar,"Bar",10000,1)],0,[],[],[],recipes,true);
        Check(Count(uneven,Fit(uneven))==3,"later recipes cost fewer shards");
        var stale=Fit(Make(3334));
        Check(Count(Make(1),stale)==null,"mismatched prefix");
        Check(Count(group,selected with{Space=new(5,4,"")})==null,"blocked load");
        Check(Forecast.Count(group,selected,new Dictionary<uint,RetrievalRecipe[]>(),empty,free,stock,_=>999,0,0,null,0)==null,"recipe changes do not break automation");
        Check(Forecast.Start(group,selected,recipes,empty,free,stock,_=>throw new InvalidOperationException(),0,0,null,0)==null,"unavailable game data");
        Check(group.Plan.Steps.Single().Crafts==16665 && empty.Count==0 && stock.ByQuality.Count==0,"no live mutations");

        // The first craft consumes the final stack of ore. Its net bars
        // become stored stock for the later recipe, with no double counting.
        Dictionary<uint,RetrievalRecipe[]> chain=new(){
            [bar]=[new(51,bar,2,[new(ore,"Ore",1)],"Smith")],
            [gear]=[new(52,gear,1,[new(bar,"Bar",2)],"Smith")]};
        var held=new Dictionary<uint,int>{{ore,5}};
        ChestStack[] slots=[new(0,5,ore,5,false,999),..free.Take(3)];
        var all=Batch.Prepare([new(gear,"Gear",5,1)],0,held,[],[],chain,true);
        var wave=Split.Fit(window,all,chain,held,m=>Batch.SpaceIndexed(m,slots,stock,_=>999,1,0),5);
        Check(wave.Materials.Outputs.Single().Quantity==10,"net intermediate yield");
        Check(Forecast.Count(all,wave,chain,held,slots,stock,_=>999,0,0,null,0)==2,"consumed input frees space for later load");
        Check(held[ore]==5 && slots[0].Quantity==5 && all.Plan.Steps.Length==2,"slot and list snapshots unchanged");
        Check(Forecast.Start(Make(1),Fit(Make(1)),recipes,empty,free,stock,_=>999,0,0,null,0) is {IsCompletedSuccessfully:true,Result:1},"last wave available immediately");
        var protectedStock=new Batch.StockTotals([new(ore,5,true,false),new(ore,2,false,false)]);
        var mixed=Batch.PrepareIndexed([new(ore,"Ore",2,1),new(gear,"Gear",5,1)],0,empty,empty,protectedStock,chain,true);
        var prefix=Split.Fit(window,mixed,chain,empty,m=>Batch.SpaceIndexed(m,free,protectedStock,_=>999,1,0),5);
        Check(prefix.Materials.Hq.Single().Quantity==5,"ordinary copies reserved for turn-in");
        Check(Forecast.Count(mixed,prefix,chain,empty,free,protectedStock,_=>999,0,0,null,0)==2,"quality allocation in future waves");
        Check(protectedStock.ByQuality[(ore,true)]==5 && protectedStock.ByQuality[(ore,false)]==2 &&
            mixed.TurnInStock[ore].FreeNq==0,"quality allocations unchanged");
        Console.WriteLine($"PASS Workshop load forecast · {checks} checks");
    }
}
