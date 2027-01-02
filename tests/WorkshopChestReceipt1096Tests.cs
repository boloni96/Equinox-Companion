using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class WorkshopChestReceipt1096Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string step)
        {
            if(!ok)throw new InvalidOperationException("Workshop chest receipt · "+step);
            checks++;
        }
        void Rejected(Action action,string label)
        {
            try{action();}
            catch(InvalidOperationException){checks++;return;}
            throw new InvalidOperationException("Accepted invalid storage receipt · "+label);
        }

        var watch=new ChestReceiptWatch();
        var until=DateTimeOffset.UnixEpoch.AddSeconds(15);
        var before=new ChestStack(20001,8,123,7,true,99);
        var target=new ChestStack(1,18,123,20,true,99);
        var move=new ChestMove(before,target,3);
        var after=before with{Quantity=4};
        var received=target with{Quantity=23};
        const ulong page=20001;
        Rejected(()=>watch.Arm(move,0,until),"missing holder");
        Rejected(()=>watch.Arm(move with{Destination=before},page,until),"same slot");
        Rejected(()=>watch.Arm(move with{Destination=target with{Hq=false}},page,until),"incompatible qualities");
        watch.Arm(move,page,until);
        Check(!watch.Recheck(move,until.AddSeconds(-14)),"fast path");
        Check(watch.Confirmed(move,page,after,received),"prompt reply accepted immediately");
        watch.Arm(move,page,until);
        Check(!watch.Confirmed(move,page,before,target),"unchanged pair");
        Check(!watch.Confirmed(move,page,before,received),"destination only");
        Check(!watch.Confirmed(move,page,after,target),"source only");
        Check(watch.Recheck(move,until.AddMilliseconds(1)) && watch.Rechecks==1,"first extra check");
        Check(watch.Deadline==until.AddSeconds(4),"fixed deadline");
        Check(!watch.Recheck(move,until.AddSeconds(2)),"delay cannot extend the deadline");
        Check(!watch.Confirmed(move,page,after,received),"one late observation");
        Check(!watch.Confirmed(move,page,before,target),"stale pair interrupts proof");
        Check(!watch.Confirmed(move,page,after,received),"fresh pair required");
        Check(watch.Confirmed(move,page,after,received),"verified late receipt");
        Check(watch.Recheck(move,until.AddSeconds(5)) && watch.Rechecks==2,"second extra check");
        Check(!watch.Confirmed(move,page,after,received),"new window discards prior sample");
        Check(watch.Confirmed(move,page,after,received),"second window settles");
        Rejected(()=>watch.Recheck(move,until.AddSeconds(8.01)),"hard stop");
        watch.Arm(move,page,until);
        Rejected(()=>watch.Recheck(move,until.AddMinutes(5)),"no extension after suspended client");
        Rejected(()=>watch.Recheck(move with{},until),"replaced command");
        Rejected(()=>watch.Confirmed(move,page+1,after,received),"wrong owner or page");
        Rejected(()=>watch.Confirmed(move,page,after with{Slot=7},received),"other slot");
        Rejected(()=>watch.Confirmed(move,page,after,received with{Container=0}),"other bag");
        Rejected(()=>watch.Confirmed(move,page,after with{Quantity=3},received),"unexpected source loss");
        Rejected(()=>watch.Confirmed(move,page,after,received with{Quantity=24}),"unrelated deposit");
        Rejected(()=>watch.Confirmed(move,page,after with{Item=999},received),"other item");
        Rejected(()=>watch.Confirmed(move,page,after,received with{Hq=false}),"wrong quality");
        var part=new ChestStack(2,13,21795,1,false,1);
        var empty=new ChestStack(10000,5,0,0,false,0);
        var deposit=new ChestMove(part,empty,1);
        var cleared=part with{Item=0,Quantity=0};
        var stored=empty with{Item=21795,Quantity=1,Limit=1};
        watch.Arm(deposit,42,until);
        Check(watch.Rechecks==0 && watch.Deadline==until,"new command clears rechecks");
        Check(!watch.Confirmed(deposit,42,cleared,empty),"empty source alone insufficient");
        Rejected(()=>watch.Confirmed(deposit,43,cleared,stored),"another retainer");
        Check(watch.Confirmed(deposit,42,cleared,stored),"single part moved");
        var shard=new ChestStack(22001,0,2,24,false,9999);
        var bag=new ChestStack(2001,0,2,50,false,9999);
        var crystal=new ChestMove(shard,bag,24);
        watch.Arm(crystal,22001,until);
        Check(watch.Confirmed(crystal,22001,shard with{Quantity=0},bag with{Quantity=74}),
            "crystal remains a typed slot at zero");
        Console.WriteLine($"PASS workshop chest receipt · {checks} checks");
    }
}
