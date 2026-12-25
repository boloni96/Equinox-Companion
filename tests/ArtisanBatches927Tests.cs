using EquinoxCompanion;
using System.Runtime.CompilerServices;
using P=EquinoxCompanion.WorkshopBatchPolicy;
using C=EquinoxCompanion.WorkshopChapter;
using U=EquinoxCompanion.WorkshopPurpose;

internal static class ArtisanBatches927Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Workshop batch · "+label);
            checks++;
        }
        uint Item(ushort n)=>100000u+n;
        RetrievalEntry Row(ushort id,int n,U purpose=U.General)=>new(Item(id),"part",n){Purpose=purpose};
        var q=new WorkshopQueueSave{AutoFrames=true,Items=[
            Row(4,9),Row(5,13),Row(11,14),Row(14,10),Row(31,14,U.Upgrade),Row(25,14,U.Upgrade),Row(24,11,U.Upgrade),Row(34,10,U.Upgrade),
            Row(3,12,U.Registration),Row(4,12,U.Registration),Row(1,12,U.Registration),Row(2,4,U.Registration),Row(6,8,U.Registration)]};
        var first=P.Window(q,Item,null);
        Check(first.Current==C.Registration && first.Length==48 && first.Remaining.Length==143 &&
            first.Stages.Count(s=>s==C.Originals)==46 && first.Stages.Count(s=>s==C.Modified)==49 &&
            q.Items[0].ItemId==Item(4) && q.Completed==0,"48 + 46 + 49 without modifying the queue");
        WorkshopPartPlan.Schedule(q,Item);
        q.Completed=13;
        Check(P.Window(q,Item,null).Length==35,"partly completed first stage");
        q.Completed=48;
        var next=P.Window(q,Item,null);
        Check(next.Length==46 && next.Current==C.Originals,"normal parts precede modified");
        q.Completed=94;
        Check(P.Window(q,Item,null).Length==49 && P.Window(q,Item,null).Current==C.Modified,"last stage");
        bool Blocked(WorkshopPhase? phase)
        {
            try{P.Window(q,Item,phase);return false;}catch(InvalidOperationException){return true;}
        }
        Check(Blocked(new(Item(3),0,1,[])),"unrelated active project");
        q.PendingDeposit=Item(2);
        Check(Blocked(null),"unverified deposit");
        var recipes=new Dictionary<uint,RetrievalRecipe[]>{[201]=[new(100,201,2,[new(200,"ore",3),new(2,"shard",1000)],"BSM")]};
        WorkshopAmounts Prepare(int n)=>P.Prepare([new(201,"ingot",2,n)],0,[],[],[],recipes,true);
        ChestStack[] Empty(int free)=>Enumerable.Range(0,free).Select(i=>new ChestStack(0,i,0,0,false,0)).ToArray();
        WorkshopSpace Cost(WorkshopAmounts a,int n)=>P.Space(a,Empty(30),[],_=>999,1,2);
        var batch=P.Fit(first,999,Prepare,Cost);
        Check(batch.Count==9 && batch.Space.Fits && batch.Materials.Plan.Steps.Single().Crafts==9 &&
            !Cost(Prepare(10),10).Fits,"9,999 crystal limit");
        Check(P.Fit(first,4,Prepare,Cost).Count==4,"a recheck never expands a selection");
        var small=P.Fit(first,999,Prepare,(a,n)=>P.Space(a,Empty(3),[],_=>999,1,2));
        Check(!small.Space.Fits && small.Count==1 && small.Space.Slots==6,"one project, raw ore, NQ + HQ, completed copy and buffer");
        var stock=new WorkshopBulkStock[]{new(201,2,true,true),new(200,3,false,false)};
        var planned=P.Prepare([new(201,"ingot",2,4,1)],0,new(){{201,2}},[],stock,recipes,true);
        Check(planned.Plan.Steps.Single().Crafts==1 && planned.Hq.Single().Quantity==2 &&
            planned.Plan.Withdraw.Single(r=>r.ItemId==200).Quantity==3,"already turned in, bags, chest and retainer each counted once");
        Check(P.Space(planned,[..Empty(9),new(0,10,201,990,true,999)],stock,_=>999,1,2).Slots==5,
            "HQ headroom and intermediate stacks");
        var frames=P.Prepare([new(26508,"frame",1,2)],0,[],[],[],recipes,true);
        var mods=new WorkshopArtisanBatch(P.Window(new(){Items=[Row(21,2)]},Item,null),2,frames,new(6,8,""));
        Check(mods.Ready(true) && !mods.Ready(false) && mods.Frames==2 && !(mods with{Window=first}).Ready(true),
            "only automatic modified batches may rely on frame exchanges");
        Check(P.Fit(next,999,_=>frames,(_,n)=>new(n+2,11,"")).Count==9 &&
            P.Fit(next,999,_=>frames,(_,n)=>new(n+2,140,"")).Count==46,"slot break and single-stage ceiling");
        Console.WriteLine($"PASS Companion 927 · {checks} workshop batch groups");
    }
}
