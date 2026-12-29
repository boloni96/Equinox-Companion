using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Step = EquinoxCompanion.WorkshopRetryStep;

internal static class WorkshopContribution985Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new InvalidOperationException("Workshop contribution retry · " + why);
            checks++;
        }

        const string busy = "Unable to execute command while project is being progressed.";
        const uint stern = 24347;
        // The reported error arrived 303 ms after selecting Contribute materials.
        var selected = new DateTimeOffset(2026, 12, 29, 4, 43, 28, 228, TimeSpan.Zero);
        var retry = new WorkshopContributionRetry();
        Check(!retry.Observe(busy, selected) && retry.Check(selected) == Step.None, "ignore an unarmed message");
        retry.Arm(stern, selected);
        Check(!retry.Observe("Invalid target.", selected) && !retry.Observe(busy + " Extra", selected) &&
            !retry.Observe(busy.ToLowerInvariant(), selected), "ignore unrelated and near-match messages");
        Check(!retry.Observe(busy, selected.AddMilliseconds(5001)) && !retry.Pending &&
            retry.Check(selected.AddSeconds(10)) == Step.None, "never reopen after a stale message or silence");
        retry.Reset();

        foreach (var seconds in new[] { 2, 4, 8 })
        {
            retry.Arm(stern, selected);
            var rejected = selected.AddMilliseconds(303);
            var due = rejected.AddSeconds(seconds);
            int prior = retry.Retries;
            Check(retry.Project == stern && !retry.Pending && retry.Check(selected) == Step.None,
                "selecting the command alone cannot trigger a retry");
            Check(retry.Observe(seconds == 2 ? busy : " " + busy + " ", rejected) && retry.Pending,
                "recognize the exact game error after trimming");
            Check(!retry.Observe(busy, rejected.AddMilliseconds(100)),
                "the duplicate chat or toast event cannot restart the timer");
            Check(retry.Check(due.AddMilliseconds(-1)) == Step.Wait && retry.Retries == prior,
                $"wait the full {seconds} seconds from rejection");
            Check(retry.Check(due) == Step.Reopen && retry.Retries == prior + 1 &&
                !retry.Pending && retry.Project == stern, "reopen once and preserve project identity");
            Check(retry.Check(due) == Step.None && !retry.Observe(busy, due),
                "a new selection must arm the next attempt");
            selected = due.AddMilliseconds(250);
        }

        retry.Arm(stern, selected);
        var fourth = selected.AddMilliseconds(303);
        Check(retry.Observe(busy, fourth) && retry.Check(fourth) == Step.Stop && retry.Retries == 3,
            "stop immediately after the fourth rejection");
        retry.Reset();
        Check(retry.Project == 0 && retry.Retries == 0 && !retry.Pending &&
            retry.Check(fourth.AddMinutes(1)) == Step.None, "reset after a failed run");
        retry.Arm(stern, fourth);
        Check(retry.Observe(busy, fourth.AddMilliseconds(300)), "a new run gets a fresh retry budget");
        retry.Reset();
        Check(!retry.Observe(busy, fourth.AddSeconds(1)) && retry.Check(fourth.AddSeconds(4)) == Step.None,
            "stopping during the delay prevents a late retry");
        Console.WriteLine($"PASS 985 · {checks} workshop contribution checks");
    }
}
