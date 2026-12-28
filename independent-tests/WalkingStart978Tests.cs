using EquinoxCompanion;
using System.Runtime.CompilerServices;

internal static class WalkingStart978Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Walk handoff · "+reason);
            checks++;
        }
        var walk=new WalkingInputLease();
        var search=new DateTimeOffset(2026,12,28,20,13,9,TimeSpan.Zero).AddMilliseconds(96);
        var join=search.AddMilliseconds(6163);
        var tick=join.AddMilliseconds(34);
        Check(!walk.Stalled(tick,search,false),"saved section after six seconds of planning gets its first movement tick");
        Check(!walk.Stalled(tick,search,true),"a previous leg's input does not count during planning");
        walk.Arm(tick);
        Check(walk.Check(tick.AddMilliseconds(179))==WalkingInputDecision.Allowed &&
            walk.Check(tick.AddMilliseconds(180))==WalkingInputDecision.Expired,"short input lease is unchanged");
        for(int i=1;i<=40;i++)walk.Arm(tick.AddMilliseconds(100*i));
        Check(!walk.Stalled(tick.AddSeconds(4),search,false) && walk.Stalled(tick.AddMilliseconds(4001),search,false),
            "renewals do not hide four seconds of genuinely undelivered movement");
        var progress=tick.AddSeconds(4);
        Check(!walk.Stalled(progress.AddSeconds(1.5),progress,true) &&
            walk.Stalled(progress.AddMilliseconds(1501),progress,true),"normal physical stall recovery still fires");
        walk.Revoke();
        var resume=progress.AddSeconds(30);
        Check(!walk.Stalled(resume,progress,true) && walk.Check(resume)==WalkingInputDecision.Inactive,
            "pause or replan releases input and cancels the old deadline");
        walk.Arm(resume,moving:false);
        Check(!walk.Stalled(resume.AddSeconds(10),progress,false),"zero movement gate checks are not walk requests");
        walk.Arm(resume.AddSeconds(10));
        Check(!walk.Stalled(resume.AddSeconds(11),progress,true) && walk.Stalled(resume.AddSeconds(12),progress,true),
            "resuming after a gate gets a fresh physical progress window");
        Console.WriteLine($"PASS 978 navigation start and progress · {checks} checks");
    }
}
