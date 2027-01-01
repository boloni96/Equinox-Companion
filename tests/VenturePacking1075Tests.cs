using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Result=EquinoxCompanion.SaddlebagDepositReceipt.Result;

internal static class VenturePacking1075Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string message)
        {
            if(!ok)throw new Exception("Venture packing · "+message);
            checks++;
        }
        var sent=new DateTimeOffset(2027,1,1,6,41,23,TimeSpan.Zero);
        var deadline=sent.AddSeconds(15);
        // Reconstruct the sixth request. The post-request saddlebag values
        // are scenarios, since build 1072 did not capture the final read.
        SaddlebagDepositReceipt receipt=new(19,147,19);
        Result Read(int ms,int bag=19,int saddle=147,bool slots=true,bool clear=true)=>
            receipt.ObservePacking(bag,saddle,slots,clear,deadline.AddMilliseconds(ms),deadline);
        Check(receipt.BagsBefore==19 && receipt.SaddleBefore==147,"baseline");
        Check(Read(-14250)==Result.Waiting && Read(-1)==Result.Waiting,"no early abandonment");
        Check(Read(223)==Result.Waiting,"one fresh observation is insufficient");
        Check(Read(473)==Result.Waiting,"require a half-second of stable observations");
        Check(Read(723)==Result.Unchanged && receipt.Quantity==0,"leave the stack alone with no receipt credit");

        receipt=new(19,147,19);
        Check(Read(-250,0,166,false)==Result.Waiting,"wait for balance to settle");
        Check(Read(1,0,166,false)==Result.Settled && receipt.Quantity==19,"late second observation");
        receipt=new(19,147,19);
        Check(Read(0)==Result.Waiting && Read(450,0,166,false)==Result.Waiting,"action arrives during recheck");
        Check(Read(730,0,166,false)==Result.Settled && receipt.Quantity==19,"late native receipt wins");
        receipt=new(19,147,19);
        Check(Read(0,17,149,false)==Result.Waiting && Read(300,17,149,false)==Result.Settled &&
              receipt.Quantity==2,"partial receipt retains only the confirmed amount");
        receipt=new(19,147,19);
        Check(Read(-150,0,166,false)==Result.Waiting && Read(120)==Result.Reverted,"rollback cannot be skipped");
        receipt=new(19,147,19);
        Check(Read(0,0,147,false)==Result.Waiting && Read(250,0,166,false)==Result.Waiting &&
              Read(500,0,166,false)==Result.Settled,"asynchronous updates reconcile");

        foreach(var (bag,saddle,slots) in new[]{(0,147,false),(19,166,true),(0,165,false),
            (19,147,false),(20,147,true),(19,146,true)})
        {
            receipt=new(19,147,19);
            Check(Read(-100,bag,saddle,slots)==Result.Waiting,"inconclusive count or slot");
            Check(Read(0)==Result.Waiting && Read(750)==Result.Waiting,"an earlier discrepancy blocks a skip");
            Check(Read(2001)==Result.Unconfirmed && receipt.Quantity==0,"bound ambiguous receipt");
        }
        receipt=new(19,147,19);
        Check(Read(0)==Result.Waiting && Read(500,clear:false)==Result.Waiting,"prompt blocks skip");
        Check(Read(750)==Result.Waiting && Read(1250)==Result.Unchanged,"require fresh stability after prompt closes");
        receipt=new(19,147,19);
        Check(Read(0,clear:false)==Result.Waiting && Read(2100,clear:false)==Result.Unconfirmed,"lasting prompt");
        receipt=new(19,147,19);
        Check(Read(1750)==Result.Waiting && Read(2500)==Result.Unconfirmed,"do not accept a stale view");
        receipt=new(19,147,19);
        Check(receipt.Observe(19,147,deadline)==Result.Waiting &&
              receipt.Observe(19,147,deadline.AddSeconds(20))==Result.Waiting,"manual deposits never opt into skipping");
        Console.WriteLine($"PASS Venture packing 1075 · {checks} checks");
    }
}
