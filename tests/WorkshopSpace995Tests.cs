using System.Runtime.CompilerServices;
using EquinoxCompanion;
using P=EquinoxCompanion.WorkshopBatchPolicy;

internal static class WorkshopSpace995Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label){
            if(!ok)throw new InvalidOperationException("Workshop space · "+label);
            checks++;
        }
        bool Counts(WorkshopSpace s,int withdraw,int missing,int craft,int finished,int reserve)=>
            (s.WithdrawSlots,s.MissingSlots,s.CraftSlots,s.FinishedSlots,s.ReserveSlots)==
            (withdraw,missing,craft,finished,reserve) && s.Slots==withdraw+missing+craft+finished+reserve;
        ChestStack[] Empty(int n)=>Enumerable.Range(0,n).Select(i=>new ChestStack(0,i,0,0,false,0)).ToArray();
        var recipes=new Dictionary<uint,RetrievalRecipe[]>{
            [201]=[new(101,201,2,[new(200,"Ore",3),new(2,"Shard",1)],"BSM")],
            [202]=[new(102,202,1,[new(201,"Ingot",2),new(203,"Flux",1)],"BSM")],
            [204]=[new(104,204,1,[new(200,"Ore",20)],"BSM")]
        };
        WorkshopBulkStock[] stock=[new(200,3,false,false)];
        var plate=P.Prepare([new(202,"Plate",1,1)],0,[],[],stock,recipes,true);
        WorkshopSpace Cost(int free)=>P.Space(plate,Empty(free),stock,_=>999,1,2);
        Check(Counts(Cost(8),1,1,3,1,2) && Cost(8).Fits,"ore, missing flux, both ingot qualities, plate and buffer");
        Check(Cost(4).WithdrawSlots<=Cost(4).Free && !Cost(4).Fits,"withdrawal fits but crafting does not");
        Check(Cost(0).Free==0 && !Cost(0).Fits && !Cost(7).Fits,"full bags and one slot short");

        WorkshopSpace Split(int normal){
            WorkshopBulkStock[] split=[new(200,normal,false,false),new(200,3-normal,true,true)];
            var materials=P.Prepare([new(204,"Block",1,1)],0,new(){{200,17}},new(){{200,9}},split,recipes,true);
            return P.Space(materials,[..Empty(2),new(0,2,200,8,false,10),new(0,3,200,9,true,10)],split,_=>10,1,0);
        }
        Check(Counts(Split(2),0,0,1,1,0) && Split(2).Fits,"two NQ and one HQ fill partial stacks exactly");
        Check(Counts(Split(1),1,0,1,1,0) && !Split(1).Fits,"spare NQ room cannot hold a second HQ ingredient");
        var shared=P.Prepare([new(200,"Ore",2,1),new(201,"Ingot",2,1)],0,[],[],stock,recipes,true);
        Check(Counts(P.Space(shared,Empty(4),stock,_=>5,1,0),1,0,2,1,0),
            "turn-ins, ingredient withdrawals and missing ore share one stack");

        var hq=P.Prepare([new(203,"Flux",3,1),new(201,"Ingot",2,1)],2,new(){{203,1},{200,1}},new(){{203,1}},[],recipes,true);
        var room=P.Space(hq,[..Empty(3),new(0,3,203,1,true,3),new(0,4,200,1,false,3)],[],_=>3,1,0);
        Check(Counts(room,0,0,2,1,0) && room.Fits,"missing HQ turn-ins and NQ raw ingredients use matching stacks");
        var mixed=P.Prepare([new(200,"Ore",2,1),new(201,"Ingot",2,1)],2,[],[],[],recipes,true);
        Check(Counts(P.Space(mixed,Empty(5),[],_=>5,1,0),0,2,2,1,0),
            "two missing HQ turn-ins and three missing NQ ingredients of the same item need separate stacks");
        WorkshopSpace Shards(int extra)=>P.Space(P.Prepare([new(2,"Shard",101,99),new(2,"Shard",1,extra)],
            0,[],[],[],recipes,true),Empty(1),[],_=>999,1,0);
        Check(Counts(Shards(0),0,0,0,1,0) && Shards(0).Fits && Shards(1).Crystal.Length>0 && !Shards(1).Fits,
            "crystals use no bag slots and stop at 9,999");

        var window=new WorkshopWindow(Enumerable.Repeat(new RetrievalEntry(300,"Part",1),5).ToArray(),
            Enumerable.Repeat(WorkshopChapter.Originals,5).ToArray());
        WorkshopBulkStock[] supply=[new(205,5,false,true)];
        var fit=P.Fit(window,5,n=>P.Prepare([new(205,"Beam",1,n)],0,[],[],supply,recipes,true),
            (a,n)=>P.Space(a,Empty(7),supply,_=>1,n,1));
        Check(fit.Count==3 && fit.Space.Fits && Counts(fit.Space,3,0,0,3,1),"largest exact batch includes every finished part");
        var queue=new WorkshopQueueSave{Character=42,Items=[new(300,"Part",5)]};
        var next=new WorkshopWindow(window.Remaining[3..],window.Stages[3..]);
        var advance=new WorkshopBatchAdvance(queue,fit,410,0);
        bool CanAdvance()=>advance.Matches(queue,42,410,0,true,next);
        Check(!CanAdvance(),"never withdraw while old batch is unfinished");
        queue.Completed=2;
        queue.PendingCollection=300;
        Check(WorkshopPolicy.Collect(queue,true) && !CanAdvance(),"last collection still needs storage");
        queue.DepositInFlight=1;
        queue.PendingDeposit=0;
        Check(!CanAdvance(),"unconfirmed storage receipt");
        queue.DepositInFlight=0;
        Check(CanAdvance(),"verified storage can start one new withdrawal");
        Check(!advance.Matches(queue,42,410,0,false,next) && !advance.Matches(queue,43,410,0,true,next) &&
            !advance.Matches(queue,42,411,0,true,next) && !advance.Matches(queue,42,410,2,true,next) &&
            !advance.Matches(queue,42,410,0,true,window) &&
            !advance.Matches(new(){Character=42,Completed=3},42,410,0,true,next),
            "stop for disabled storage, another owner, world, filter, schedule or selected queue");
        queue.AutoFrames=false;
        Check(!CanAdvance(),"recheck frame permission at batch boundary");
        Console.WriteLine($"PASS Companion 995 · {checks} workshop space checks");
    }
}
