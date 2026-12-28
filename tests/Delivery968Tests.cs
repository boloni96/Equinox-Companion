using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class Delivery968Tests
{
    [ModuleInitializer] internal static void Run()
    {
        var checks = 0;
        void Check(bool ok, string reason) {
            if (!ok) throw new InvalidOperationException("Delivery join · " + reason);
            checks++;
        }
        const string alt = "person/alt", main = "person/main", donor = "donor-a", carrier = "carrier-a";
        var target = DeliveryJoinIntent.MenuTarget(true, alt, alt, donor, carrier);
        Check(target == donor, "Alt donor sends to Main on the first collection stop");
        Check(DeliveryJoinIntent.MenuTarget(true, alt, main, "donor-b", "carrier-b") == "carrier-b",
            "Alt receives from a Main-account donor");
        Check(DeliveryJoinIntent.MenuTarget(false, alt, main, carrier, donor) == donor, "regular and kit recipient");
        Check(DeliveryJoinIntent.MenuTarget(false, alt, alt, "carrier-b", "donor-b") == "donor-b",
            "relay return leg still joins the recipient");

        var pairing = new string('a', 64);
        var join = new DeliveryJoinIntent("round", 0, "leg-0", 0, target, "1001", alt, pairing,
            DateTimeOffset.UtcNow.AddMinutes(6), true);
        Check(join.MatchesStop("round", 0, "leg-0", 0, pairing), "same stop across a heartbeat");
        Check(!join.MatchesStop("other", 0, "leg-0", 0, pairing), "different round");
        Check(!join.MatchesStop("round", 1, "leg-0", 0, pairing), "advanced index");
        Check(!join.MatchesStop("round", 0, "batch-1", 0, pairing), "replaced leg");
        Check(!join.MatchesStop("round", 0, "leg-0", 1, pairing), "different attempt");
        Check(!join.MatchesStop("round", 0, "leg-0", 0, new string('b', 64)), "pairing changed");
        Check(join.MatchesCharacter(donor, "1001", alt), "expected logged-in character");
        Check(!join.MatchesCharacter(carrier, "1001", alt), "wrong character");
        Check(!join.MatchesCharacter(donor, "1002", alt), "wrong content ID");
        Check(!join.MatchesCharacter(donor, "1001", main), "wrong account");

        foreach (var error in new[] {
            "Log in on the selected account to verify this client.", "Delivery connection: timeout",
            "Delivery changed; refresh before retrying", "Another client updated the delivery. Refresh first.",
            "That account is already assigned to the other client."
        }) Check(DeliveryJoinIntent.Retryable(error), "retry · " + error);
        foreach (var error in new[] {
            "This account is reserved by another delivery. Stop that session first.",
            "This delivery has ended.", "Delivery not found", "Update both clients to collect items.",
            "Update Companion on both clients to use this supply round.", "Join on the current carrier."
        }) Check(!DeliveryJoinIntent.Retryable(error), "stop · " + error);
        var now = DateTimeOffset.UtcNow;
        const string waiting = "Log in on the selected account to verify this client.";
        var retry = join.Retry(waiting, now)!;
        Check(retry.Failures == 1 && retry.RetryAt == now.AddSeconds(1) &&
              retry.MatchesStop("round",0,"leg-0",0,pairing) && retry.MatchesCharacter(donor,"1001",alt),
              "first refusal preserves exactly the requested start");
        var refreshed = retry.Retry("Delivery changed; refresh before retrying", retry.RetryAt)!;
        Check(refreshed.RetryAt == now.AddSeconds(3) && refreshed.Deadline == retry.Deadline,
              "partner heartbeat delays the retry without extending its deadline");
        while (refreshed.Retry(waiting, refreshed.RetryAt) is {} next) {
            if (next.Failures > 20 || next.RetryAt <= refreshed.RetryAt) throw new Exception("Join did not back off");
            refreshed = next;
        }
        Check(refreshed.RetryAt < now.AddSeconds(90) && refreshed.Failures > 3, "bounded sync window");
        Check(join.Retry("This account is reserved by another delivery. Stop that session first.", now) == null &&
              join.Retry(waiting, join.Deadline) == null, "never replace another reservation or retry after expiry");
        Check((join with {FromMenu=false}).Retry(waiting,now) is {FromMenu:false},
              "an in-game join can retry without a character login");
        Console.WriteLine($"PASS 968 Delivery · {checks} checks · menu targets, stop identity and join retries");
    }
}
