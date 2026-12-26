using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class VentureWorkshopTests
{
    private static void Check(bool ok,string reason){if(!ok)throw new Exception("Venture start · "+reason);}

    [ModuleInitializer]
    internal static void AfterWorkshop()
    {
        // A finished workshop with all four lots collected stays in the
        // character's saved queue. Access to the bell must be released.
        var queue=new WorkshopQueueSave{
            Items=[new(21794,"Hull",8),new(21795,"Stern",8),new(21792,"Bow",8),new(21793,"Bridge",8)],
            Completed=32};
        Check(WorkshopPolicy.Next(queue)==null,"32 receipts finish the batch");
        Check(WorkshopPolicy.InProgress(true,0,false,false),"turn-ins own the station");
        for(int phase=1;phase<=5;phase++)
            Check(WorkshopPolicy.InProgress(false,phase,false,false),"walking, withdrawals and deposit still active");
        Check(WorkshopPolicy.InProgress(false,0,true,false) && WorkshopPolicy.InProgress(false,0,false,true),
            "live withdrawal and frame runs retain exclusive access");
        Check(!WorkshopPolicy.InProgress(false,0,false,false) && queue.Completed==32 && queue.Items.Length==4,
            "final chest deposit releases Ventures without deleting the saved queue");
        queue.Completed=12;
        Check(WorkshopPolicy.Next(queue)?.ItemId==21795 && !WorkshopPolicy.InProgress(false,0,false,false),
            "stopping partway releases the bell while preserving resume");
        var now=DateTimeOffset.UnixEpoch;
        Check(VentureBellPolicy.WaitForTimers(null,now) && VentureBellPolicy.WaitForTimers(now.AddSeconds(1),now) &&
            !VentureBellPolicy.WaitForTimers(now,now),"a refreshing fleet view has a bounded retry");
        Check(VentureBellPolicy.NextCharacter(1,false)==VentureContinuation.Continue &&
            VentureBellPolicy.NextCharacter(1,true)==VentureContinuation.Submarines,
            "idle Always ON permits Ventures and an actual return takes priority");
        const string checking="Checking submarine timers";
        var after=now.AddMinutes(15);
        Check(VentureBellPolicy.WithNextRetry(checking,[("Expired",now),("Later",after.AddMinutes(1)),("First",after)],now)
            ==$"First · retry after {after.ToLocalTime():HH:mm:ss} · {checking}",
            "the next retry stays visible beside the submarine check");
        Check(VentureBellPolicy.WithNextRetry(checking,[("First",after)],after)==checking &&
            VentureBellPolicy.WithNextRetry(checking,[],now)==checking,"elapsed and missing retries leave the watch alone");
        Console.WriteLine("PASS Auto Ventures retry visibility while checking submarine timers");
    }
}
