using System.Runtime.CompilerServices;
using EquinoxCompanion;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using B=EquinoxCompanion.SubmarineBuildSearch;
using P=EquinoxCompanion.SubmarineProgression;
using D=EquinoxCompanion.SubmarineDelivery;
using K=EquinoxCompanion.SubmarineKits;
using G=EquinoxCompanion.GatherStoragePolicy;
using U=EquinoxCompanion.WorkshopPurpose;

internal static class Companion925Tests
{
    private static void Check(bool ok,string message)
    {
        if(!ok)throw new InvalidOperationException("925 · "+message);
    }

    [ModuleInitializer] internal static void Run()
    {
        var cfg=P.TwoPlusTwo(1000);
        P.Boat rookie=new(3,99,1,"Level up + unlock",false);
        var only=P.JobShift([rookie],cfg,145,1000);
        Check(only is {Mask:0} && only.SoloOrders![3]=="Level up + unlock" &&
            only.Pairs.Single()==(3,3),"first sub can level without a full crew");
        Check(P.JobShift([rookie with{Mode="Off"}],cfg,145,1000)==null &&
            P.JobShift([rookie with{Mode=P.Best}],cfg,145,1000)==null &&
            P.JobShift([rookie],cfg with{ShareParts=false},145,1000)==null,"disabled, below rank, or sharing off");
        P.Boat[] balmung=[new(0,1,128,P.Best,true),new(1,2,127,P.Best,true),
            new(2,3,128,P.Best,true),rookie with{Rank=43}];
        var shift=P.JobShift(balmung,cfg,145,1000)!;
        Check(shift.Pairs.Contains((0,2)) && shift.SoloOrders![1]==P.Best &&
            shift.SoloOrders[3]=="Level up" && shift.Mask==3,"Balmung has a linked pair, a lone gil ship and a R43 leveler");
        var parts=new B.Part[41];
        for(ushort i=1;i<=4;i++)parts[i]=new(i,1,5,15,50,0,0,0,1);
        parts[6]=new(6,15,9,100,50,0,0,0,1);
        var chart=new A.Chart(parts,[new(0,1,new(0,0,0),0,0,0,0),new(10,1,new(100,0,0),10,1000,1,10000,2)],[]);
        var stock=new int[41];stock[6]=1;
        A.Request Single(int rank,int capacity,int room=1){
            var v=new A.Vessel(3,new(rank,capacity,0,0,0,0,0),[3,4,1,2]);
            return new(chart,v,v,new(new int[41],stock,room,true),false,true){SoloOrder="Level up + unlock"};
        }
        Check(A.Find(Single(1,25)).Pick==null && A.Find(Single(43,20)).Pick==null &&
            A.Find(Single(43,25,0)).Pick==null,"check rank, components and bag space");
        var solo=Single(43,25);
        var choice=A.Live(solo).Pick;
        Check(choice is {Linked:false} && choice.Level.Goal==10 && choice.Level.Daily>choice.BeforeLevel.Daily &&
            choice.Moves.Length==1 && choice.Withdraw is [6],"unpaired ship improves EXP and keeps its unlock");
        Check(A.Shopping([solo,solo],8,solo.Items) is [6] && stock[6]==1,"a single chest bridge cannot be spent twice");

        uint Item(ushort part)=>part==4?K.Stern:100000u+part;
        RetrievalEntry Row(ushort part,int n,U purpose=U.General)=>new(Item(part),"part",n){Purpose=purpose};
        var queue=new WorkshopQueueSave{AutoFrames=true,Items=[
            Row(4,9),Row(5,13),Row(11,14),Row(14,10),
            Row(31,14),Row(25,14),Row(24,11),Row(34,10),
            Row(3,12,U.Registration),Row(4,12,U.Registration),Row(1,12,U.Registration),
            Row(2,4,U.Registration),Row(6,8,U.Registration)]};
        var original=WorkshopPartPlan.Assignments(queue);
        Check(WorkshopPartPlan.Schedule(queue,Item) && !WorkshopPartPlan.Schedule(queue,Item),"idempotent registration priority");
        var ordered=WorkshopPartPlan.Assignments(queue);
        Check(ordered.Length==143 && ordered.Take(48).All(e=>e.Purpose==U.Registration) &&
            ordered.Skip(48).SequenceEqual(original.Take(95)) &&
            WorkshopPartPlan.Read(queue,Item).Count(K.Stern,U.FrameOriginal)==9,"48 starters then 46 originals then 49 modified projects");
        queue.Completed=48;
        Check(WorkshopPartPlan.Read(queue,Item).Finished(K.Stern,U.Registration)==12,"all twelve delivered sterns protected");
        var progress=new WorkshopQueueSave{Items=[Row(4,3),Row(1,1,U.Registration)],Completed=2,PendingDeposit=Item(4)};
        Check(!WorkshopPartPlan.Schedule(progress,Item),"pending deposit is never moved");
        progress.PendingDeposit=0;
        Check(WorkshopPartPlan.Schedule(progress,Item) && WorkshopPolicy.Next(progress)?.ItemId==Item(1) &&
            progress.Completed==2 && progress.Items[0].Quantity==2,"completed prefix never reordered");
        Check(WorkshopPartPlan.StorageTabs(3,p=>p==20001?2:p==20003?1:3) is [20002,20000,20004],
            "first tab, then other full-access pages");
        var load=D.Sum([new(K.Stern,false,1),new(K.Stern,false,1),new(K.Credit,false,3),new(Item(24),false,1)]);
        var relay=DeliveryRelayPlan.Build("main","alt",[new("alt",load,false,new("fleet",[2]))],
            [new("recipient",[new(K.Stern,false,1)],false)],true,(_,_)=>0);
        Check(relay.Stops.Single().Items.Single(i=>i.ItemId==K.Stern).Quantity==3 &&
            relay.Stops.Single().Kit?.Slots is [2] && relay.SecondReserve.Single(i=>i.ItemId==K.Stern).Quantity==2,
            "one starter and spare for the relay plus one for another recipient");

        var settings=new GatherStorageSettings(true);
        RetrievalPreset[] plans=[new("Entrust Everything",[new(5106,"Ore",1),new(2,"Shard",1),new(K.Stern,"Part",1)],
            Entrust:new(new(){{5106,10}},[],[])),new("Crystals",[new(2,"Shard",1),new(8,"Crystal",1)],
            Entrust:new(new(){{2,200}},[],[]))];
        ChestStack[] bags=[new(0,0,5106,100,false,999),new(0,1,K.Stern,1,false,1)];
        ChestStack[] crystals=[new(2001,0,2,9999,false,9999),new(2001,6,8,200,false,9999)];
        var routes=G.Routes(settings,bags,crystals,plans,_=>0,_=>true,new HashSet<uint>{K.Stern});
        Check(routes.Length==2 && routes[0].Items is [5106] && routes[0].Amounts![5106]==90 &&
            routes[1].Items is [2] && routes[1].Amounts![2]==9799,"separate plan filters, protection and Keep");
        Check(G.RecoverFullStop(true,"Inventory is full",0,"list","list",123) &&
            !G.RecoverFullStop(true,"Idle",0,"list","list",123) &&
            !G.RecoverFullStop(true,"Inventory is full",0,"list","other",123) &&
            !G.RecoverFullStop(true,"Inventory is full",0,"list","list",0) &&
            !G.RecoverFullStop(false,"Inventory is full",0,"list","list",123),"manual and completed stops stay stopped");
        Dictionary<uint,uint> earlier=new(){{2,100}};
        Check(!G.CountsSettled(earlier,routes[1].Amounts!,_=>100) && G.CountsSettled(earlier,routes[1].Amounts!,_=>9899),
            "wait for retainer count before restarting");
        var t=DateTimeOffset.UnixEpoch;
        var timer=new WorkshopEstimate(1,"GBR","a",100,t);
        timer.Sample(t.AddSeconds(10),90);
        Check(timer.RemainingSeconds(true)==null,"no premature ETA");
        timer.Sample(t.AddSeconds(20),80);
        timer.Sample(t.AddSeconds(30),80,"Submarines");
        timer.Sample(t.AddSeconds(40),80);
        Check(timer.RemainingSeconds(true)==160 && timer.RemainingSeconds(false)==80,"observed interruptions included");
        timer.Sample(t.AddSeconds(50),200);
        Check(timer.RemainingSeconds(true)==null,"changed list resets pace");
        Console.WriteLine("PASS Companion 925 · R1, Balmung, 143 projects, delivery, storage, GBR and ETA");
    }
}
