namespace EquinoxCompanion;

// Keep the original destination and the tour that owns it through a failed
// logout, full world, or delayed login. A retry must not log out a stranger.
internal sealed class FleetReturnRetry
{
    internal DateTimeOffset RetryAt { get; private set; }
    internal int Failures { get; private set; }
    private ulong source;

    internal void RememberSource(ulong id)
    {
        if (source == 0) source = id;
    }

    internal bool Allowed(ulong current, ulong origin, bool loaded, bool verifiedRoster,
        bool verifiedAccount, bool busy, DateTimeOffset now)
    {
        if (origin == 0 || !verifiedRoster || !verifiedAccount || busy || now < RetryAt) return false;
        // A title-screen recovery uses the account checks in the existing
        // login path. A live source must be the one we left or our origin.
        return !loaded || current != 0 && (current == origin || current == source);
    }

    internal void Defer(DateTimeOffset now)
    {
        Failures++;
        RetryAt = now.AddSeconds(Failures switch { 1 => 10, 2 => 30, 3 => 90, _ => 300 });
    }

    internal static bool CanRetryCraft(int retries,ulong owner,ulong active,uint originWorld,uint world,
        bool cancelled,bool displaced) =>
        retries==0 && owner!=0 && owner==active && originWorld!=0 && originWorld==world &&
        !cancelled && !displaced;
}

// Recomputing the nearest source from every footstep can bounce back and
// forth when a street bends. Pin the source until progress genuinely stalls.
internal sealed class HousingShardApproach
{
    private uint? pinned;
    private readonly HashSet<uint> failed = [];
    private DateTimeOffset lastProgress;
    private float bestDistance;
    internal bool Tried(uint id) => failed.Contains(id);
    internal uint? Source => pinned;

    internal bool Stalled(uint id, float distance, DateTimeOffset now)
    {
        if (pinned != id || bestDistance - distance >= 1.5f)
        {
            pinned = id;
            bestDistance = distance;
            lastProgress = now;
        }
        return now - lastProgress >= TimeSpan.FromSeconds(30);
    }

    internal void RetryInteraction(DateTimeOffset now) => lastProgress = now;

    internal bool Reject(uint id, bool fixedObject, bool submitted)
    {
        if (fixedObject || submitted || failed.Count >= 2 || !failed.Add(id)) return false;
        pinned = null;
        return true;
    }
}
