using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Newtonsoft.Json;
using Policy = EquinoxCompanion.WorkshopPolicy;

internal static class WorkshopDeposit986Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        const uint stern = 24347;
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new InvalidOperationException("Workshop deposits · " + why);
            checks++;
        }
        void Reject(WorkshopQueueSave queue, bool enabled, string why)
        {
            var before = JsonConvert.SerializeObject(queue);
            try { Policy.Collect(queue, enabled); }
            catch (InvalidOperationException)
            {
                Check(JsonConvert.SerializeObject(queue) == before, why + " changed the queue");
                return;
            }
            throw new InvalidOperationException("Workshop deposits accepted " + why);
        }
        WorkshopQueueSave Clay() => new()
        {
            Name = "Balmung Clay", Character = 11, World = 22, House = "Crafting workshop",
            Items = [new(stern, "Syldra-class Stern", 3)], Completed = 2, CollectionBefore = 1
        };
        void AwaitReceipt(WorkshopQueueSave q)
        {
            q.PendingCollection = q.ReadyToCollect = stern;
            q.CollectionBefore = q.Completed;
        }

        // Two sterns are in bags. The old deposit was queued but never sent.
        var resumed = Clay();
        resumed.PendingDeposit = stern;
        Check(!Policy.CanDeposit(resumed, false) && !WorkshopQueueBook.CanSwitch(resumed),
            "disable the stale deposit before resuming");
        Check(Policy.ReleaseDisabledDeposit(resumed, false) &&
            JsonConvert.SerializeObject(resumed) == JsonConvert.SerializeObject(Clay()),
            "release only the stale marker");
        Check(!Policy.ReleaseDisabledDeposit(resumed, false) && !Policy.CanDeposit(resumed, true) &&
            Policy.Next(resumed)?.ItemId == stern, "resume at the third stern without reactivating storage");
        AwaitReceipt(resumed);
        Check(!Policy.Collect(resumed, false) && resumed.Completed == 3 && Policy.Next(resumed) == null &&
            resumed.PendingCollection == 0 && resumed.ReadyToCollect == 0 && resumed.PendingDeposit == 0 &&
            WorkshopQueueBook.CanSwitch(resumed), "finish with all three sterns kept in bags");
        Reject(resumed, false, "a second collection of the final stern");

        var disabled = Clay();
        disabled.PendingDeposit = stern;
        AwaitReceipt(disabled);
        Check(!Policy.Collect(disabled, false) && disabled.Completed == 3 &&
            !Policy.CanDeposit(disabled, true) && WorkshopQueueBook.CanSwitch(disabled),
            "turning storage off before receipt also clears a stale unsent marker");

        var enabled = Clay();
        AwaitReceipt(enabled);
        Check(Policy.Collect(enabled, true) && enabled.Completed == 3 &&
            enabled.ReadyToCollect == 0 && enabled.PendingCollection == 0 &&
            enabled.PendingDeposit == stern && Policy.CanDeposit(enabled, true),
            "queue exactly one deposit for an ordinary finished part");
        Check(!Policy.ReleaseDisabledDeposit(enabled, true) && enabled.PendingDeposit == stern &&
            !Policy.CanDeposit(enabled, false), "preserve an enabled deposit until explicitly disabled");
        Reject(enabled, false, "a repeated receipt while disabling deposits");

        var blocked = Clay();
        blocked.PendingDeposit = stern;
        AwaitReceipt(blocked);
        Reject(blocked, true, "overwriting an outstanding deposit");
        blocked.DepositInFlight = 1;
        Check(!Policy.ReleaseDisabledDeposit(blocked, false) && blocked.PendingDeposit == stern &&
            blocked.DepositInFlight == 1 && !Policy.CanDeposit(blocked, true) && !Policy.CanDeposit(blocked, false),
            "preserve an unconfirmed transfer without sending it again");
        Reject(blocked, true, "collecting during an active transfer");
        Reject(blocked, false, "discarding an unconfirmed transfer after disabling deposits");

        // Loading an older save with Entrust already off must repair its active queue
        // without depending on the user toggling the option or editing the project.
        var old = Clay();
        old.PendingDeposit = stern;
        var parked = Clay();
        parked.PendingDeposit = stern;
        var saved = new Configuration { WorkshopDepositParts = true, WorkshopQueues = [old, blocked],
            SavedWorkshopQueues = [parked] };
        Check(!WorkshopQueueBook.ReleaseDisabledDeposits(saved) && old.PendingDeposit == stern,
            "leave requested deposits intact while enabled");
        saved.WorkshopDepositParts = false;
        var loaded = JsonConvert.DeserializeObject<Configuration>(JsonConvert.SerializeObject(saved))!;
        Check(WorkshopQueueBook.ReleaseDisabledDeposits(loaded) &&
            loaded.WorkshopQueues[0].Completed == 2 && Policy.Next(loaded.WorkshopQueues[0])?.ItemId == stern &&
            WorkshopQueueBook.CanSwitch(loaded.WorkshopQueues[0]) && WorkshopQueueBook.CanSwitch(loaded.SavedWorkshopQueues[0]),
            "release old unsent deposits on load and keep the remaining work");
        Check(!WorkshopQueueBook.ReleaseDisabledDeposits(loaded) && loaded.WorkshopQueues[1].DepositInFlight == 1 &&
            loaded.WorkshopQueues[1].PendingDeposit == stern, "reloading never discards a submitted transfer");

        var frames = Clay();
        frames.Completed = 0;
        frames.FrameBases = 2;
        foreach (int remaining in new[] { 1, 0 })
        {
            AwaitReceipt(frames);
            Check(!Policy.Collect(frames, true) && frames.FrameBases == remaining &&
                frames.Completed == 2 - remaining && frames.PendingDeposit == 0 &&
                frames.PendingCollection == 0 && frames.ReadyToCollect == 0,
                "reserve exactly one frame base for each verified collection");
            Reject(frames, true, "replaying a frame receipt");
        }
        AwaitReceipt(frames);
        Check(Policy.Collect(frames, true) && frames.Completed == 3 && frames.FrameBases == 0 &&
            frames.PendingDeposit == stern, "resume deposits after the final frame base");
        Console.WriteLine($"PASS 986 · {checks} workshop deposit checks");
    }
}
