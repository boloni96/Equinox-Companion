using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class GatheringHandoffTests
{
    [ModuleInitializer]
    internal static void Run()
    {
        var start=DateTimeOffset.UnixEpoch;
        DateTimeOffset At(int ms)=>start.AddMilliseconds(ms);
        var gate=new GatheringHandoff();
        void Sample(int ms,GatheringSignals flags=GatheringSignals.None,ulong target=0,bool tracked=false)=>
            gate.Observe(7,155,At(ms),flags,target,tracked);
        void Check(string label,bool ok)
        {
            if(!ok)throw new Exception("Gathering handoff failed · "+label);
            Console.WriteLine("PASS gathering handoff · "+label);
        }
        Sample(0,target:42);
        Sample(1300,target:42);
        Check("an unused target does not hold the route",gate.Point==0 && gate.CanPause(At(1300)));
        Sample(1400,GatheringSignals.Gathering|GatheringSignals.Window,42);
        Sample(1500,GatheringSignals.Swing,tracked:true);
        Sample(3200,target:43,tracked:true);
        Sample(5000,tracked:true);
        Check("between swings the original live node blocks pause and departure",gate.Point==42 &&
            gate.Active && gate.Holding && !gate.CanPause(At(5000)));
        Sample(5100);
        Sample(5900,tracked:true);
        Check("a transient object miss cannot release a node",gate.Holding && gate.Active && gate.Point==42);
        Sample(6000,GatheringSignals.Swing);
        Sample(7400,GatheringSignals.Window);
        Check("the last swing or an open window still owns the player",gate.Holding && !gate.CanPause(At(7400)));
        Sample(7500);
        Sample(8700);
        Check("a brief clear interval is insufficient",gate.Holding && !gate.CanPause(At(8700)));
        Sample(8750);
        Check("node gone, UI closed and actions settled",gate.Point==0 && !gate.Holding && gate.CanPause(At(8750)));
        gate.Paused(At(8750));
        Sample(9350);
        Check("pause alone cannot authorize movement",gate.Holding && gate.ConfirmPause);
        Sample(9500,GatheringSignals.Collectable,71);
        Check("a late node can resume only our own paused gatherer",gate.ShouldFinish(7,true,false) &&
            !gate.ShouldFinish(0,true,false) && !gate.ShouldFinish(8,true,false) &&
            !gate.ShouldFinish(7,false,false) && !gate.ShouldFinish(7,true,true));
        gate.FinishingNode();
        Sample(10000,GatheringSignals.Swing,tracked:true);
        Sample(11000);
        Sample(12300);
        Check("a recovered node requires another pause",gate.CanPause(At(12300)) && gate.NeedsPause);
        gate.Paused(At(12300));
        Sample(13600);
        Check("verify the second pause before proceeding",!gate.Holding && !gate.NeedsPause && gate.ConfirmPause);
        gate.Released();
        Check("departure ready after verification",!gate.Holding && !gate.NeedsPause && !gate.ConfirmPause);
        foreach(var flag in Enum.GetValues<GatheringSignals>().Where(f=>f!=GatheringSignals.None))
        {
            Sample(14000,flag);
            Check("hold for "+flag,gate.Holding && !gate.CanPause(At(14000)));
        }
        Sample(15000,GatheringSignals.Gathering,99);
        Sample(24000000,tracked:true);
        Check("elapsed time alone never abandons a node",gate.Holding && gate.Point==99);
        gate.Observe(8,155,At(24000001),GatheringSignals.None,0,true);
        Check("no stale point or resume on another character",gate.Point==0 && !gate.Holding && !gate.ShouldFinish(7,true,false));

        var logout=new WorkflowLogoutGate();
        logout.Sent(At(0));
        logout.Observe(At(50),"Unable to execute command while gathering.");
        Check("a gathering rejection retries only after the busy state clears",logout.Rejected &&
            !logout.Retry(At(8000),true) && !logout.Retry(At(8600),false) &&
            !logout.Retry(At(9800),true) && !logout.Retry(At(9900),false) &&
            logout.Retry(At(12000),false) && logout.Retries==1);
        logout.Observe(At(12100),"Cannot execute at this time.");
        logout.Observe(At(17000),"Unable to execute command while gathering.");
        Check("unrelated and stale errors cannot retry logout",!logout.Rejected);
    }
}
