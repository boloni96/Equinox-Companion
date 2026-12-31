using System.Runtime.CompilerServices;
using EquinoxCompanion;
using K=EquinoxCompanion.SubmarineKits;
using Use=EquinoxCompanion.WorkshopPurpose;
using B=EquinoxCompanion.WorkshopDeliveryBoundary;

internal static class WorkshopDeliveryBoundaryTests
{
    private static uint Item(ushort id)=>id switch{
        1=>K.Bow,2=>K.Shark,3=>K.Hull,4=>K.Stern,6=>K.Unkiu,24=>24351,_=>0};

    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Workshop delivery · "+reason);
            checks++;
        }
        static RetrievalEntry Part(ushort id,int n,Use purpose)=>new(Item(id),"Part",n){Purpose=purpose};
        static WorkshopFitSelection Fit(string fc)=>new(fc,fc,0,22,[3,4,1,2],[3,24,1,2]);
        RetrievalEntry[] frames=[Part(4,2,Use.FrameOriginal)],upgrades=[Part(24,2,Use.Upgrade)];
        var q=new WorkshopQueueSave{Character=42,Items=[Part(3,2,Use.Registration),Part(4,2,Use.Registration),
            Part(1,2,Use.Registration),Part(6,1,Use.Registration),Part(2,1,Use.Registration),..frames,..upgrades],
            UpgradeBatches=[new(default,[Fit("a"),Fit("b")],[],frames,upgrades,[])]};
        q.Items=WorkshopGroupedPlan.Build(q,Item,1).Items;
        var before=q.Items.ToArray();
        void Block(string reason)
        {
            try{B.Read(q,Item);}
            catch(InvalidOperationException){checks++;return;}
            throw new InvalidOperationException("Workshop delivery accepted "+reason);
        }
        Block("a new queue");
        q.Completed=3;Block("part of a pack");
        q.Completed=4;q.BatchCheckpoint=new();Block("a checkpoint");q.BatchCheckpoint=null;
        q.PendingCollection=K.Unkiu;Block("pending collection");q.PendingCollection=0;
        q.PendingDeposit=K.Unkiu;Block("pending deposit");q.PendingDeposit=0;
        q.DepositInFlight=1;Block("deposit in flight");q.DepositInFlight=0;
        q.FrameBases=1;Block("frame work");q.FrameBases=0;
        q.Items[1]=q.Items[1] with{WorkshopGroup="wrong"};Block("an edited group");q.Items[1]=before[1];
        var first=B.Read(q,Item);
        Check(first.Packs==1 && first.Companies==0 && first.Matches(q),"first kit only");
        static K.Slot Slot(string fc,bool upgrade)=>new(fc,fc,2,new(fc,fc,true,false,new()),
            upgrade?new K.Boat("donor",true,false):null,[K.Hull],3);
        K.Slot[] slots=[Slot("a",true),Slot("c",false),Slot("d",true),Slot("e",true)];
        Check(first.Pick(slots).SetEquals([("d",2)]),"one SSSU, no SSSS or pending FC");
        q.Completed=8;
        Check(!first.Matches(q) && B.Read(q,Item).Pick(slots).SetEquals([("c",2),("d",2)]),
            "one kit of each type, prior draft invalid");
        var kit=B.KitLimit([new(K.Shark,false,4),new(K.Unkiu,false,2),new(K.Credit,false,10)],[slots[2]]);
        Check(kit.Length==2 && kit.Single(i=>i.ItemId==K.Unkiu).Quantity==1 &&
            kit.Single(i=>i.ItemId==K.Credit).Quantity==3,"cap parts and dive credits");
        q.Completed=9;Block("a frame alone");
        q.Completed=10;
        var finished=B.Read(q,Item);
        DeliveryItem[] cargo=[new(Item(24),false,7),new(K.Stern,false,1)];
        Check(finished.Allows("a") && !finished.Allows("b") && finished.Limit("b",cargo).Length==0,
            "only completed FC receipts");
        Check(finished.Limit("a",cargo) is [{ItemId:24351,Quantity:1}],"no frame materials or duplicate parts");
        Check(q.Items.SequenceEqual(before) && q.Completed==10 && q.UpgradeBatches.Length==1,"keep all receipts");
        q.Items=[..before[..9],before[8] with{ExtraFrameOriginal=true},..before[9..]];
        q.Completed=11;
        var replanned=B.Read(q,Item);
        Check(replanned.Allows("a") && !replanned.Allows("b") &&
            replanned.Limit("a",cargo) is [{ItemId:24351,Quantity:1}],"a recovered frame counts as work only");
        q.Items[9]=q.Items[9] with{Purpose=Use.Upgrade};Block("an upgrade disguised as a frame");
        q.Items=before;
        q.Completed=12;
        Check(!B.Split(q) && !finished.Matches(q),"standard delivery after last group");
        Console.WriteLine($"Workshop delivery boundaries · {checks} checks passed");
    }
}
