using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class ReconnectHandoff1071Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Handoff after reconnect · "+why);
            checks++;
        }
        var now=DateTimeOffset.UnixEpoch;
        var handoff=new GatheringHandoff();
        handoff.Observe(42,11,now,GatheringSignals.Swing,101,false);
        Check(handoff.Holding && handoff.Point==101,"live point");
        handoff.Observe(0,0,now.AddSeconds(1),GatheringSignals.None,0,false);
        handoff.Observe(42,11,now.AddSeconds(20),GatheringSignals.None,101,true);
        Check(!handoff.Holding && handoff.Point==0 && !handoff.CanPause(now.AddSeconds(20)),"stale point discarded, quiet window restarted");
        handoff.Observe(42,11,now.AddSeconds(21),GatheringSignals.Gathering,101,true);
        Check(handoff.Holding && handoff.Working,"a fresh interaction still holds");
        bool Keep(double sec,ulong current=42,bool paired=true)=>
            AutomationReconnectPolicy.KeepPin(42,current,paired,TimeSpan.FromSeconds(sec));
        Check(Keep(.2) && !Keep(-1) && !Keep(8),"brief loss of login state");
        Check(!Keep(.2,43) && !Keep(.2,0) && !Keep(.2,42,false),"no pin inheritance");
        for(int i=0;i<16;i++)
            Check(AutomationReconnectPolicy.Following((i&1)!=0,(i&2)!=0,(i&4)!=0,(i&8)!=0,
                5,5,"A","A",101,101)==(i==3),"only live follow "+i);
        Check(!AutomationReconnectPolicy.Following(true,true,false,false,6,5,"A","A",101,101),"new session");
        Check(!AutomationReconnectPolicy.Following(true,true,false,false,5,5,"B","A",101,101),"new leader");
        Check(!AutomationReconnectPolicy.Following(true,true,false,false,5,5,"A","A",101,102),"same name on different world");
        Console.WriteLine($"PASS reconnect handoff 1071 · {checks} checks");
    }
}
