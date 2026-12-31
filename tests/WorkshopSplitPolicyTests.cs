using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Batch=EquinoxCompanion.WorkshopBatchPolicy;
using Split=EquinoxCompanion.WorkshopSplitPolicy;

internal static class WorkshopSplitPolicyTests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Workshop split · "+reason);
            checks++;
        }
        void Reject(Action action,string reason)
        {
            try{action();}
            catch(InvalidOperationException){checks++;return;}
            throw new InvalidOperationException("Workshop split accepted "+reason);
        }
        const uint ore=101,bar=102,oil=103,plate=104,gear=105,shard=2;
        static int Count(IEnumerable<RetrievalEntry> rows,uint id)=>rows.Where(e=>e.ItemId==id).Sum(e=>e.Quantity);
        static PreparationRow Row(WorkshopAmounts a,uint id)=>a.Plan.Rows.Single(r=>r.ItemId==id);
        static ChestStack[] Free(int n)=>Enumerable.Repeat(new ChestStack(0,0,0,0,false,1),n).ToArray();
        var part=new RetrievalEntry(21794,"Hull",1){WorkshopGroup="Kits 1–10"};
        var window=new WorkshopWindow([part,part,part with{WorkshopGroup="Kits 11–20"}],
            [WorkshopChapter.Registration,WorkshopChapter.Registration,WorkshopChapter.Registration]);
        Dictionary<uint,RetrievalRecipe[]> tree=new(){
            [bar]=[new(51,bar,3,[new(ore,"Ore",2)],"Smith")],
            [plate]=[new(52,plate,1,[new(bar,"Bar",2),new(oil,"Oil",1)],"Smith")],
            [gear]=[new(53,gear,1,[new(bar,"Bar",1),new(plate,"Plate",1)],"Smith")]};
        Dictionary<uint,int> bags=new(){[ore]=3,[bar]=1,[gear]=1};
        WorkshopBulkStock[] stock=[new(ore,3,false,false),new(oil,3,false,true)];
        var all=Batch.Prepare([new(gear,"Gear",4,1)],0,bags,[],stock,tree,true);
        Check(all.Plan.Steps.Select(s=>s.ItemId).SequenceEqual(new[]{bar,plate,gear}) &&
            all.Plan.Steps.All(s=>s.Crafts==3),"three subcrafts of each kind in dependency order");
        var early=Split.Slice(all,tree,bags,2);
        Check(early.Plan.Steps is [{ItemId:bar,Crafts:2,Yield:3}] && Row(early,ore) is {Required:4,Bags:3,Retainers:1}
            && Count(early.Plan.Withdraw,ore)==1 && Count(early.Outputs,bar)==7,
            "partial yield adds to existing bars and credits ore in bags once");
        Check(early.Plan.Rows.Length==2 && early.Plan.Missing.Length==0 && early.Outputs.Length==1,
            "later recipe inputs and finished outputs are excluded from the prefix");
        var middle=Split.Slice(all,tree,bags,4);
        Check(Row(middle,bar) is {CraftQuantity:9,RequestedQuantity:7} && Count(middle.Outputs,bar)==8 &&
            Count(middle.Outputs,plate)==1 && Count(middle.Plan.Withdraw,oil)==1,
            "the first plate consumes two bars before setting the absolute output floor");
        var almost=Split.Slice(all,tree,bags,8);
        Check(Count(almost.Outputs,bar)==2 && Count(almost.Outputs,plate)==1 && Count(almost.Outputs,gear)==3,
            "shared intermediates used across two parent recipes count only once");
        var full=Split.Slice(all,tree,bags,9);
        Check(full.Outputs is [{ItemId:gear,Quantity:4}] && Row(full,bar).RequestedQuantity==0 &&
            Row(full,plate).RequestedQuantity==0 && full.Plan.Withdraw.Sum(e=>e.Quantity)==6,
            "fully consumed intermediates do not become receipt requirements");
        Check(!Batch.OutputsPresent(full.Outputs,new Dictionary<uint,int>{{gear,3}}) &&
            Batch.OutputsPresent(full.Outputs,new Dictionary<uint,int>{{gear,4}}),
            "pre-existing finished items cannot stand in for the new output");
        Check(all.Plan.Steps.All(s=>s.Crafts==3) && bags[bar]==1 && all.Outputs.Length==1,
            "repeated searches leave the full plan and inventory unchanged");
        Reject(()=>Split.Slice(all,tree,bags,0),"zero crafts");
        Reject(()=>Split.Slice(all,tree,bags,10),"more than the remaining list");
        Reject(()=>Split.Slice(all,new Dictionary<uint,RetrievalRecipe[]>(),bags,1),"a vanished recipe");

        // A direct turn-in and a subcraft compete for one item. Direct sets
        // retain their bag and NQ/HQ storage allocations during a split.
        Dictionary<uint,RetrievalRecipe[]> shared=new(){
            [plate]=[new(54,plate,1,[new(bar,"Bar",3)],"Smith")]};
        WorkshopSupply[] order=[new(bar,"Bar",4,1),new(plate,"Plate",1,1)];
        var held=new Dictionary<uint,int>{{bar,4}};
        var reserved=Batch.Prepare(order,0,held,[],[new(bar,3,false,false)],shared,true);
        var pull=Split.Slice(reserved,shared,held,1);
        Check(Row(pull,bar) is {Required:3,Bags:0,Retainers:3} && Count(pull.Plan.Withdraw,bar)==3 &&
            Count(pull.Nq,bar)==3 && pull.Hq.Length==0,"leave the complete turn-in in bags");
        var empty=new Dictionary<uint,int>();
        WorkshopBulkStock[] mixed=[new(bar,4,false,false),new(bar,3,true,false)];
        var nqSet=Batch.Prepare(order,0,empty,[],mixed,shared,true);
        var hqPull=Split.Slice(nqSet,shared,empty,1);
        Check(Count(nqSet.Nq,bar)==4 && Count(hqPull.Hq,bar)==3 && hqPull.Nq.Length==0 &&
            Count(hqPull.Plan.Withdraw,bar)==3 &&
            CraftingPreparation.IngredientWithdrawals(hqPull.Plan,hqPull.Nq.Concat(hqPull.Hq)).Length==0,
            "the ingredient-only HQ pull leaves the NQ set untouched and is not requested twice");
        var hqSet=Batch.Prepare(order,2,empty,[],[new(bar,5,true,false),new(bar,2,false,false)],shared,true);
        var mixedPull=Split.Slice(hqSet,shared,empty,1);
        Check(Count(hqSet.Hq,bar)==4 && Count(mixedPull.Nq,bar)==2 && Count(mixedPull.Hq,bar)==1,
            "an HQ turn-in leaves two ordinary bars and one HQ bar for crafting");
        var shortage=Batch.Prepare(order,0,empty,[],[new(bar,6,false,false)],shared,true);
        var blocked=Split.Slice(shortage,shared,empty,1);
        Check(Count(blocked.Plan.Withdraw,bar)==2 && Count(blocked.Plan.Missing,bar)==1 &&
            Batch.NextAction(new(window,window.Length,blocked,new(2,10,"")),true)==WorkshopBatchAction.Blocked,
            "a missing ingredient cannot be taken from a turn-in");

        Dictionary<uint,RetrievalRecipe[]> crystals=new(){
            [gear]=[new(55,gear,1,[new(shard,"Shard",3)],"Smith")]};
        WorkshopBulkStock[] shardStock=[new(shard,6,false,false)];
        var carried=new Dictionary<uint,int>{{shard,9996}};
        var many=Batch.Prepare([new(gear,"Gear",3334,1)],0,carried,[],shardStock,crystals,true);
        WorkshopSpace CrystalSpace(WorkshopAmounts amounts)=>Batch.Space(amounts,Free(10),shardStock,_=>999,1,0);
        var safe=Split.Fit(window,many,crystals,carried,CrystalSpace);
        Check(safe.Space.Fits && safe.Materials.Plan.Steps is [{Crafts:3333}] &&
            Row(safe.Materials,shard).Required==9999 && Count(safe.Materials.Plan.Withdraw,shard)==3 &&
            !CrystalSpace(Split.Slice(many,crystals,carried,3334)).Fits,"stop at the 9,999 shard limit");
        Check(safe.Count==2 && safe.Window.Remaining.Length==3,
            "the project group and continuation are independent of the craft count");

        var dry=Batch.Prepare([new(gear,"Gear",40000,1)],0,empty,[],[],crystals,true);
        var wave=Split.Fit(window,dry,crystals,empty,CrystalSpace,buffer:5);
        Check(wave.Materials.Plan.Steps is [{Crafts:3174}] &&
            Count(WorkshopGatherList.WithBuffer(wave.Materials.Plan,5).Missing,shard)==9999 &&
            Count(wave.Materials.Plan.Missing,shard)==9522,"only one buffered shard load exported out of 120,000");
        var sharing=Split.Fit(window,dry,crystals,empty,CrystalSpace,other:new Dictionary<uint,uint>{{shard,99}});
        Check(sharing.Materials.Plan.Steps is [{Crafts:3300}] && Row(sharing.Materials,shard).Required==9900,
            "leave 99 shard positions for the other enabled order");
        var stocked=Batch.Prepare([new(gear,"Gear",40000,1)],0,new Dictionary<uint,int>{{shard,9999}},[],[],crystals,true);
        var pinned=Split.Fit(window,stocked,crystals,new Dictionary<uint,int>{{shard,9999}},CrystalSpace,3174,5);
        Check(pinned.Materials.Plan.Steps is [{Crafts:3174}] && pinned.Materials.Plan.Missing.Length==0 &&
            WorkshopGatherList.WithBuffer(pinned.Materials.Plan,5).Missing.Length==0,
            "gathering cannot expand the loaded prefix or add another buffer");
        Check(Split.Fit(window,stocked,crystals,new Dictionary<uint,int>{{shard,9999}},CrystalSpace,10,5).Materials.Plan.Steps is [{Crafts:10}],
            "more space after withdrawal does not extend the scheduled recipe list");
        Check(Row(blocked,bar).Available==2 && Count(WorkshopGatherList.WithBuffer(blocked.Plan,5).Missing,bar)==2,
            "buffer cannot consume the four normal turn-ins");
        Dictionary<uint,RetrievalRecipe[]> singles=new(){
            [gear]=[new(56,gear,1,[new(ore,"Ore",1)],"Smith")]};
        WorkshopBulkStock[] raw=[new(ore,10,false,false)];
        var bulk=Batch.Prepare([new(gear,"Gear",10,1)],0,empty,[],raw,singles,true);
        WorkshopArtisanBatch Fit(int free)=>Split.Fit(window,bulk,singles,empty,
            a=>Batch.Space(a,Free(free),raw,_=>1,1,1));
        var oreWave=Batch.Prepare([new(gear,"Gear",999,1)],0,empty,[],[],singles,true);
        var reserve=Split.Fit(window,oreWave,singles,empty,a=>Batch.Space(a,Free(10),[],_=>999,1,0),buffer:1);
        Check(reserve.Space.MissingSlots==2 && Count(reserve.Materials.Plan.Missing,ore)==999,
            "a reserve which crosses a stack boundary takes a second slot without changing recipes");
        var tight=Fit(8);
        Check(tight.Space is {Fits:true,Slots:8,WithdrawSlots:3,CraftSlots:3} &&
            tight.Materials.Plan.Steps is [{Crafts:3}],"fit three pulls and outputs plus two reserved slots");
        var noRoom=Fit(3);
        Check(!noRoom.Space.Fits && noRoom.Materials.Plan.Steps is [{Crafts:1}] &&
            Batch.NextAction(noRoom,true)==WorkshopBatchAction.Blocked,"a single craft that does not fit remains blocked");
        Check(Fit(22).Materials.Plan.Steps is [{Crafts:10}],"all ten crafts fit without a split");
        var already=Batch.Prepare([new(gear,"Gear",1,1)],0,new(){{gear,1}},[],raw,singles,true);
        Reject(()=>Split.Fit(window,already,singles,empty,CrystalSpace),"an already supplied recipe list");
        Console.WriteLine($"PASS · {checks} workshop split checks");
    }
}
