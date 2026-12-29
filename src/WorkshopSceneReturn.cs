namespace EquinoxCompanion;
// A production scene returning to gameplay is a transition receipt even when
// the game closes every station window. A missing menu alone is not a receipt.
internal sealed class WorkshopSceneReturn
{
    internal bool Seen { get; private set; }
    private DateTimeOffset? returnedAt;
    internal bool Observe(bool inScene,bool loading,DateTimeOffset now)
    {
        if(inScene){Seen=true;returnedAt=null;return false;}
        if(!Seen||loading){returnedAt=null;return false;}
        returnedAt??=now;
        return now-returnedAt.Value>=TimeSpan.FromMilliseconds(500);
    }
    internal void Reset(){Seen=false;returnedAt=null;}
}

// The production movie can end before the server will open the next materials
// window. This only retries opening the menu. It never retries a hand-in.
internal enum WorkshopRetryStep { None, Wait, Reopen, Stop }
internal sealed class WorkshopContributionRetry
{
    internal uint Project { get; private set; }
    internal int Retries { get; private set; }
    internal bool Pending => rejectedAt.HasValue;
    private DateTimeOffset? requestedAt, rejectedAt;

    internal void Reset()
    {
        Project = 0;
        Retries = 0;
        requestedAt = rejectedAt = null;
    }

    internal void Arm(uint project, DateTimeOffset now)
    {
        if (project != Project) Reset();
        Project = project;
        requestedAt = now;
        rejectedAt = null;
    }

    internal bool Observe(string message, DateTimeOffset now)
    {
        if (Project == 0 || requestedAt is not {} request || now < request ||
            now - request > TimeSpan.FromSeconds(5) ||
            message.Trim() != "Unable to execute command while project is being progressed.") return false;
        requestedAt = null; // Chat and error toast can describe the same refusal.
        rejectedAt = now;
        return true;
    }

    internal WorkshopRetryStep Check(DateTimeOffset now)
    {
        if (rejectedAt is not {} rejected) return WorkshopRetryStep.None;
        if (Retries >= 3) return WorkshopRetryStep.Stop;
        if (now < rejected.AddSeconds(2 << Retries)) return WorkshopRetryStep.Wait;
        rejectedAt = null;
        Retries++;
        return WorkshopRetryStep.Reopen;
    }
}
