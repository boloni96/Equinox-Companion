using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Newtonsoft.Json;
using Checkpoint=EquinoxCompanion.WorkshopBatchCheckpoint;
using Policy=EquinoxCompanion.WorkshopBatchPolicy;
using After=EquinoxCompanion.WorkshopBatchFollowUp;

internal static class WorkshopTurnIn1008Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string message)
        {
            if(!ok)throw new InvalidOperationException("Workshop turn-in · "+message);
            checks++;
        }
        uint Part(ushort id)=>(uint)(1000+id);
        var q=new WorkshopQueueSave{Character=42,World=410,House="FC",Items=[
            new(1001,"Stern",4),new(1002,"Bow",7),new(1003,"Hull",8),new(1004,"Bridge",6),
            new(1021,"Upgrade",41)]};
        var remaining=Policy.Window(q,Part,null).Remaining;
        // 16 is a test end. Old reports record the queue but not this value.
        Checkpoint Save(After after)=>Checkpoint.Capture(q,410,99,0,16,0,2,"TurnIn",remaining,after);
        Checkpoint Reload(Checkpoint saved)=>JsonConvert.DeserializeObject<Checkpoint>(JsonConvert.SerializeObject(saved))!;
        q.Completed=3;
        q.PendingCollection=q.ReadyToCollect=1001;
        Check(WorkshopPolicy.Collect(q,true) && q.Completed==4 && q.PendingDeposit==1001 &&
            Checkpoint.WaitingForTurnIn(q,16),"a stop while walking to store the fourth stern keeps the batch");
        var pending=Policy.TurnInWindow(q,Part,null);
        Check(pending.Length==21 && pending.Remaining.Length==62 && pending.Remaining[0].ItemId==1002 &&
            q.Completed==4 && q.PendingDeposit==1001,"pending storage leaves the bow next without consuming any receipt");
        foreach(var mode in new[]{After.Stop,After.Withdraw,After.Artisan})
        {
            var restored=Reload(Save(mode));
            Check(restored.Matches(q,42,410,99) && restored.FollowUp==mode && restored.Left==12 &&
                pending.Remaining.SequenceEqual(restored.Remaining.Skip(q.Completed-restored.Start)),
                "persist the exact range, order and continuation mode "+mode);
        }
        Check(JsonConvert.DeserializeObject<Checkpoint>("{}")!.FollowUp==After.Artisan,
            "older automatic checkpoints keep their original continuation");
        Check(!Save((After)937).Matches(q,42,410,99),"reject invalid continuation modes");
        var store=Checkpoint.Capture(q,410,99,4,4,0,2,"TurnIn",pending.Remaining,After.Stop);
        Check(store.Matches(q,42,410,99) && store.Left==0 && Checkpoint.WaitingForTurnIn(q,4),
            "old saves can request storage only, never a new project");
        q.DepositInFlight=1;
        Check(!WorkshopPolicy.CanDeposit(q,true) && Checkpoint.WaitingForTurnIn(q,4),
            "an unconfirmed transfer cannot be issued again");
        q.DepositInFlight=0;
        q.PendingDeposit=0;
        Check(!Checkpoint.WaitingForTurnIn(q,4),"the store-only run ends after the one receipt");
        q.Completed=6;
        var six=Save(After.Stop);
        Check(six.Left==10 && remaining.Length-q.Completed==60 && six.Matches(q,42,410,99),
            "60 left in the queue is 10 left in this batch");
        q.Completed=8;
        var eight=Save(After.Stop);
        Check(eight.Left==8 && !six.Matches(q,42,410,99) && eight.Matches(q,42,410,99) &&
            Policy.TurnInWindow(q,Part,null).Remaining.SequenceEqual(eight.Remaining.Skip(8)),
            "repeated resume at 8 of 66 does not shift the endpoint");
        var phase=new WorkshopPhase(1002,1,2,[new(200,"Ingot",6,3,2)]);
        var window=Policy.TurnInWindow(q,Part,phase);
        var recipes=new Dictionary<uint,WorkshopProject>{
            [1002]=new(1,1002,"Bow",[[new(201,"Rivet",2,1)],[new(200,"Ingot",6,3)]])};
        var plans=WorkshopLivePolicy.Supplies(window.Remaining,3,recipes,phase);
        int Ready(int ingots,int high,int rivets,int quality=0)=>Policy.PreparedProjects(plans,quality,
            new Dictionary<uint,int>{{200,ingots},{201,rivets}},new Dictionary<uint,int>{{200,high}});
        Check(Ready(6,0,0)==1 && Ready(24,0,2)==2 && Ready(42,0,4)==3,
            "respect current phase, delivered sets, and consumption in earlier projects");
        Check(Ready(6,2,0)==0 && Ready(6,6,0)==1 && Ready(6,6,0,1)==0 && Ready(6,0,0,2)==0,
            "no suggestions based on mixed or forbidden qualities");
        Check(Ready(42,0,0)==1 && Ready(24,6,2)==2,"stop at the first uncovered project");
        q.Completed=16;q.PendingDeposit=1003;
        var last=Reload(Save(After.Stop));
        Check(last.Matches(q,42,410,99) && last.Left==0 && Checkpoint.WaitingForTurnIn(q,last.End),
            "the final deposit is owed even at zero projects left");
        q.PendingDeposit=0;
        Check(!Checkpoint.WaitingForTurnIn(q,last.End) && WorkshopPolicy.Next(q)!=null,
            "finish the bounded batch with 50 other projects still queued");
        Console.WriteLine($"PASS Companion 1008 · {checks} interrupted workshop turn-in checks");
    }
}
