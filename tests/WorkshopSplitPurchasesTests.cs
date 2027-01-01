using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Batch=EquinoxCompanion.WorkshopBatchPolicy;
using Purchases=EquinoxCompanion.WorkshopSplitPurchases;

internal static class WorkshopSplitPurchasesTests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string description)
        {
            if(!ok)throw new InvalidOperationException("Big Split purchases · "+description);
            checks++;
        }

        // 010506Z · first group's reported material deficits. Include a shard
        // over 9,999 and a frame to catch accidental market purchases.
        const uint coke=5530,skin=12569,horn=5436,peacock=5119,shard=2;
        var request=Batch.Prepare([
            new(coke,"Coke",1,4203),new(skin,"Wyvern Skin",1,522),
            new(horn,"Aldgoat Horn",1,360),new(peacock,"Peacock Ore",1,1890),
            new(shard,"Fire Shard",1,31490),new(WorkshopFrames.FirstFrame,"Frame",1,1)
        ],0,new(){[shard]=647},[],[
            new(coke,3110,false,false),new(skin,362,false,false),new(horn,223,false,true),
            new(peacock,1780,false,false),new(shard,11770,false,false)
        ],new Dictionary<uint,RetrievalRecipe[]>(),false);
        var actual=Purchases.Build(40,request,5,false,id=>id==shard);
        Check(!actual.CompleteStock && actual.Projects==40,"surface partial records");
        Check(actual.BlockingTypes==4 && actual.RequiredUnits==1500,"required shortages exclude reserve");
        Check(actual.Lines.Single(r=>r.Item==coke) is {Required:1093,Buy:1304},"Coke");
        Check(actual.Lines.Single(r=>r.Item==skin) is {Required:160,Buy:187},"Wyvern Skin");
        Check(actual.Lines.Single(r=>r.Item==horn) is {Required:137,Buy:155},"Aldgoat Horn");
        Check(actual.Lines.Single(r=>r.Item==peacock) is {Required:110,Buy:205},"Peacock Ore");
        Check(!actual.Lines.Any(r=>r.Item==shard || WorkshopFrames.IsFrame(r.Item)),"no crystals or frames");
        Check(actual.Shopping.Sum(r=>r.Quantity)==1851,"buffered amount separate from gate");
        var pages=GcMaterialSplit.ShoppingPages(actual.Shopping);
        var list=new MarketShoppingList{Name="Big Split · Main",Items=pages.Single().ToList()};
        Check(GcMaterialSplit.SamePage(list,list.Name,GcMaterialSplit.ShoppingPages(actual.Shopping)[0]),
            "unchanged quantities can reuse the existing list");

        // The first 40 projects need no purchases. The last project consumes
        // an ingredient shared by the later kit groups and earlier upgrades.
        const uint kit=21794,upgrade=24361,bar=105,ore=5113;
        var jobs=Enumerable.Range(0,220).Select(i=>new RetrievalEntry(i<120?kit:upgrade,"Part",1){
            WorkshopGroup=i<120?"Kits "+(i/40):"FC "+((i-120)/20)}).ToArray();
        Dictionary<uint,WorkshopProject> projects=new(){
            [kit]=new(1,kit,"Kit",[[new(bar,"Bar",1,1)]]),
            [upgrade]=new(2,upgrade,"Upgrade",[[new(bar,"Bar",1,2)],[new(horn,"Horn",1,1)]])};
        Dictionary<uint,RetrievalRecipe[]> recipes=new(){
            [bar]=[new(99,bar,2,[new(coke,"Coke",3),new(ore,"Ore",4)],"Smith")]};
        Purchases Read(RetrievalEntry[] remaining,int extra=0,int buffer=0,WorkshopPhase? phase=null)
        {
            var supplies=WorkshopLivePolicy.Supplies(remaining,remaining.Length,projects,phase);
            var all=Batch.Prepare(supplies.SelectMany(s=>s),0,new(){[coke]=60+extra},[],
                [new(coke,180,false,false),new(coke,120,false,true),new(horn,99,false,false)],recipes,true);
            return Purchases.Build(remaining.Length,all,buffer,true,id=>id==ore);
        }
        Check(Read(jobs[..40]).BlockingTypes==0,"first group alone appears ready");
        var full=Read(jobs);
        Check(full.Projects==220 && full.BlockingTypes==2,"late shortages prevent first GBR load");
        Check(full.Lines.Single(r=>r.Item==coke).Required==120,"combined stock allocated exactly once");
        Check(full.Lines.Single(r=>r.Item==horn).Required==1,"last FC job included");
        Check(Read(jobs,119).RequiredUnits==2,"partial purchases rechecked");
        Check(Read(jobs,120).RequiredUnits==1,"another material remains");
        Check(Read(jobs[121..]).RequiredUnits==0,"completed prefix excluded");
        Check(Read(jobs[120..],phase:new(upgrade,1,2,[new(horn,"Horn",1,1,1)])).RequiredUnits==0,
            "delivered sets excluded");
        var reserve=Read(jobs[121..],buffer:5);
        Check(reserve.BlockingTypes==0 && reserve.Shopping.Single().Quantity==5,"reserve alone never blocks");
        Check(Read(jobs[..40],buffer:5).Shopping.Length==0,"spare stock pays for the reserve");

        var help=new WorkshopHelpPlan{Owner=1,Helpers=new(){[1]=new("Owner",DateTimeOffset.UtcNow,new(){[coke]=80}),
            [2]=new("Alt",DateTimeOffset.UtcNow,new(){[coke]=50})},Pending=new(){[3]=new(coke,20,0)}};
        var known=full.WithHelpers(help);
        Check(known.Lines.Single(r=>r.Item==coke) is {Buy:50,Incoming:70},"helper and pending credit, owner excluded");
        Check(known.RequiredUnits==121 && known.BlockingTypes==2,"handoff still required");
        var hq=Batch.Prepare([new(horn,"Horn",2,1)],2,new(){[horn]=10},[],[],recipes,true);
        var high=Purchases.Build(1,hq,0,true,_=>true);
        Check(high.Lines.Single() is {Hq:2,Required:2,Buy:2},"normal gathering cannot satisfy HQ-only sets");
        Check(high.WithHelpers(new(){Helpers=new(){[2]=new("Alt",DateTimeOffset.UtcNow,new(){[horn]=5})}})
            .Shopping.Single().Quantity==2,"NQ helper supplies cannot satisfy HQ");
        Console.WriteLine($"PASS Big Split purchases · {checks} checks");
    }
}
