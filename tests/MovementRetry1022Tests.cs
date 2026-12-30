using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class MovementRetry1022Tests
{
    private sealed class BufferAllocationException : Exception { }

    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool result,string reason)
        {
            if(!result)throw new InvalidOperationException("Movement retry · "+reason);
            checks++;
        }
        var ground=new MovementRetry();
        var flight=new MovementRetry();
        var start=DateTimeOffset.UnixEpoch;
        var second=start.AddMilliseconds(600);
        var third=second.AddSeconds(30);
        Check(ground.WaitSeconds(start)==0,"first attempt is immediate");
        Check(ground.Failed(start),"first failure schedules a retry");
        Check(ground.WaitSeconds(start)==1,"round short wait up");
        Check(ground.WaitSeconds(second.AddTicks(-1))==1,"no early retry");
        Check(ground.WaitSeconds(second)==0,"retry at 600 ms");
        Check(ground.Failed(second),"second failure keeps the walk active");
        Check(ground.WaitSeconds(second)==30,"longer wait after second failure");
        Check(flight.WaitSeconds(second)==0,"ground cooldown leaves flight available");
        flight.Succeeded();
        Check(ground.WaitSeconds(second.AddSeconds(8))==22,"flight success leaves ground unchanged");
        Check(ground.WaitSeconds(second.AddMilliseconds(22500))==8,"count down partial seconds");
        Check(ground.WaitSeconds(third.AddTicks(-1))==1,"final pending second");
        Check(ground.WaitSeconds(third)==0,"polling did not postpone retry");
        Check(!ground.Failed(third),"third failure stops the run");
        var next=third.AddSeconds(30);
        Check(ground.WaitSeconds(third)==30,"a new walk respects cooldown");
        Check(ground.WaitSeconds(next)==0,"cooldown expires");
        Check(ground.Failed(next)&&ground.WaitSeconds(next.AddMilliseconds(600))==0,"fresh short retry");
        Check(ground.Failed(next.AddMilliseconds(600)),"second walk has its full retry budget");
        ground.Succeeded();
        Check(ground.WaitSeconds(next.AddSeconds(1))==0,"success clears the wait");
        Check(ground.Failed(next.AddSeconds(1))&&ground.WaitSeconds(next.AddSeconds(1))==1,"success resets failures");

        Check(MovementRetry.IsAllocationFailure(new BufferAllocationException()),"reported exception type");
        Check(MovementRetry.IsAllocationFailure(new Exception("Failed to create MemoryBuffer")),"buffer message");
        Check(MovementRetry.IsAllocationFailure(new Exception("Activation failed",new Exception("VirtualAlloc2 failed"))),
            "wrapped allocator message");
        Check(!MovementRetry.IsAllocationFailure(new InvalidOperationException("Game movement is disabled")),
            "unrelated errors propagate");
        Console.WriteLine($"PASS Companion 1022 · {checks} movement retry checks");
    }
}
