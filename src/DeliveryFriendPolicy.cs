namespace EquinoxCompanion;

internal enum DeliveryFriendState { Missing, Pending, Friends, Unavailable }
internal enum DeliveryFriendAction { Continue, Refresh, Wait, Search, Invite, Accept }

internal readonly record struct DeliveryFriendIdentity(ulong ContentId, string Name, uint HomeWorld)
{
    public bool Matches(ulong id, string name, uint world) =>
        ContentId != 0 && HomeWorld != 0 && ContentId == id && HomeWorld == world && Name == name;

    // Both strings are interpolated into game commands. Reject any quoting,
    // placeholders, line breaks or additional tokens, even from a paired roster.
    public bool Valid(string world) =>
        ContentId != 0 && HomeWorld != 0 && world is {Length: > 0 and <= 32} &&
        world.All(char.IsAsciiLetter) && Name is {Length: <= 31} &&
        Name.Split(' ') is [var first, var last] && ValidPart(first) && ValidPart(last);

    private static bool ValidPart(string part) =>
        part.Length is >= 2 and <= 15 && part.Any(char.IsAsciiLetter) &&
        part.All(c => char.IsAsciiLetter(c) || c is '-' or '\'');

    public string Search()
    {
        var names = Name.Split(' ');
        return $"/search forename \"{names[0]}\" surname \"{names[1]}\" JA EN FR DE";
    }
}

internal sealed class DeliveryFriendAttempt
{
    public static bool Verified(bool optedIn, DateTimeOffset now, DateTimeOffset seen,
        string account, string character, string content, string rosterAccount, string expectedCharacter,
        string rosterContent, string pinnedContent) =>
        optedIn && (now-seen).TotalSeconds is >= -3 and < 12 &&
        !string.IsNullOrEmpty(account) && account == rosterAccount &&
        !string.IsNullOrEmpty(character) && character == expectedCharacter &&
        ulong.TryParse(content, out var id) && id != 0 && content == rosterContent &&
        (string.IsNullOrEmpty(pinnedContent) || pinnedContent == content);

    private DateTimeOffset ready, searchUntil, confirmUntil, waitUntil;
    private bool refreshed, existingRequest;
    public bool Done { get; private set; }
    public bool Searched => searchUntil != default;
    public bool Submitted => confirmUntil != default;
    public void Stop() => Done = true;

    // Never block a World visit or the resident's own travel while waiting
    // for the visiting client. Search once, then allow an in-person match.
    public DeliveryFriendAction Step(DateTimeOffset now, DeliveryFriendState state, bool visitor,
        bool inPerson, bool searchMatch, bool canSearch)
    {
        if (Done || state is DeliveryFriendState.Friends or DeliveryFriendState.Unavailable)
            return Finish();
        if (Submitted)
        {
            if (now >= confirmUntil) return Finish();
            if (!refreshed && now >= ready) return Refresh();
            return DeliveryFriendAction.Wait;
        }
        if (state == DeliveryFriendState.Pending)
        {
            if (!visitor) return Submit(now, DeliveryFriendAction.Accept);
            existingRequest = true;
            return AwaitPartner(now);
        }
        // A disappearing pending row can be a refusal. Do not send again.
        if (existingRequest) return Finish();
        if (!refreshed)
        {
            ready = now.AddSeconds(1.5);
            return Refresh();
        }
        if (!visitor && !inPerson) return DeliveryFriendAction.Continue;
        if (now < ready) return DeliveryFriendAction.Wait;
        if (!visitor) return AwaitPartner(now);
        if (inPerson || Searched && now < searchUntil && searchMatch)
            return Submit(now, DeliveryFriendAction.Invite);
        if (!Searched && canSearch)
        {
            searchUntil = now.AddSeconds(5);
            return DeliveryFriendAction.Search;
        }
        return now < searchUntil ? DeliveryFriendAction.Wait : DeliveryFriendAction.Continue;
    }

    private DeliveryFriendAction AwaitPartner(DateTimeOffset now)
    {
        if (waitUntil == default) waitUntil = now.AddSeconds(7);
        return now < waitUntil ? DeliveryFriendAction.Wait : DeliveryFriendAction.Continue;
    }

    private DeliveryFriendAction Refresh()
    {
        refreshed = true;
        return DeliveryFriendAction.Refresh;
    }

    private DeliveryFriendAction Submit(DateTimeOffset now, DeliveryFriendAction action)
    {
        ready = now.AddSeconds(3);
        confirmUntil = now.AddSeconds(9);
        refreshed = false;
        return action;
    }

    private DeliveryFriendAction Finish()
    {
        Stop();
        return DeliveryFriendAction.Continue;
    }
}
