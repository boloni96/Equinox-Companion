using System.Runtime.CompilerServices;
using EquinoxCompanion;
using static EquinoxCompanion.DeliveryFriendAction;
using static EquinoxCompanion.DeliveryFriendState;

internal static class DeliveryFriendTests
{
    private static void Check(bool ok, string why)
    {
        if (!ok) throw new Exception("Delivery friends · " + why);
    }

    [ModuleInitializer] internal static void Run()
    {
        var now = DateTimeOffset.UnixEpoch;
        var target = new DeliveryFriendIdentity(11, "Test O'neil", 12);
        Check(target.Valid("Kraken") && target.Search() == "/search forename \"Test\" surname \"O'neil\" JA EN FR DE",
            "Search must contain only the full first and last names.");
        foreach (var invalid in new[] { "Test", "Test  Peer", "Test Peer\n", "Test <t>", "Test \"Peer", "/say Peer", "Test Peer@World" })
            Check(!(target with { Name = invalid }).Valid("Kraken"), "Do not forward roster input to chat.");
        Check(!target.Valid("Kraken\"") && !target.Valid("") && !target.Valid("World\n") &&
            !(target with {ContentId = 0}).Valid("Kraken"), "Reject unknown or malformed world and ID.");
        Check(target.Matches(11, target.Name, 12) && !target.Matches(11, target.Name, 13) &&
            !target.Matches(11, "Other Peer", 12) && !target.Matches(12, target.Name, 12),
            "No partial ID, home world or name match.");

        bool Valid(bool optedIn = true, int age = 1, string account = "A", string character = "peer",
            string content = "11", string pin = "") =>
            DeliveryFriendAttempt.Verified(optedIn, now, now.AddSeconds(-age), account, character, content,
                "A", "peer", "11", pin);
        Check(Valid() && Valid(pin:"11") && !Valid(false) && !Valid(age:12) && !Valid(age:-10) &&
            !Valid(account:"B") && !Valid(character:"stale") && !Valid(content:"0") && !Valid(pin:"12"),
            "Require fresh explicit opt-in and matching active membership, roster and leg.");

        var attempt = new DeliveryFriendAttempt();
        DeliveryFriendAction Step(int seconds, DeliveryFriendState state = Missing, bool visitor = true,
            bool present = false, bool found = false) => attempt.Step(now.AddSeconds(seconds), state,
                visitor, present, found, canSearch:true);
        Check(Step(0, Friends) == Continue && attempt.Done, "Never invite friends.");
        attempt = new();
        Check(Step(0, Unavailable) == Continue && attempt.Done, "Skip unavailable, ambiguous and full lists.");
        attempt = new();
        Check(Step(0) == Refresh && Step(1) == Wait && Step(2) == Search && Step(3) == Wait &&
            Step(4, found:true) == Invite && Step(5, Pending) == Wait && Step(7, Pending) == Refresh &&
            Step(8, Friends) == Continue && Step(9, present:true) == Continue, "Check approval once after a verified search.");
        attempt = new();
        Check(Step(0) == Refresh && Step(2) == Search && Step(8, found:true) == Continue &&
            Step(9) == Continue && Step(10, present:true) == Invite && Step(20, present:true) == Continue &&
            Step(30, present:true) == Continue, "Late results cannot invite. A verified encounter allows just one attempt.");
        attempt = new();
        Check(Step(0, Pending) == Wait && Step(8, Pending) == Continue && Step(9, present:true) == Continue &&
            attempt.Done, "Never repeat or reverse a pending or refused request.");
        attempt = new();
        Check(Step(0, visitor:false) == Refresh && Step(1, visitor:false) == Continue && Step(60, visitor:false) == Continue &&
            Step(61, Pending, visitor:false) == Accept && Step(62, Pending, visitor:false) == Wait &&
            Step(72, Pending, visitor:false) == Continue, "Resident may travel while waiting and accepts only once.");
        attempt = new();
        Check(Step(0, visitor:false, present:true) == Refresh && Step(2, visitor:false, present:true) == Wait &&
            Step(12, visitor:false, present:true) == Continue, "No request to approve must not delay trade indefinitely.");
    }
}
