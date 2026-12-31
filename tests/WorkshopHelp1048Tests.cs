using EquinoxCompanion;
using System.Runtime.CompilerServices;

internal static class WorkshopHelp1048Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Shared workshop · "+reason);
            checks++;
        }
        void Reject(Action action,string reason)
        {
            try{action();}
            catch(InvalidOperationException){checks++;return;}
            throw new InvalidOperationException("Shared workshop accepted "+reason);
        }

        const uint coke=5530,ore=5119,potash=5501;
        const ulong leon=1,gideon=2,other=3;
        var now=DateTimeOffset.UnixEpoch.AddDays(21);
        var id=Guid.NewGuid();
        RetrievalEntry Part(uint item,string name,int quantity)=>new(item,name,quantity){Purpose=WorkshopPurpose.Registration};
        var queue=new WorkshopQueueSave{Character=leon,World=410,Name="Main",MaterialBufferPercent=1,
            Items=[Part(21794,"Shark hull",31),Part(21795,"Shark stern",31),Part(21792,"Shark bow",31),
                Part(21797,"Unkiu bridge",20),Part(21793,"Shark bridge",11)]};
        // The 31-registration plan included 11 Shark and 20 Unkiu bridges.
        // These are the combined ingredient demands before the shopping buffer.
        var bags=new Dictionary<uint,int>();
        var storage=new Dictionary<uint,int>{{coke,3110},{ore,1780},{potash,1170}};
        var preparation=CraftingPreparation.Build(
            [new(coke,"Coke",12987),new(ore,"Peacock Ore",5859),new(potash,"Potash",1593)],
            new Dictionary<uint,RetrievalRecipe[]>(),bags,storage,true);
        var amounts=new WorkshopAmounts(preparation,[],[],[],[],[]);
        var plan=new WorkshopHelpPlan{Id=id,Person="Sir",Owner=leon,OwnerName="Leonis Verelle",Queue=queue.Name,
            Projects=queue.Items.Sum(r=>r.Quantity),Signature=WorkshopHelpPlan.Key(queue),At=now,
            Rows=WorkshopHelpPlan.Needs(amounts,queue.MaterialBufferPercent,bags)};
        plan.Check("Sir",id,now);
        Check(plan.Projects==124 && plan.Rows.Length==3 && plan.Remaining(coke)==10007 &&
            plan.Remaining(ore)==4138 && plan.Remaining(potash)==439,"1% of gross demand rounded once per material");
        Check(plan.Rows.Sum(r=>r.Missing*VentureMaterialPolicy.UnitSeals(r.Item))==2916800 &&
            preparation.Missing.Sum(r=>r.Quantity)==14379,"shopping reserve leaves the crafting list unchanged");
        Check(plan.Rows.All(r=>r.Bags==0 && r.Stored==storage[r.Item]),"saved stock stays on the main character");
        queue.Completed=1;
        Check(WorkshopHelpPlan.Key(queue)!=plan.Signature,"completion invalidates the original queue");
        queue.Completed=0;
        queue.MaterialBufferPercent=5;
        Check(WorkshopHelpPlan.Key(queue)!=plan.Signature,"changed material buffer");
        queue.MaterialBufferPercent=1;
        queue.Items[0]=queue.Items[0] with{Quantity=30};
        Check(WorkshopHelpPlan.Key(queue)!=plan.Signature,"changed ingredient demand under the same queue name");

        var quality=amounts with{MissingHq=new(){{potash,423},{ore,79}}};
        var normal=WorkshopHelpPlan.Needs(quality,0,bags);
        Check(normal.All(r=>r.Item!=potash) && normal.Single(r=>r.Item==ore).Missing==4000,
            "NQ offers exclude HQ-only shortages and preserve the normal part of mixed rows");

        WorkshopHelper Snapshot(int second,int count)=>new("Gideon",now.AddSeconds(second),
            new(){{potash,count},{coke,10},{21072,200}});
        Check(plan.Observe(leon,Snapshot(1,30))==plan && plan.Observe(0,Snapshot(1,30))==plan,
            "owner bags are already deducted, and an unknown helper cannot contribute");
        var observed=plan.Observe(gideon,Snapshot(1,100));
        Check(observed.Remaining(potash)==339 && observed.Remaining(coke)==9997 &&
            !observed.Helpers[gideon].Bags.ContainsKey(21072) && plan.Remaining(potash)==439,
            "only matching bag items count and earlier snapshots remain intact");
        var reward=observed.Observe(gideon,Snapshot(2,125));
        Check(reward.Remaining(potash)==314 && reward.Observe(gideon,Snapshot(3,125)).Remaining(potash)==314 &&
            reward.Observe(gideon,Snapshot(1,70))==reward && reward.Observe(gideon,Snapshot(4,-1))==reward,
            "retainer rewards replace previous counts without duplication or stale overwrites");
        var moved=reward.Observe(gideon,Snapshot(5,25));
        Check(moved.Remaining(potash)==414 && moved.Observe(other,Snapshot(6,500)).Remaining(potash)==0,
            "bag decreases replace the recorded stock and surplus is clamped");
        var delivered=moved with{Rows=moved.Rows.Select(r=>r.Item!=potash?r:r with{Bags=100,Missing=339}).ToArray()};
        Check(delivered.Remaining(potash)==314 && delivered.Remaining(0)==0,
            "a transfer to the owner does not count both the old bag and the new bag");

        var quote=new VentureMaterialQuote(potash,"Potash",200,200,125){Plan=id};
        var held=reward.Claim(gideon,quote);
        Check(held.Remaining(potash)==114 && held.Pending.Count==1 && reward.Pending.Count==0,
            "the first client reserves its exchange immediately");
        Reject(()=>held.Claim(other,quote with{Before=0}),"another client buying the same shortage");
        Reject(()=>held.Claim(gideon,quote with{Amount=1}),"another exchange with a pending receipt");
        Reject(()=>reward.Claim(gideon,quote with{Before=100}),"a quote based on a helper's previous bag count");
        Reject(()=>reward.Claim(other,quote),"a new helper using someone else's bag count");
        Reject(()=>reward.Claim(gideon,quote with{Price=1}),"a different seal price");
        Reject(()=>reward.Claim(gideon,quote with{Plan=Guid.NewGuid()}),"a quote for a replaced queue");
        Reject(()=>reward.Claim(gideon,quote with{Item=21072}),"a Venture token as workshop material");
        Reject(()=>reward.Claim(gideon,quote with{Amount=0}),"a zero-quantity exchange");
        Check(held.Claim(other,quote with{Before=0,Amount=114}).Remaining(potash)==0,
            "other helpers may reserve the remaining quantity only");
        Check(held.Observe(gideon,Snapshot(7,325))==held &&
            held.Received(other,quote,now.AddSeconds(8),"Other")==held &&
            held.Received(gideon,quote with{Amount=199},now.AddSeconds(8),"Gideon")==held,
            "a bag poll, wrong helper or mismatched receipt cannot release a hold");
        Check(VentureMaterialPolicy.MatchReceipt(quote,41000,1000,325) &&
            !VentureMaterialPolicy.MatchReceipt(quote,41000,1000,324) &&
            !VentureMaterialPolicy.MatchReceipt(quote,41000,1001,325),"both the seal and inventory change must match");
        var receipt=held.Received(gideon,quote,now.AddSeconds(8),"Gideon");
        var sameTick=held.Received(gideon,quote,reward.Helpers[gideon].At,"Gideon");
        Check(sameTick.Pending.Count==0 && sameTick.Helpers[gideon].At>reward.Helpers[gideon].At &&
            sameTick.Helpers[gideon].Bags[potash]==325 && sameTick.Remaining(potash)==114,
            "an immediate receipt is newer than the same-tick bag poll");
        Check(receipt.Pending.Count==0 && receipt.Helpers[gideon].Bags[potash]==325 &&
            receipt.Remaining(potash)==114 && receipt.Remaining(coke)==9997 &&
            receipt.Received(gideon,quote,now.AddSeconds(9),"Gideon")==receipt,
            "a verified receipt replaces a hold once and preserves other materials");
        var reviewed=held.Observe(gideon,Snapshot(10,125),reviewed:true);
        Check(reviewed.Pending.Count==0 && reviewed.Remaining(potash)==314,
            "a checked cancellation releases only the outstanding quantity");
        var ownerQuote=quote with{Before=0,Amount=114};
        var owner=receipt.Claim(leon,ownerQuote).Received(leon,ownerQuote,now.AddSeconds(11),"Leonis");
        Check(owner.Remaining(potash)==0 && owner.Rows.Single(r=>r.Item==potash) is {Bags:114,Missing:325} &&
            !owner.Helpers.ContainsKey(leon) && owner.Pending.Count==0,"the owner's receipt updates the original shortage once");

        Reject(()=>plan.Check("Goddess",id,now),"another person's plan");
        Reject(()=>plan.Check("Sir",Guid.NewGuid(),now),"a different plan");
        Reject(()=>plan.Check("Sir",id,now.AddDays(7).AddSeconds(1)),"expired stock");
        Reject(()=>plan.Check("Sir",id,now.AddMinutes(-6)),"a future observation");
        Reject(()=>(plan with{Projects=0}).Check("Sir",id,now),"a completed queue");
        Reject(()=>(plan with{Issue="Refresh storage"}).Check("Sir",id,now),"an unresolved inventory refresh");
        Check(plan.Fresh(now.AddDays(7)) && reward.At==plan.At,"helper visits never renew the owner's snapshot");
        var dir=Directory.CreateTempSubdirectory("equinox-shared-workshop-");
        try
        {
            var path=Path.Combine(dir.FullName,"plan.json");
            WorkshopHelpFile.Update<WorkshopHelpPlan>(path,_=>reward);
            WorkshopHelpFile.Update<WorkshopHelpPlan>(path,p=>p!.Claim(gideon,quote));
            Reject(()=>WorkshopHelpFile.Update<WorkshopHelpPlan>(path,p=>p!.Claim(other,quote with{Before=0})),
                "simultaneous client purchasing the same 200");
            WorkshopHelpFile.Update<WorkshopHelpPlan>(path,p=>p!.Received(gideon,quote,now.AddSeconds(12),"Gideon"));
            var loaded=WorkshopHelpFile.Read<WorkshopHelpPlan>(path)!;
            Check(loaded.Pending.Count==0 && loaded.Owner==leon && loaded.Helpers[gideon].Bags[potash]==325 &&
                loaded.Remaining(potash)==114,"another character can reopen the verified plan after reload");
            var returned=loaded.Observe(gideon,Snapshot(14,0)) with{
                Rows=loaded.Rows.Select(r=>r.Item!=potash?r:r with{Bags=325,Missing=114}).ToArray()};
            Check(returned.Remaining(potash)==114,"delivery to main does not credit the same 325 twice");
        }
        finally{dir.Delete(true);}
        Console.WriteLine($"Workshop help 1048 · {checks} checks passed");
    }
}
