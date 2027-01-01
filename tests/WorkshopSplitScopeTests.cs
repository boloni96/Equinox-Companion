using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Scope=EquinoxCompanion.WorkshopSplitScope;
using Batch=EquinoxCompanion.WorkshopBatchPolicy;

internal static class WorkshopSplitScopeTests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Big Split range · "+reason);
            checks++;
        }
        void Reject(Action act,string reason)
        {
            try{act();}catch(InvalidOperationException){checks++;return;}
            throw new InvalidOperationException("Big Split range accepted "+reason);
        }

        string[] names=["Kits 1–10","Kits 11–20","Kits 21–30","FC 1 · Comfy Haven","FC 2 · Peaceful Haven",
            "FC 3 · Rested Haven","FC 4 · Starlit Haven","FC 5 · The Sir Haven"];
        int[] sizes=[40,40,40,21,21,21,17,20];
        const uint hull=21794,up=24361,bar=5067,ore=5119,skin=12569;
        var all=names.SelectMany((label,n)=>Enumerable.Repeat(
            new RetrievalEntry(n<3?hull:up,"Project",1){WorkshopGroup=label},sizes[n])).ToArray();
        var copy=all.ToArray();
        var blocks=Scope.Blocks(all);
        Check(blocks.Length==8 && blocks[2].Start==80 && blocks[7].Start==200,"eight saved groups");
        var legacy=Scope.Run(all,"");
        Check(legacy.All && legacy.Parts.Length==220,"old saves default to all");
        var first=Scope.Pick(all,new HashSet<string>{names[0]});
        Check(first.Parts.Length==40 && first.Prefix && first.Through==names[0],"next only");
        Check(first.RunEnd(false)=="" && first.RunEnd(true)==names[0],"shopping for one group need not stop the run");
        Check(Scope.Run(all[40..],first.RunEnd(false)).Parts.Length==180,"continue to the second group after the first purchase");
        var twenty=Scope.Pick(all,new HashSet<string>{names[1],names[0]});
        Check(twenty.Parts.Length==80 && twenty.Prefix && twenty.Through==names[1],"next two ordered by queue");
        Check(twenty.RunEnd(false)=="" && twenty.RunEnd(true)==names[1],"shop for twenty or explicitly stop at twenty");
        Check(twenty.Parts.SequenceEqual(all.Take(80)) && all.SequenceEqual(copy),"original queue unchanged");
        Check(Scope.Run(all,twenty.Through).Parts.SequenceEqual(twenty.Parts),"same range on start");
        Check(Scope.Run(all[13..],twenty.Through).Parts.Length==67,"partial current group");
        Check(Scope.Run(all[40..],twenty.Through).Parts.Length==40,"second group cannot extend into third");
        Check(!Scope.Reached(names[0],names[1],twenty.Through),"continue between the two kits groups");
        Check(!Scope.Reached(names[1],names[1],twenty.Through),"no stop between smaller batches");
        Check(Scope.Reached(names[1],names[2],twenty.Through),"pause before kit 21");
        Check(!Scope.Reached(names[1],names[2],""),"legacy all continues");
        Check(Scope.Run([all[0] with{ExtraFrameOriginal=true},..all],twenty.Through).Parts.Length==81,
            "inserting a frame does not move the end group");
        Reject(()=>Scope.Run(all[80..],twenty.Through),"expired endpoint");
        Reject(()=>Scope.Run([all[0],all[40],all[0]],names[0]),"ambiguous endpoint");
        Reject(()=>Scope.Pick(all,new HashSet<string>()),"empty selection");
        Reject(()=>Scope.Pick(all,new HashSet<string>{names[0],"Unknown"}),"stale selection");
        var later=Scope.Pick(all,new HashSet<string>{names[6],names[3]});
        Check(!later.Prefix && later.Parts.Length==38 && later.Labels[0]==names[3],"later FCs for shopping");
        Reject(()=>{_ = later.Through;},"skipping forward for execution");
        Reject(()=>later.RunEnd(false),"changing the run from a shopping-only selection");
        var gap=Scope.Pick(all,new HashSet<string>{names[0],names[2]});
        Check(!gap.Prefix && gap.Parts.Length==80,"gap is shopping only");
        Check(Scope.Pick(all,names.ToHashSet()).Through=="","all restores legacy range");
        RetrievalEntry[] appended=[..all,new(hull,"Manual",1)];
        var grouped=Scope.Pick(appended,names.ToHashSet());
        Check(first.RunEnd(false,names[^1])==names[^1],"exclude manual projects when continuing beyond shopping");
        Check(grouped.Through==names[^1] && Scope.Run(appended,grouped.Through).Parts.Length==220,
            "appending manual projects preserves group selection and sets a hard stop");
        Reject(()=>Scope.Run(appended,""),"unbounded run into ungrouped projects");
        Reject(()=>Scope.Blocks([all[0],appended[^1],all[40]]),"ungrouped gap");

        // Credit one shared stack across both chosen groups. A shortage on
        // the last FC must never stop the first twenty kit orders.
        Dictionary<uint,WorkshopProject> projects=new(){
            [hull]=new(1,hull,"Kit",[[new(bar,"Ingot",1,1)]]),
            [up]=new(2,up,"Upgrade",[[new(skin,"Skin",1,1)]])};
        Dictionary<uint,RetrievalRecipe[]> recipes=new(){
            [bar]=[new(1,bar,1,[new(ore,"Ore",9)],"Smith")]};
        WorkshopSplitPurchases Price(Scope scope,int have,int buffer,WorkshopPhase? phase=null)
        {
            var rows=scope.Supplies(projects,phase,names[0]);
            var a=Batch.Prepare(rows.SelectMany(r=>r),0,new(){[ore]=have},[],[],recipes,true);
            return WorkshopSplitPurchases.Build(scope.Parts.Length,a,buffer,true,id=>false);
        }
        Check(Price(twenty,360,5).Lines.Single() is {Required:360,Buy:396},"one stock credit and one reserve");
        Check(Price(first,360,5).BlockingTypes==0 && Price(twenty,360,5).BlockingTypes==1,
            "later purchases cannot block a supplied first group");
        Check(Price(twenty,720,5).BlockingTypes==0 && Price(legacy,720,5).BlockingTypes==2,
            "later group deficits do not block selected groups");
        var active=new WorkshopPhase(hull,0,1,[new(bar,"Ingot",1,1,1)]);
        Check(Price(twenty,0,0,active).RequiredUnits==711,"already delivered first stage excluded");
        Check(Price(later,0,0,active).RequiredUnits==38,"unrelated live phase ignored");
        Check(Price(Scope.Pick(all,new HashSet<string>{names[1]}),0,0,active).RequiredUnits==360,
            "identical later project never inherits active receipt");

        // First 80 projects in the 010506Z plan, after crediting existing
        // intermediates. One reserve on the combined demand, then raw stock.
        const uint coke=5530,horn=5436;
        var report=Batch.Prepare([
            new(coke,"Coke",1,8523),new(ore,"Peacock Ore",1,3780),
            new(skin,"Wyvern Skin",1,1062),new(horn,"Aldgoat Horn",1,720)
        ],0,[],[],[
            new(coke,3110,false,false),new(ore,1780,false,false),
            new(skin,362,false,false),new(horn,223,false,true)
        ],new Dictionary<uint,RetrievalRecipe[]>(),false);
        var shopping=WorkshopSplitPurchases.Build(twenty.Parts.Length,report,5,false,id=>false);
        Check(shopping.Lines.Single(r=>r.Item==coke) is {Required:5413,Buy:5840},"20 kits · Coke");
        Check(shopping.Lines.Single(r=>r.Item==ore) is {Required:2000,Buy:2189},"20 kits · Peacock Ore");
        Check(shopping.Lines.Single(r=>r.Item==skin) is {Required:700,Buy:754},"20 kits · Wyvern Skin");
        Check(shopping.Lines.Single(r=>r.Item==horn) is {Required:497,Buy:533},"20 kits · Aldgoat Horn");

        var q=new WorkshopQueueSave{Character=12,Items=all,SplitThroughGroup=twenty.Through};
        var saved=WorkshopBatchCheckpoint.Capture(q,1,1,0,4,0,2,"Review",all);
        Check(saved.SplitThroughGroup==names[1] && saved.Remaining.Length==220,"keep full checkpoint plus endpoint");
        WorkshopPolicy.Clear(q,0,"");
        Check(q.SplitThroughGroup=="","clearing a queue resets its range");
        Console.WriteLine($"PASS Big Split range · {checks} checks");
    }
}
