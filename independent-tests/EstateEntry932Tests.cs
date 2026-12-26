using System.Numerics;
using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class EstateEntry932Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        var t=DateTimeOffset.UnixEpoch;
        var start=Vector3.Zero;
        var goal=Vector3.UnitX*3;
        var step=new EntranceForwardProgress(start,goal,t);
        step.Pause(t.AddMilliseconds(50));
        step.Pause(t.AddSeconds(13));
        if(step.Observe(start,t.AddSeconds(14))!=EntranceProgress.Walking ||
           step.Observe(Vector3.UnitX,t.AddSeconds(14.2))!=EntranceProgress.Walking ||
           step.Observe(goal,t.AddSeconds(14.6))!=EntranceProgress.Arrived)
            throw new Exception("A long text input pause must allow the same entrance step to finish.");

        var stalled=new EntranceForwardProgress(start,goal,t);
        stalled.Pause(t.AddSeconds(1));
        if(stalled.Observe(start,t.AddSeconds(15))!=EntranceProgress.Walking ||
           stalled.Observe(start,t.AddSeconds(15.6))!=EntranceProgress.Blocked)
            throw new Exception("A pause must preserve previous time without progress.");
        var slow=new EntranceForwardProgress(start,goal,t);
        slow.Pause(t);
        for(int i=0;i<8;i++)
            if(slow.Observe(Vector3.UnitX*(.2f*i),t.AddSeconds(14+i))!=EntranceProgress.Walking)
                throw new Exception("Count only active movement against the step deadline.");
        if(slow.Observe(Vector3.UnitX*1.6f,t.AddSeconds(22))!=EntranceProgress.Expired)
            throw new Exception("Eight seconds of active movement still expires.");
        var moved=new EntranceForwardProgress(start,goal,t);
        moved.Pause(t);
        if(moved.Observe(Vector3.UnitZ,t.AddSeconds(14))!=EntranceProgress.OutsideCorridor)
            throw new Exception("Closing chat off the original route must not restart forward input.");

        var entry=new OutdoorPlotEntry(Vector3.UnitX,gardenLanding:start);
        var first=entry.Next(start);
        var second=entry.Next(first);
        var third=entry.Next(second);
        if(!entry.MatchesForwardStep(third) || entry.MatchesForwardStep(second) ||
            entry.Confirm(second,false) || entry.Confirm(second,true))
            throw new Exception("Only the current blocked segment can hand off to plot recovery.");
        var route=new OutdoorPlotEntry(Vector3.UnitZ,third);
        if(route.MatchesForwardStep(third) || route.Confirm(third,false) || !route.Confirm(third,true))
            throw new Exception("A recovery route must verify the plot and cannot restart forward recovery.");
        entry.ForwardFinishedAt=t;
        if(entry.MatchesForwardStep(third))throw new Exception("Finished forward movement is no longer recoverable.");
        Console.WriteLine("PASS estate entry pauses, active deadlines and blocked segment recovery");
    }
}
