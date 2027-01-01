using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;
using Orders=EquinoxCompanion.WorkshopPurchaseOrders;

internal static class WorkshopPurchaseOrdersTests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Workshop GC priority · "+label);
            checks++;
        }
        void Reject(Action test,string label)
        {
            try{test();}catch(InvalidOperationException){checks++;return;}
            throw new InvalidOperationException("Workshop GC accepted "+label);
        }

        const uint coke=5530,ore=5119,potash=5501,bar=30000;
        const ulong owner=11,helper=12,other=13;
        RetrievalEntry[] parts=[
            new(21221,"Hull",1){WorkshopGroup="Kits 1–10"},
            new(21221,"Hull",1){WorkshopGroup="Kits 11–20"},
            new(21222,"Bow",1){WorkshopGroup="FC 1"}];
        WorkshopSupply[][] supplies=[
            [new(bar,"Ingot",1,1),new(potash,"Potash",3,1)],
            [new(bar,"Ingot",1,1),new(coke,"Coke",4,1),new(potash,"Potash",4,1)],
            [new(bar,"Ingot",1,1),new(coke,"Coke",6,1),new(potash,"Potash",5,1)]];
        Dictionary<uint,RetrievalRecipe[]> recipes=new(){[bar]=[new(111,bar,2,[new(ore,"Ore",3)],"BSM")]};
        Orders Build(RetrievalEntry[] rows,WorkshopSupply[][] projects,int buffer=0,int quality=0)=>
            Orders.Build(rows,projects,quality,buffer,new(){[potash]=2},[],[new(coke,1,false,true)],recipes);
        var queue=new WorkshopQueueSave{Character=owner,Name="Kits",Items=parts};
        string signature=WorkshopHelpPlan.Key(queue);
        queue.SplitThroughGroup="Kits 11–20";
        Check(WorkshopHelpPlan.Key(queue)!=signature,"end group invalidates old shared offers");
        int count=Orders.Count(parts,queue.SplitThroughGroup);
        var selected=Build(parts,supplies[..count]);
        Check(count==2 && selected.Orders.All(o=>o.Group<=2),"limit purchases to the chosen range");
        Reject(()=>Orders.Count(parts,"Old label"),"stale selection");
        queue.SplitThroughGroup="";
        Check(Orders.Count(parts,"")==3,"legacy full queue");
        var reshaped=new WorkshopQueueSave{Character=owner,Name="Kits",Items=[parts[0],parts[0],parts[2]]};
        Check(WorkshopHelpPlan.Key(reshaped)!=signature,"regrouping invalidates previous offers");

        var all=Build(parts,supplies);
        Check(all.Orders.SequenceEqual(new WorkshopPurchaseOrder[]{
            new(1,ore,3),new(1,potash,1),new(2,coke,3),new(2,potash,4),
            new(3,coke,6),new(3,ore,3),new(3,potash,5)}),
            "batch order before item priority, one stock allocation and shared recipe yield");
        Check(all.Rows.Single(r=>r.Item==ore).Missing==6 &&
            all.Rows.Single(r=>r.Item==potash).Missing==10,"combined totals still match the full plan");
        var buffered=Build(parts,supplies,5);
        Check(buffered.Orders.Where(o=>o.Item==potash).Sum(o=>o.Units)==11 &&
            buffered.Orders.Where(o=>o.Item==ore).Sum(o=>o.Units)==7,"round the reserve once");
        var normal=Build(parts.Select(p=>p with{WorkshopGroup=""}).ToArray(),supplies);
        Check(normal.Orders.Length==0 && normal.Rows.SequenceEqual(all.Rows),"unsplit planner unchanged");
        var unsplit=normal.Rows.ToDictionary(r=>r.Item,r=>r.Missing);
        Check(Orders.Offers(unsplit,[]).First()==new WorkshopPurchaseOrder(0,coke,9),"usual stock item order");
        Check(!Orders.Offers(unsplit,[],true).Any(),"automatic split trips cannot spend on stock");
        Check(Build(parts,supplies,0,2).Orders.All(o=>o.Item!=potash && o.Item!=coke),
            "exclude HQ-only direct sets");

        var now=DateTimeOffset.UnixEpoch;
        var plan=new WorkshopHelpPlan{Owner=owner,Person="Main",Id=Guid.NewGuid(),Signature=signature,
            Projects=3,Rows=all.Rows,Orders=all.Orders,At=now};
        var restored=JsonSerializer.Deserialize<WorkshopHelpPlan>(JsonSerializer.Serialize(plan))!;
        Check(restored.ValidOrders() && restored.Orders.SequenceEqual(plan.Orders),"persist order on the helper client");
        Check(!(plan with{Orders=[new(1,coke,10)]}).ValidOrders(),"reject inconsistent shared totals");
        var observed=restored.Observe(helper,new("Alt",now,new(){{ore,3}}));
        WorkshopPurchaseOrder[] Offers(WorkshopHelpPlan p,bool current=false)=>
            Orders.Offers(p.SealNeeds(),p.Orders,current).ToArray();
        Check(Offers(observed,true).SequenceEqual(new WorkshopPurchaseOrder[]{new(1,potash,1)}),
            "helpers cover the first ore order only");
        var later=new VentureMaterialQuote(coke,"Coke",200,3,0){Plan=plan.Id,Order=2};
        Reject(()=>observed.Claim(other,later),"later group ahead of eligible first group");
        Check(observed.Claim(other,later with{Ineligible=VentureMaterialPolicy.MaterialBit(potash)})
            .Pending[other].Amount==3,"unavailable earlier material does not block eligible items");
        var first=new VentureMaterialQuote(potash,"Potash",200,1,0){Plan=plan.Id,Order=1};
        var reserved=(plan with{Rows=buffered.Rows,Orders=buffered.Orders})
            .Observe(helper,new("Helper",now,new(){{ore,3}}));
        Check(Offers(reserved).First()==new WorkshopPurchaseOrder(1,ore,1){Optional=1} &&
            Offers(reserved,true).Single()==new WorkshopPurchaseOrder(1,potash,1),
            "workshop-only trip ignores reserve after new helper quantities");
        var trip=first with{CurrentOnly=true,Before=2};
        Reject(()=>reserved.Claim(owner,trip with{Amount=2}),"optional buffer charged on dedicated trip");
        var transferred=reserved.Observe(helper,new("Helper",now.AddSeconds(1),new(){{ore,3},{potash,1}}));
        Reject(()=>transferred.Claim(owner,trip),"another helper covered the last required unit during travel");
        Check(reserved.Claim(owner,trip).Pending[owner].Amount==1,"owner may pay for exactly one remaining unit");
        Reject(()=>observed.Claim(other,first with{Amount=2}),"spending later quantities in this group");
        var claimed=observed.Claim(other,first);
        Check(!Offers(claimed,true).Any() && Offers(claimed).First()==new WorkshopPurchaseOrder(2,coke,3),
            "dedicated trip stops at group one, standard visit continues");
        Reject(()=>claimed.Claim(helper,first),"second client confirming a stale first-group quote");
        var receipt=claimed.Received(other,first,now.AddSeconds(1),"Helper");
        Check(Offers(receipt).SequenceEqual(Offers(claimed)) && receipt.Remaining(potash)==9,
            "helper receipt replaces the hold exactly once");
        var main=receipt.Claim(owner,later).Received(owner,later,now.AddSeconds(2),"Main");
        Check(main.ValidOrders() && main.Remaining(coke)==6 && Offers(main)[0]==new WorkshopPurchaseOrder(2,potash,4),
            "owner receipt consumes the earliest matching order");
        var moved=main.Observe(helper,new("Alt",now.AddSeconds(3),[]));
        Check(Offers(moved,true).First()==new WorkshopPurchaseOrder(1,ore,3),"helper stock loss restores early priority");
        Check(Offers(main,true).Length==0 && Offers(main).Single(o=>o.Item==ore).Group==3,
            "late ore never leaks into a current-group trip");
        Console.WriteLine($"PASS Workshop GC order · {checks} checks");
    }
}
