using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class WorkshopEscape1023Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool result,string reason)
        {
            if(!result)throw new InvalidOperationException("Workshop Escape · "+reason);
            checks++;
        }

        var retry=new WorkshopEscapeRetry();
        var now=DateTimeOffset.UnixEpoch;
        Check(retry.Ready(now),"first scene");
        // Hope's two allocation failures took 1157 ms and 1295 ms. Neither
        // armed Escape. Retrying from the frame timestamp would skip the wait.
        var failed=now.AddMilliseconds(1157);
        retry.Failed(failed,true);
        Check(retry.Pulses==0 && retry.Failures==1,"no input on failed setup");
        Check(!retry.Ready(failed.AddMilliseconds(499)) && retry.Ready(failed.AddMilliseconds(500)),"first backoff");
        failed=failed.AddMilliseconds(500+1295);
        retry.Failed(failed,true);
        Check(!retry.Ready(failed.AddMilliseconds(999)) && retry.Ready(failed.AddSeconds(1)),"second backoff");
        var frame=failed.AddSeconds(1);
        var enabled=frame.AddMilliseconds(800);
        var until=retry.Armed(enabled);
        Check(retry.Pulses==1 && retry.Failures==2,"first actual pulse after two errors");
        Check(until==enabled.AddMilliseconds(250) && until>frame.AddMilliseconds(250),"full lifetime after slow initialization");
        const string departure="submarine departure";
        bool Allowed(string scene,DateTimeOffset time)=>HelperNativeSkipPolicy.Escape(
            true,true,true,departure,scene,3,time,until);
        Check(Allowed(departure,until.AddTicks(-1)) && !Allowed(departure,until),"pulse expires");
        Check(!Allowed("unrelated",enabled),"scene guard retained");
        Check(!retry.Ready(enabled.AddMilliseconds(1999)) && retry.Ready(enabled.AddSeconds(2)),"pulse spacing");
        retry.Armed(enabled.AddSeconds(2));
        Check(retry.Ready(enabled.AddSeconds(4)),"third real pulse available");
        retry.Armed(enabled.AddSeconds(4));
        Check(retry.Pulses==3 && !retry.Ready(enabled.AddMinutes(1)),"three real pulses maximum");

        retry.Reset();
        Check(retry.Pulses==0 && retry.Failures==0 && retry.Ready(now),"new movie starts clean");
        retry.Failed(now,true);
        retry.Failed(now.AddSeconds(1),true);
        retry.Failed(now.AddSeconds(2),true);
        Check(retry.Failures==3 && retry.Pulses==0 && !retry.Ready(now.AddMinutes(1)),"bound repeated allocation failures");
        retry.Reset();
        retry.Failed(now,false);
        Check(retry.Failures==1 && !retry.Ready(now.AddMinutes(1)),"non-transient failure stops setup");
        Console.WriteLine($"PASS Companion 1023 · {checks} workshop and voyage Escape checks");
    }
}
