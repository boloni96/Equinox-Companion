using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Policy=EquinoxCompanion.WorkshopSplitFallbackPolicy;
using Return=EquinoxCompanion.WorkshopMaterialReturn;
using Batch=EquinoxCompanion.WorkshopBatchPolicy;

internal static class WorkshopCarry1095Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Big Split inventory · "+why);
            checks++;
        }
        void Reject(Action action,string why)
        {
            try{action();}catch(InvalidOperationException){checks++;return;}
            throw new InvalidOperationException("Accepted "+why);
        }
        const uint ore=101,bar=102,oil=103,plate=104;
        static ChestStack Slot(int slot,uint id,int qty,bool high=false)=>new(10000,slot,id,qty,high,id==0?0:999);
        static ChestStack Bag(uint id,int qty,bool high=false)=>new(0,high?1:0,id,qty,high,999);
        Dictionary<ulong,ChestStack[]> stock=new(){
            [21]=[Slot(0,ore,994),Slot(1,0,0)],
            [22]=[Slot(0,ore,991),Slot(1,0,0)]};
        RetainerAssignment[] assignments=[new(21,[40],[]),new(22,[],[ore])];
        var plan=Policy.Project(stock,new(){[ore]=1009},new(){[ore]=7},_=>999,_=>40,assignments,[]);
        Check(plan.Assigned && plan.Normal[ore]==1007 && plan.High.Count==0,"only assigned capacity and no double booking");
        Check(stock[22][0].Quantity==991 && stock[22][1].Item==0,"preview is read-only");
        var other=Policy.Project(stock,new(){[ore]=1009},new(){[ore]=7},_=>999,_=>40,null,[]);
        Check(other.Assigned && other.Normal[ore]==1009 && other.High[ore]==7,"unrestricted homes when assignments are off");
        var mixed=Policy.Project(stock,new(){[ore]=7,[oil]=12},[],_=>999,_=>41,assignments,[]);
        Check(!mixed.Assigned && !mixed.Normal.ContainsKey(oil),"missing assignment is distinct from capacity");
        Check(!Policy.Project(stock,new(){[ore]=1},[],_=>999,_=>40,[],[]).Assigned,"no fallback to all retainers");
        var crystals=Policy.Project(stock,new(){[2]=30},[],_=>999,_=>0,null,[]);
        Check(crystals.Normal.Count==0,"ordinary slots cannot receive crystals");
        stock[21]=[..stock[21],new ChestStack(12001,0,2,9990,false,9999)];
        stock[22]=[..stock[22],new ChestStack(12001,0,2,0,false,9999)];
        var crystalHome=Policy.Project(stock,new(){[2]=30},[],_=>999,_=>40,assignments,[]);
        Check(crystalHome.Normal[2]==9,"assigned crystal space");
        Check(Policy.KeepFree(0,new WorkshopSpace(4,4,""){MissingSlots=2},1)==3,"reserve a purchase and craft without charging the same raw twice");
        Check(Policy.KeepFree(2,null,3)==6,"reserve, finished part and purchases");
        var targets=Batch.Prepare([new(ore,"Ore",1,50),new(2,"Crystal",1,50)],0,[],[],[],new Dictionary<uint,RetrievalRecipe[]>(),true);
        var request=Policy.Next(targets,Enumerable.Range(0,4).Select(i=>new ChestStack(0,i,0,0,false,0)).ToArray(),
            new Dictionary<uint,int>(),_=>999,3,_=>true,crystalLimits:crystalHome.Normal);
        Check(request!=null && request.Materials.Plan.Missing.Sum(x=>x.Quantity)==59,"keep ordinary material in bags and cap crystals at assigned room");
        var full=Enumerable.Range(0,10).ToDictionary(i=>(ulong)(100+i),i=>
            Enumerable.Range(0,175).Select(j=>new ChestStack((uint)(10000+j/25),j%25,bar,999,false,999)).ToArray());
        var blocked=Policy.Project(full,new(){[ore]=520},[],_=>999,_=>40,null,[]);
        Check(blocked.Assigned && blocked.Normal.Count==0,"all ten retainers full");
        Check(blocked.CanKeepWhole && !mixed.CanKeepWhole,"only capacity may skip the bell");
        // One assigned owner has no empty slots but can merge the last
        // matching NQ units. A different owner's free space is ineligible.
        full[101][0]=Slot(0,ore,994);
        full[101][1]=Slot(1,ore,993);
        full[101][2]=Slot(2,ore,970,true);
        full[100][0]=Slot(0,0,0);
        RetainerAssignment[] own=[new(101,[],[ore])];
        var partial=Policy.Project(full,new(){[ore]=20},[],_=>999,_=>40,own,[]);
        Check(!partial.CanKeepWhole && partial.Normal[ore]==11,"fill two partial stacks before carrying nine");
        full[0]=[Bag(ore,20)];
        var rules=StorageAssignments.Apply([new StorageRoute(0,StorageAutoRouting.AllRetainers,[],[ore],
            Quality:RetrievalQuality.NqOnly,Amounts:new(){{ore,20}})],own,full,_=>40);
        var route=StorageRouting.Build(new("Workshop",42,rules),full,_=>40,true,true);
        Check(route.Remaining==9 && route.Moves.Length==2 && route.Moves.All(m=>m.Retainer==101 &&
            m.Move.Destination.Item==ore && !m.Move.Destination.Hq) && route.Moves.Sum(m=>m.Move.Quantity)==11,
            "Organizer agrees with projected overflow");
        var delivered=new Dictionary<uint,int>{{ore,11}};
        var load=new WorkshopSplitDeposit([new(ore,20,0)],new(){[ore]=20},[]);
        Check(Policy.CapacityRemainder(load.Normal,delivered,route.Remaining,0) &&
            load.Limit(delivered,load.High).Matches([Bag(ore,9)],2),"nine carried units never counted as deposited");
        var both=StorageAssignments.Apply([new StorageRoute(0,StorageAutoRouting.AllRetainers,[],[ore])],
            [new(100,[40],[]),new(101,[40],[])],full,_=>40);
        full[0]=[Bag(ore,4)];
        var merged=StorageRouting.Build(new("Workshop",42,both),full,_=>40,true,true);
        Check(merged.Moves is [{Retainer:101,Move.Quantity:4}] && merged.Moves[0].Move.Destination.Item==ore,
            "another assigned retainer's partial stack beats the first empty slot");
        full.Remove(0);
        full[101][0]=Slot(0,bar,999);
        full[101][1]=Slot(1,bar,999);
        full[101][2]=Slot(2,bar,999);
        for(int i=0;i<32;i++)full[(ulong)(100+i%2)][i/2]=Slot(i/2,0,0);
        var tight=Policy.Project(full,new(){[ore]=999*20,[oil]=999*13},[],_=>999,_=>40,null,[]);
        Check(tight.Normal.Values.Sum()==999*32,"32 free slots shared across 33 stacks");
        foreach(int vacancies in new[]{0,1,2,3})
        foreach(int space in new[]{0,1,8,998})
        foreach(int amount in new[]{1,7,999,1000,2998})
        {
            var tab=new[]{Slot(0,ore,999-space)}.Concat(Enumerable.Range(1,vacancies).Select(i=>Slot(i,0,0))).ToArray();
            var fit=Policy.Project(new Dictionary<ulong,ChestStack[]>{{21,tab}},new(){[ore]=amount},new(){[ore]=1002},_=>999,_=>40,null,[]);
            int normal=Math.Min(amount,space+vacancies*999);
            int used=(Math.Max(0,normal-space)+998)/999;
            Check(fit.Normal.GetValueOrDefault(ore)==normal && fit.High.GetValueOrDefault(ore)==Math.Min(1002,(vacancies-used)*999),
                "partial stacks and both qualities compete for each vacancy once");
        }
        var gained=new WorkshopSplitDeposit([new(ore,40,10)],new(){[ore]=25},new(){[ore]=8});
        Dictionary<uint,int> receipts=new(){[ore]=9};
        var retained=gained.Limit(receipts,new Dictionary<uint,int>());
        receipts.Clear();
        Check(retained.Units==9 && gained.Units==33,"freeze actual receipts");
        Check(retained.Matches([Bag(ore,31),Bag(ore,10,true)],2),"retained quantities reconcile");
        Check(!retained.Matches([Bag(ore,32),Bag(ore,9,true)],2),"quality changes rejected");
        Check(gained.Limit(new Dictionary<uint,int>(),new Dictionary<uint,int>()).Matches([Bag(ore,40),Bag(ore,10,true)],2),"entire gain remains in bags");
        Reject(()=>gained.Limit(new Dictionary<uint,int>{{ore,26}},gained.High),"over-credit");
        Reject(()=>gained.Limit(new Dictionary<uint,int>{{oil,1}},gained.High),"other item");
        var exact=new Dictionary<uint,int>{{ore,9}};
        Check(Policy.CapacityRemainder(gained.Normal,exact,16,0),"exact partial finish");
        Check(!Policy.CapacityRemainder(gained.Normal,exact,15,0),"missing unit");
        Check(!Policy.CapacityRemainder(gained.Normal,exact,16,1),"unassigned");
        Check(!Policy.CapacityRemainder(gained.Normal,new Dictionary<uint,int>{{oil,9}},16,0),"wrong receipt");
        Check(!Policy.CapacityRemainder(new Dictionary<uint,int>{{2,8}},new Dictionary<uint,int>(),8,0),"crystal capacity");
        var q=new WorkshopQueueSave{Character=42,Items=[new RetrievalEntry(21794,"Hull",1){WorkshopGroup="A"}]};
        var saved=WorkshopBatchCheckpoint.Capture(q,10,22,0,1,0,2,"Review",q.Items);
        saved.SplitPreparation=saved.SplitReturning=saved.SplitRun=true;
        saved.MaterialFloors=[new(bar,1,1)];
        saved.Outputs=[new(bar,"Bar",8)];
        saved.SplitReturnStock=[new(bar,5,3)];
        var none=new Dictionary<uint,int>();
        var allowed=new HashSet<uint>();
        ChestStack[] received=[Bag(bar,5),Bag(bar,3,true)];
        Check(Return.OutputsAccounted(saved,received,none,allowed,6),"outputs held, zero deposits");
        Check(!Return.OutputsStored(saved.MaterialFloors,saved.Outputs,received,none),"held is not a receipt");
        Check(!Return.OutputsAccounted(saved,received,none,new HashSet<uint>{bar},6),"excluded output");
        Check(!Return.OutputsAccounted(saved,received,none,allowed,5),"wrong remainder");
        Check(!Return.OutputsAccounted(saved,[received[0] with{CanDeposit=false},received[1]],none,allowed,6),"protected output");
        Reject(()=>Return.OutputsAccounted(saved,[Bag(bar,4),Bag(bar,4,true)],none,allowed,6),"NQ and HQ swap");
        saved.SplitDeposited=[new(bar,2,0)];
        ChestStack[] after=[Bag(bar,3),Bag(bar,3,true)];
        Check(Return.OutputsAccounted(saved,after,new Dictionary<uint,int>{{bar,2}},allowed,4),"confirmed two, carry four");
        Check(!Return.OutputsAccounted(saved,after,none,allowed,4),"partial transfer missing receipt");
        Reject(()=>Return.OutputsAccounted(saved,received,none,allowed,6),"stale bag state after transfer");
        Check(q.Completed==0 && q.PendingDeposit==0,"carried materials never complete a project");

        var window=new WorkshopWindow(q.Items,[WorkshopChapter.Registration]);
        Dictionary<uint,RetrievalRecipe[]> tree=new(){
            [bar]=[new(51,bar,1,[new(ore,"Ore",2)],"Smith")],
            [plate]=[new(52,plate,1,[new(bar,"Bar",2),new(oil,"Oil",1)],"Smith")]};
        WorkshopAmounts Need(Dictionary<uint,int> held)=>Batch.Prepare([new(plate,"Plate",1,2)],0,held,[],[],tree,true);
        WorkshopArtisanBatch Next(Dictionary<uint,int> held,WorkshopSpace space)=>
            WorkshopSplitPolicy.Fit(window,Need(held),tree,held,_=>space,suppliedOnly:true);
        var room=new WorkshopSpace(5,5,"");
        var ready=Next(new(){[ore]=8},room);
        Check(Policy.ReadyPrefix(ready,6,long.MaxValue) && ready.Materials.Plan.Steps is [{ItemId:bar,Crafts:4}],"craft supplied prefix while waiting for oil");
        Check(!Policy.ReadyPrefix(ready,6,6),"no repeat with unchanged recipe count");
        Check(!Policy.ReadyPrefix(Next([],room),6,long.MaxValue),"one-craft fallback still missing materials");
        Check(!Policy.ReadyPrefix(Next(new(){[ore]=8},new(5,4,"")),6,long.MaxValue),"reserve does not fit");
        Check(!Policy.ReadyPrefix(Next(new(){[ore]=8},new(5,5,"crystals")),6,long.MaxValue),"crystal shortage");
        var next=Next(new(){[bar]=4,[oil]=2},room);
        Check(Policy.ReadyPrefix(next,2,6) && next.Materials.Plan.Steps is [{ItemId:plate,Crafts:2}] &&
            next.Materials.Plan.Withdraw.Length==0,"held bars credited once after purchases arrive");
        Console.WriteLine($"PASS Big Split inventory · {checks} checks");
    }
}
