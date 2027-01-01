using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Batch=EquinoxCompanion.WorkshopBatchPolicy;
using Buy=EquinoxCompanion.WorkshopSplitPurchases;
using Scope=EquinoxCompanion.WorkshopSplitScope;

internal static class WorkshopBuyAll1077Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string message)
        {
            if(!ok)throw new InvalidOperationException("Workshop Buy all · "+message);
            checks++;
        }
        const uint kit=21794,upgrade=24361,ingot=5067,ore=5116,coke=5530,shard=2;
        string[] names=["Kits 1–10","Kits 11–20","Kits 21–30","FC 1","FC 2","FC 3","FC 4","FC 5"];
        int[] sizes=[40,40,40,21,21,21,17,20];
        var projects=names.SelectMany((s,i)=>Enumerable.Repeat(
            new RetrievalEntry(i<3?kit:upgrade,"Part",1){WorkshopGroup=s},sizes[i])).ToArray();
        var queue=new WorkshopQueueSave{Name="Main",Character=1,Items=projects,SplitThroughGroup=names[1]};
        var checkpoint=WorkshopBatchCheckpoint.Capture(queue,410,1,0,40,0,2,"Crafting",projects);
        queue.BatchCheckpoint=checkpoint;
        Dictionary<uint,WorkshopProject> catalog=new(){
            [kit]=new(1,kit,"Kit",[[new(ingot,"Ingot",1,1)]]),
            [upgrade]=new(2,upgrade,"Upgrade",[[new(coke,"Coke",1,1)]])};
        Dictionary<uint,RetrievalRecipe[]> recipes=new(){
            [ingot]=[new(99,ingot,1,[new(ore,"Cobalt Ore",2),new(shard,"Fire Shard",1)],"Smith")]};
        Buy Read(bool all,int[] groups,WorkshopPhase? phase=null)
        {
            var scope=Scope.Pick(projects,groups.Select(i=>names[i]).ToHashSet());
            var supplies=scope.Supplies(catalog,phase,names[0]);
            var amounts=Batch.Prepare(supplies.SelectMany(x=>x),0,new(){[ingot]=10,[ore]=35},[],
                [new(ore,15,false,false),new(coke,4,false,true)],recipes,true);
            return Buy.Build(scope.Parts.Length,amounts,0,true,id=>id==ore || id==shard,all)
                with{AllGroups=scope.All,Groups=scope.Labels,Scope=scope.Summary};
        }
        int[] eight=[0,1,2,3,4,5,6,7];
        var standard=Read(false,eight);
        Check(!standard.IncludeGatherables && standard.Lines.Single() is {Item:coke,Buy:96},"original shopping mode");
        var full=Read(true,eight);
        Check(full.IncludeGatherables && full.AllGroups && full.Groups.Length==8 && full.Projects==220,"full selection");
        Check(full.Lines.Single(l=>l.Item==ore).Buy==170,"finished ingots and shared ore stock counted once");
        Check(full.Lines.Single(l=>l.Item==shard).Buy==110,"craft inputs include shards");
        Check(full.Lines.Single(l=>l.Item==coke).Buy==96 && full.Lines.Length==3,"include non-gatherable too");
        Check(Read(true,[0]).Lines.Single(l=>l.Item==ore).Buy==10,"first group only");
        Check(Read(true,[0,1]).Lines.Single(l=>l.Item==ore).Buy==90,"next two share stock");
        Check(Read(true,[5,3]).Lines.Single().Buy==38,"non-consecutive FCs");
        var phase=new WorkshopPhase(kit,0,1,[new(ingot,"Ingot",1,1,1)]);
        Check(Read(true,[0],phase).Lines.Single(l=>l.Item==ore).Buy==8,"exclude delivered sets");
        Check(Read(true,[1],phase).Lines.Single(l=>l.Item==ore).Buy==10,"other group keeps its own phase");
        Check(ReferenceEquals(checkpoint,queue.BatchCheckpoint) && queue.Completed==0 &&
            queue.SplitThroughGroup==names[1] && checkpoint.Stage=="Crafting","shopping leaves live range untouched");
        Check(Read(false,[0]).BlockingTypes==0 && Read(false,eight).Lines.SequenceEqual(standard.Lines),"production gate unchanged");

        var amounts=Batch.Prepare([new(shard,"Fire Shard",1,31490),new(WorkshopFrames.FirstFrame,"Frame",1,1)],
            0,new(){[shard]=9995},[],[new(shard,2422,false,false)],recipes,false);
        var buffered=Buy.Build(220,amounts,1,false,_=>throw new Exception("unexpected GBR query"),true);
        Check(!buffered.CompleteStock && buffered.Lines.Single() is {Item:shard,Required:19073,Buy:19388},
            "1% once, full crystal demand, frames excluded");
        Check(buffered.MultipleCrystalLoads(new Dictionary<uint,int>()),"large shortage");
        var small=Read(true,[0]);
        Check(!small.MultipleCrystalLoads(new Dictionary<uint,int>{{shard,9969}}) &&
            small.MultipleCrystalLoads(new Dictionary<uint,int>{{shard,9970}}),"exact crystal headroom");
        var pages=GcMaterialSplit.ShoppingPages(buffered.Shopping);
        Check(pages.Single().Single().Quantity==19388,"no 9,999 truncation");
        Check(standard.ShoppingTitle("Main")=="Big Split · Main" &&
            full.ShoppingTitle("Main")!=standard.ShoppingTitle("Main"),"separate shopping lists");
        Check(small.ShoppingTitle("Main").Contains(names[0]) &&
            small.ShoppingTitle(new string('x',120)).Length<=80,"scope and length");
        var page=new MarketShoppingList{Name=buffered.ShoppingTitle("Main"),Items=pages[0].ToList()};
        Check(GcMaterialSplit.SamePage(page,buffered.ShoppingTitle("Main"),pages[0]),"unchanged list reuse");

        var help=new WorkshopHelpPlan{Owner=1,Helpers=new(){[1]=new("Owner",DateTimeOffset.UtcNow,new(){[ore]=50}),
            [2]=new("Helper",DateTimeOffset.UtcNow,new(){[ore]=3})},Pending=new(){[3]=new(ore,2,0)}};
        Check(small.WithHelpers(help).Lines.Single(l=>l.Item==ore) is {Incoming:5,Buy:5},"only additional incoming stock");
        var high=Batch.Prepare([new(ore,"Cobalt Ore",2,1)],2,new(){[ore]=10},[],[],recipes,true);
        Check(Buy.Build(1,high,0,true,_=>true,true).WithHelpers(help).Lines.Single() is {Buy:2,Hq:2},
            "wrong quality and helper NQ cannot hide HQ-only orders");
        var stocked=Batch.Prepare([new(ore,"Cobalt Ore",1,100)],0,new(){[ore]=105},[],[],recipes,true);
        Check(Buy.Build(1,stocked,5,true,_=>true,true).Shopping.Length==0,"owned buffer needs no purchase");
        Console.WriteLine($"PASS Workshop Buy all 1077 · {checks} checks");
    }
}
