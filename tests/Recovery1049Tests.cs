using EquinoxCompanion;
using System.Runtime.CompilerServices;

internal static class Recovery1049Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        var clock=new WorkflowRecovery();
        var now=DateTimeOffset.UnixEpoch;
        void Check(bool ok){if(!ok)throw new Exception("Recovery tracking or receipt protection failed");}
        clock.Observe(now,"Shop",true,WorkflowRecovery.Phase("Walking 55m"));
        Check(clock.Observe(now.AddSeconds(95),"Shop",true,WorkflowRecovery.Phase("Walking 54m")).TotalSeconds==95);
        Check(clock.History.Length==1);
        Check(clock.Observe(now.AddSeconds(96),"Shop",true,"Received")==TimeSpan.Zero);
        clock.Observe(now.AddSeconds(105),"Shop",false,"");
        Check(clock.Observe(now.AddSeconds(300),"Shop",true,"Received")==TimeSpan.Zero);
        for(int i=0;i<256;i++)
            Check(WorkflowRecovery.MayReroute((i&1)==0,(i&2)!=0,i&4,i&8,i&16,(i&32)!=0,
                (i&64)!=0,(i&128)!=0)==(i==0));
        var fresh=new DeliveryDetour("A",2,[],"Kraken","Gridania",false,0,true);
        Check(fresh.Matches("A",2) && !(fresh with{Refreshed=false}).Matches("A",2) && !fresh.Matches("A",1));
        Console.WriteLine("Recovery 1049 · activity clocks and trade gates passed");
    }
}
