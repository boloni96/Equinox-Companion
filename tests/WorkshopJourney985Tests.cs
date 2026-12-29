using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Step = EquinoxCompanion.WorkshopJourneyStep;

internal static class WorkshopJourney985Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new InvalidOperationException("Workshop journey · " + why);
            checks++;
        }

        const ulong character = 11, company = 22;
        const uint world = 33;
        RetrievalEntry[] items = [new(24347, "Syldra-class Stern", 3)];
        var queue = new WorkshopQueueSave { Character = character, Name = "Balmung Clay", Items = items, Completed = 1 };
        var run = new WorkshopJourney(queue, world, company, 1);
        Check(run.Step(false, false) == Step.Depart, "request travel before processing a queue");
        Check(run.Matches(queue, character, world, company), "retain the selected queue");
        var replaced = new WorkshopQueueSave { Character = character, Name = queue.Name, Items = items, Completed = 1 };
        Check(!run.Matches(null, character, world, company) && !run.Matches(replaced, character, world, company),
            "reject a removed queue or another queue with the same name and contents");
        Check(!run.Matches(queue, 44, world, company) && !run.Matches(queue, character, 55, company),
            "reject character and world changes");
        queue.Character = 44;
        Check(!run.Matches(queue, 44, world, company), "remember the original character");
        queue.Character = character;
        queue.Items = items.ToArray();
        Check(!run.Matches(queue, character, world, company), "reject replaced project rows");
        queue.Items = items;
        queue.Completed++;
        Check(!run.Matches(queue, character, world, company), "reject changed progress");
        queue.Completed--;

        // A cancelled trip can leave the character indoors even without a verified arrival.
        var cancelled = new WorkshopJourney(queue, world, company, 0);
        cancelled.ConfirmArrival();
        cancelled.Depart();
        Check(cancelled.Step(false, false) == Step.Stop && cancelled.Step(false, true) == Step.Stop,
            "ignore a stale confirmation and stop on cancellation or travel failure");
        Check(queue.House == "" && queue.World == 0 && queue.Completed == 1,
            "leave progress and workshop binding untouched on failure");

        run.Depart();
        Check(run.Matches(queue, character, world, 0) && !run.Matches(queue, character, world, 66),
            "allow FC data to load while zoning and reject an FC change");
        Check(run.Step(true, false) == Step.Wait && run.Step(true, true) == Step.Wait,
            "stay paused while estate travel owns the route");
        run.ConfirmArrival();
        Check(run.Step(true, true) == Step.Wait && run.Step(false, false) == Step.Wait,
            "wait for both route completion and live workshop verification");
        Check(run.Step(false, true) == Step.Resume && run.Queue == queue && run.BatchCount == 1,
            "resume the requested single-project batch with two projects still remaining");
        Check(queue.House == "" && queue.World == 0 && queue.Completed == 1 && queue.Items == items,
            "travel never binds a workshop or advances the project");
        WorkshopPolicy.BindForRun(run.Queue, world, "Bayberry Bank");
        Check(queue.World == world && queue.House == "Bayberry Bank", "bind at the verified workshop");
        Console.WriteLine($"PASS 985 · {checks} workshop journey checks");
    }
}
