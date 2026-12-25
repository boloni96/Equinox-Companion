using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;
using K=EquinoxCompanion.SubmarineKits;
using W=EquinoxCompanion.WeeklySparePlan;
using Use=EquinoxCompanion.WorkshopPurpose;

internal static class WorkshopAllocation923Tests
{
    private static void Check(bool ok,string name)
    {
        if(!ok)throw new InvalidOperationException("Workshop reservations · "+name);
    }

    private static uint Item(ushort id)=>id switch{
        1=>K.Bow,2=>K.Shark,3=>K.Hull,4=>K.Stern,5=>21796,6=>K.Unkiu,11=>22528,14=>23904,
        24=>24351,25=>24352,31=>24358,34=>24361,_=>0};

    [ModuleInitializer] internal static void Run()
    {
        var recipe=new FrameRecipe(K.Stern,26511,Item(24));
        RetrievalEntry Stern(int n,Use purpose=Use.General)=>new(K.Stern,"Shark stern",n){Purpose=purpose};
        RetrievalEntry modified=new(Item(24),"Modified Shark stern",11);
        RetrievalEntry[] old=[new(Item(11),"Whale hull",14),new(Item(5),"Unkiu bow",13),Stern(9),
            new(Item(14),"Coelacanth bridge",10),new(Item(31),"Modified Whale hull",14),
            new(Item(25),"Modified Unkiu bow",14),modified,new(Item(34),"Modified Coelacanth bridge",10)];
        var q=new WorkshopQueueSave{AutoFrames=true,Items=old};
        var holder=new K.Bag("owner","operator",true,false,[]);
        var slots=Enumerable.Range(0,17).Select(i=>new K.Slot("fc"+i,"fc",i==0?1:3,holder,null,
            i<12 ? new uint[]{K.Hull,K.Stern,K.Bow,i<4?K.Shark:K.Unkiu} : [],i==0?1:i<=8?5:0)).ToArray();
        Dictionary<uint,int> Missing(WorkshopQueueSave queue)=>WorkshopPartPlan.Read(queue,Item).MissingKits(slots);
        RetrievalEntry[] Entries(Dictionary<uint,int> counts,Use use)=>counts.Select(p=>
            new RetrievalEntry(p.Key,"part",p.Value){Purpose=use}).ToArray();

        string before=JsonSerializer.Serialize(q);
        var fresh=Missing(q);
        Check(old.Sum(e=>e.Quantity)==95 && slots.Count(s=>s.Supplied)==5 &&
            slots.Sum(s=>s.CreditsMissing)==41 && fresh.Values.Sum()==48 && fresh[K.Hull]==12 &&
            fresh[K.Stern]==12 && fresh[K.Bow]==12 && fresh[K.Shark]==4 && fresh[K.Unkiu]==8 &&
            before==JsonSerializer.Serialize(q),"95 projects untouched, 48 starter parts plus 41 credits");
        var plan=WorkshopPartPlan.Read(q,Item);
        Check(plan.Count(K.Stern,Use.FrameOriginal)==9 && plan.Count(Item(11),Use.FrameOriginal)==14 &&
            W.AllocateParts(plan,recipe,0,2,0,0,0,0,1)==new W.Budget(9,0,1),"nine older originals, two existing frames");
        q.Items=[..old,..Entries(fresh,Use.Registration)];
        q=JsonSerializer.Deserialize<WorkshopQueueSave>(JsonSerializer.Serialize(q))!;
        Check(q.Items.Sum(e=>e.Quantity)==143 && q.Items.Where(e=>e.ItemId==K.Stern).Sum(e=>e.Quantity)==21 &&
            Missing(q).Count==0 && q.Items.Take(old.Length).SequenceEqual(old),"143 projects after reload, no repeats");
        plan=WorkshopPartPlan.Read(q,Item);
        Check(W.AllocateParts(plan,recipe,1,2,0,0,0,0,1)==new W.Budget(10,1,1) &&
            W.AvailableForReview(q,[],[],Item).GetValueOrDefault(K.Stern)==0 &&
            W.Craft([new("A","B",[K.Stern],true)],new Dictionary<uint,int>(),plan.Projects(Use.WeeklySpare),0)[K.Stern]==1,
            "registrations cannot pay for an upgrade, a frame or a spare");
        q.Completed=32;
        Check(Missing(q).Count==0 && WorkshopPartPlan.Read(q,Item).Count(K.Stern,Use.FrameOriginal)==4,
            "partial older frame row and all appended kits");
        WorkshopPolicy.ClearCompleted(q);
        Check(Missing(q).Count==0,"clearing finished work preserves outstanding assignments");

        var broken=K.ToQueue(slots,old.Select(e=>(e.ItemId,e.Quantity)),0);
        q=new(){Items=[..old,..Entries(broken,Use.General)]};
        var repair=Missing(q);
        Check(broken.Values.Sum()==39 && repair.Count==1 && repair[K.Stern]==9,"already added 39, offer only 9");
        q.Items=[..q.Items,..Entries(repair,Use.Registration)];
        Check(Missing(q).Count==0,"39 plus 9 is idempotent");

        var batch=W.Batch([Stern(2,Use.FrameOriginal)],[Stern(1,Use.WeeklySpare)],[Stern(3,Use.Upgrade)]);
        q=new(){Items=[..batch,Stern(2,Use.Registration),Stern(3)],Completed=1};
        plan=WorkshopPartPlan.Read(q,Item);
        Check(batch.Length==3 && plan.Count(K.Stern,Use.FrameOriginal)==1 && Missing(q)[K.Stern]==7 &&
            plan.Projects(Use.WeeklySpare).Single().Count==4 && plan.Projects(Use.Upgrade).Single().Count==6,
            "manual copies still count and identical projects keep their own jobs");
        var legacy=modified with{Quantity=2};
        q=new(){Items=[Stern(4),legacy,Stern(1)],Completed=1,UpgradeBatches=[
            new(DateTimeOffset.UtcNow,[],[],[Stern(2)],[Stern(1),legacy],[Stern(1)])]};
        plan=WorkshopPartPlan.Read(q,Item);
        Check(plan.Count(K.Stern,Use.FrameOriginal)==1 && plan.Count(K.Stern,Use.WeeklySpare)==1 &&
            plan.Count(K.Stern,Use.Upgrade)==1 && Missing(q)[K.Stern]==11,"restore merged .922 receipt without taking a later kit");
        q=new(){Items=[Stern(2,Use.Registration),modified,Stern(1,Use.WeeklySpare),Stern(1,Use.Upgrade)],Completed=1};
        WorkshopFrames.InsertBases(q,[Stern(1)]);
        plan=WorkshopPartPlan.Read(q,Item);
        Check(WorkshopPolicy.Next(q)?.Purpose==Use.FrameOriginal && Missing(q)[K.Stern]==11 &&
            plan.OutsideKits(K.Stern,2)==1 && plan.Count(K.Stern,Use.WeeklySpare)==1 && plan.Count(K.Stern,Use.Upgrade)==1,
            "runtime frame insertion cannot advance reserved projects");
        Check(WorkshopPolicy.PrioritizeActive(q,modified.ItemId) && Missing(q)[K.Stern]==11 &&
            q.Items.Count(e=>e.ItemId==K.Stern)==5,"active-project reordering preserves assignments");
        Console.WriteLine("PASS workshop reservations · 95 + 48 = 143, 39 + 9, zero duplicates, protected originals and kits");
    }
}
