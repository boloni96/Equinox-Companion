namespace EquinoxCompanion;

// Goals in GBR are absolute stock counts. Never rebuild the buffered order
// or take a second snapshot of pre-gather stock when resuming the same load.
internal sealed class WorkshopGatherRecovery
{
    internal sealed record Shortage(uint Id,long Left,bool Workshop);
    internal static Shortage[] Missing(GatherEstimateReader.Target[] goals,
        IReadOnlyDictionary<uint,uint> other,Func<GatherEstimateReader.Target,long> count)
    {
        if(goals.Length==0)throw new InvalidOperationException("GatherBuddy has no verified targets.");
        var missing=new List<Shortage>();
        foreach(var row in goals)
        {
            long have=count(row);
            if(have<0 || row.Id==0 || row.Goal==0 || other.GetValueOrDefault(row.Id)>row.Goal)
                throw new InvalidOperationException("Check the current GatherBuddy targets and inventory counts.");
            if(have<row.Goal)missing.Add(new(row.Id,row.Goal-have,row.Goal>other.GetValueOrDefault(row.Id)));
        }
        return missing.OrderBy(m=>m.Id).ToArray();
    }

    internal static bool RequestedStop(string reason)=>new[]{"manual","paused","by user","by the user",
        "cancelled","canceled","by you","user stop"}.Any(w=>reason.Contains(w,StringComparison.OrdinalIgnoreCase));

    internal static bool Eligible(bool automatic,bool ownsList,bool storageBlocked,string reason,Shortage[] missing)=>
        automatic && ownsList && !storageBlocked && !RequestedStop(reason) && missing.Any(m=>m.Workshop);

    internal int Attempts {get;private set;}
    private long best=long.MaxValue;
    private int consecutive;
    private Shortage[]? previous;
    internal void ResetSample()=>previous=null;
    internal enum Decision { Wait, Restart, Pause }
    internal Decision Check(Shortage[] missing,TimeSpan idle)
    {
        // Require two agreeing inventory samples, including after a handoff.
        bool stable=previous!=null && previous.SequenceEqual(missing);
        previous=missing;
        if(!stable || idle<TimeSpan.FromSeconds(5))return Decision.Wait;
        long left=missing.Where(m=>m.Workshop).Sum(m=>m.Left);
        if(left<=0)return Decision.Pause;
        if(left<best){best=left;consecutive=0;}
        if(consecutive>=3 || Attempts>=12)return Decision.Pause;
        int delay=consecutive switch{0=>5,1=>15,_=>30};
        if(idle<TimeSpan.FromSeconds(delay))return Decision.Wait;
        Attempts++;
        consecutive++;
        ResetSample();
        return Decision.Restart;
    }
}

// A short, read-only window after a confirmed native move. Callers retain
// the same immutable request, pass and receipts until counts reconcile.
internal sealed class WorkshopReceiptRecheck
{
    private DateTimeOffset? since;
    internal bool Waiting=>since.HasValue;
    internal bool Ready(bool matches,DateTimeOffset now,string error)
    {
        if(matches){since=null;return true;}
        since??=now;
        if(now-since.Value>=TimeSpan.FromSeconds(8))throw new InvalidOperationException(error);
        return false;
    }
}
