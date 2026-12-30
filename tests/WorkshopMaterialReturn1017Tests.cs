using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;
using P=EquinoxCompanion.WorkshopMaterialReturn;

internal static class WorkshopMaterialReturn1017Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Workshop material return · "+label);
            checks++;
        }
        const uint ore=200,ingot=201,other=202;
        static ChestStack Bag(uint id,int quantity,bool hq=false,int slot=0)=>new(0,slot,id,quantity,hq,999);
        var excluded=new HashSet<uint>();
        var recipes=new Dictionary<uint,RetrievalRecipe[]>{[ingot]=[new(101,ingot,2,[new(ore,"Ore",3)],"BSM")]};
        var plan=WorkshopBatchPolicy.Prepare([new(ingot,"Ingot",5,2)],0,
            new(){{ingot,9},{ore,1}},new(){{ingot,1}},[new(ore,2,false,false)],recipes,true);
        ChestStack[] initial=[Bag(ingot,8),Bag(ingot,1,true,1),Bag(ore,1,false,2),Bag(other,20,false,3)];
        var first=P.Reserve([],initial,plan,false);
        Check(first.Length==2 && first.Contains(new(ingot,8,1)) && first.Contains(new(ore,1,0)),
            "start with bag quantities for only this batch's turn-ins and ingredients");
        Check(P.Amounts(first,initial,false,excluded).Count==0 && P.Amounts(first,initial,true,excluded).Count==0,
            "preexisting items stay in bags");
        var later=P.Reserve(first,[Bag(ingot,10),Bag(ore,3,false,1)],plan,false);
        Check(later.SequenceEqual(first),"withdrawal and crafting do not raise the original floors");
        var extra=WorkshopBatchPolicy.Prepare([new(other,"Plate",3,1)],0,new(){{other,3}},[],[],recipes,true);
        var top=P.Reserve(first,[Bag(other,3)],extra,false);
        Check(top.Length==3 && top.Contains(new(other,3,0)) && top.Contains(new(ore,1,0)),
            "add a new top-up material while retaining earlier ingredients");

        var ready=WorkshopBatchPolicy.Prepare([new(ingot,"Ingot",5,2),new(ingot,"Ingot",2,1)],
            0,new(){{ingot,15}},new(){{ingot,6}},[],recipes,true);
        ChestStack[] held=[Bag(ingot,9),Bag(ingot,6,true,1)];
        var planned=P.Reserve(first,held,ready,true);
        Check(planned.Contains(new(ingot,2,1)) && planned.Contains(new(ore,1,0)),
            "allocate seven NQ and five HQ across different set sizes without reducing ingredient reserves");
        Check(ready.Qualities[(ingot,5)].SequenceEqual(new[]{false,true}) &&
            ready.Qualities[(ingot,2)].SequenceEqual(new[]{false}),"the delivery queues remain intact");
        Check(P.Reserve(planned,held,ready,true).SequenceEqual(planned),"rechecking turn-ins is idempotent");
        Check(P.Reserve([],held,ready,true).Single()==new WorkshopMaterialFloor(ingot,2,1),
            "an older checkpoint can start from verified turn-in quantities");
        Check(P.Reserve([new(ingot,0,0)],held,ready,true).Single()==new WorkshopMaterialFloor(ingot,0,0),
            "newly crafted surplus stays eligible when the original bags were empty");
        var queue=new WorkshopQueueSave{Character=42,World=73,Items=[new(300,"Hull",1)]};
        var checkpoint=WorkshopBatchCheckpoint.Capture(queue,73,12,0,1,0,2,"TurnIn",queue.Items);
        checkpoint.MaterialFloors=planned;
        var restored=JsonSerializer.Deserialize<WorkshopBatchCheckpoint>(JsonSerializer.Serialize(checkpoint))!;
        var saved=restored.MaterialFloors;
        Check(restored.Matches(queue,42,73,12) && saved.SequenceEqual(planned),
            "preserve both quality floors across a workshop checkpoint reload");
        Check(JsonSerializer.Deserialize<WorkshopBatchCheckpoint>("{}")!.MaterialFloors.Length==0,
            "an older checkpoint does not authorize any inferred transfers");

        ChestStack[] left=[Bag(ingot,2),Bag(ingot,3,false,1),Bag(ingot,2,true,2),Bag(other,55,false,3)];
        var nq=P.Amounts(saved,left,false,excluded);
        var hq=P.Amounts(saved,left,true,excluded);
        Check(nq.Count==1 && nq[ingot]==3 && hq.Count==1 && hq[ingot]==1,
            "combine split stacks, keep unrelated stock and return only the surplus of each quality");
        Check(P.Amounts(saved,[Bag(ingot,1)],false,excluded).Count==0,"no transfers below the reserved quantity");
        Check(P.Amounts(saved,[..left,Bag(ingot,1,false,4) with{CanDeposit=false}],false,excluded).Count==0,
            "a protected stack blocks that item and quality");
        Check(P.Amounts(saved,[..left,Bag(ingot,1,true,4) with{CanDeposit=false}],false,excluded)[ingot]==3,
            "protected HQ cannot inflate or block a separate NQ transfer");
        Check(P.Amounts([new(2,0,0),new(26508,0,0),new(other,0,0)],
            [Bag(2,90),Bag(26508,1,false,1),Bag(other,3,false,2)],false,new HashSet<uint>{other}).Count==0,
            "exclude crystals, frames and protected project IDs");
        bool Invalid(WorkshopMaterialFloor[] rows)
        {
            try{P.Amounts(rows,left,false,excluded);return false;}
            catch(InvalidOperationException){return true;}
        }
        Check(Invalid([new(0,0,0)]) && Invalid([new(ore,-1,0)]) && Invalid([new(ore,0,-1)]) &&
            Invalid([new(ore,0,0),new(ore,1,1)]),"reject invalid IDs, negative floors and duplicate entries");

        var request=new Dictionary<uint,int>{{ingot,3},{ore,1}};
        var empty=new Dictionary<uint,int>();
        var partial=new Dictionary<uint,int>{{ingot,2}};
        var remaining=new Dictionary<uint,int>{{ingot,1},{ore,1}};
        Check(P.Confirmed(request,request,empty),"all transfers confirmed");
        Check(P.Confirmed(request,partial,remaining),"a partial transfer must account for every remaining material");
        Check(P.Confirmed(request,empty,request) && !P.Confirmed(request,empty,empty),
            "no moves require matching bag evidence");
        Check(!P.Confirmed(request,partial,new Dictionary<uint,int>{{ingot,1}}) &&
            !P.Confirmed(request,partial,request),"reject missing or stale remaining counts");
        Check(!P.Confirmed(request,new Dictionary<uint,int>{{ingot,4}},new Dictionary<uint,int>{{ingot,-1},{ore,1}}) &&
            !P.Confirmed(request,new Dictionary<uint,int>{{ingot,-1}},new Dictionary<uint,int>{{ingot,4},{ore,1}}),
            "reject negative or excessive transfers even if the totals balance");
        Check(!P.Confirmed(request,new Dictionary<uint,int>{{other,1}},request) &&
            !P.Confirmed(request,request,new Dictionary<uint,int>{{other,1}}),"reject unrelated receipts or bag changes");

        // The next three projects each need a different stack. Four free slots
        // must cover a finished part and two reserved slots before any withdrawal.
        ChestStack[] before=[Bag(ingot,3),Bag(ingot,2,true,1),Bag(ingot,2,false,2),Bag(ingot,1,true,3),
            Bag(other,55,false,4),..Enumerable.Range(5,4).Select(slot=>Bag(0,0,false,slot))];
        var window=new WorkshopWindow([new(301,"Stern",1),new(302,"Bow",1),new(303,"Bridge",1)],
            [WorkshopChapter.Originals,WorkshopChapter.Originals,WorkshopChapter.Originals]);
        WorkshopSupply[] supplies=[new(410,"Bolt",10,1),new(411,"Rivet",10,1),new(412,"Plate",10,1)];
        WorkshopBulkStock[] stock=[new(410,10,false,false),new(411,10,true,false),new(412,10,false,true)];
        WorkshopArtisanBatch Fit(ChestStack[] bags)=>WorkshopBatchPolicy.Fit(window,window.Length,
            count=>WorkshopBatchPolicy.Prepare(supplies.Take(count),0,[],[],stock,recipes,true),
            (materials,_)=>WorkshopBatchPolicy.Space(materials,bags,stock,id=>999,1,restored.Reserve));
        var small=Fit(before);
        Check(small.Count==1 && small.Space.Fits && small.Space.Free==4 && small.Space.ReserveSlots==2,
            "only one next project fits before entrusting leftovers");

        var normal=P.Amounts(saved,before,false,excluded);
        var high=P.Amounts(saved,before,true,excluded);
        var route=new StorageRoutingPlan("Workshop leftovers",42,[
            new(0,StorageAutoRouting.AllRetainers,[],[ingot],Quality:RetrievalQuality.NqOnly,Amounts:normal),
            new(0,StorageAutoRouting.AllRetainers,[],[ingot],Quality:RetrievalQuality.HqOnly,Amounts:high)]);
        var storage=new Dictionary<ulong,ChestStack[]>{{0,before},{77,[
            new(10000,0,ingot,20,false,999),new(10000,1,ingot,10,true,999)]}};
        var deposits=StorageRouting.Build(route,storage,_=>58,bagsOnly:true);
        Check(deposits.Remaining==0 && deposits.Moves.Length==2 &&
            deposits.Moves.All(m=>!m.Withdraw && m.Retainer==77 && m.Move.Source.Hq==m.Move.Destination.Hq),
            "route both qualities to the same retainer in separate stacks");
        var after=before.ToArray();
        foreach(var action in deposits.Moves)
        {
            var move=action.Move;
            var source=move.Source;
            var target=move.Destination;
            after[source.Slot]=Bag(0,0,false,source.Slot);
            var received=target with{Quantity=target.Quantity+move.Quantity};
            Check(ChestTransferPlanner.Confirmed(move,after[source.Slot],received),
                "require a matching bag and retainer receipt for each freed slot");
        }
        bool Verified(bool quality,Dictionary<uint,int> goals)
        {
            var transferred=deposits.Moves.Where(m=>m.Move.Source.Hq==quality).GroupBy(m=>m.Move.Source.Item)
                .ToDictionary(g=>g.Key,g=>g.Sum(m=>m.Move.Quantity));
            return P.Confirmed(goals,transferred,P.Amounts(saved,after,quality,excluded));
        }
        Check(Verified(false,normal) && Verified(true,high) &&
            after[2]==before[2] && after[3]==before[3] && after[4]==before[4],
            "confirm both returns without spending the reserved or unrelated stock");
        var larger=Fit(after);
        Check(larger.Count==3 && larger.Space.Fits && larger.Space.Free==6 &&
            larger.Space.WithdrawSlots==3 && larger.Space.ReserveSlots==2,
            "replanning after the two receipts fits all three projects and preserves the reserve");
        var visits=WorkshopBulkPolicy.Preparation(larger.Materials.Nq,larger.Materials.Hq,true,[],stock,
            chestNearer:false,held:_=>0,out var deferred);
        Check(deferred==0 && visits.Length==2 && !visits[0].Chest && visits[0].RetainerParts.Length==2 &&
            visits[0].RetainerParts.Any(p=>p.Quality==RetrievalQuality.NqOnly && p.Items.Single().ItemId==410) &&
            visits[0].RetainerParts.Any(p=>p.Quality==RetrievalQuality.HqOnly && p.Items.Single().ItemId==411) &&
            visits[1].Chest && visits[1].Items.Single().ItemId==412,
            "withdraw both retainer qualities together at the bell before visiting the chest");
        Console.WriteLine($"PASS Companion 1017 · {checks} workshop material return checks");
    }
}
