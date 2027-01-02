namespace EquinoxCompanion;

// Hook setup can take longer than the entire Escape pulse. Measure the pulse
// from successful activation and bound failed setup separately for each movie.
internal sealed class WorkshopEscapeRetry
{
    private DateTimeOffset next;
    internal int Pulses { get; private set; }
    internal int Failures { get; private set; }

    internal bool Ready(DateTimeOffset now)=>Pulses<3 && Failures<3 && now>=next;

    internal void Failed(DateTimeOffset now,bool transient)
    {
        Failures++;
        next=transient && Failures<3 ? now.AddMilliseconds(500*Failures) : DateTimeOffset.MaxValue;
    }

    internal DateTimeOffset Armed(DateTimeOffset now)
    {
        Pulses++;
        next=now.AddSeconds(2);
        return now.AddMilliseconds(250);
    }

    internal void Reset(){Pulses=Failures=0;next=default;}
}

// When the quest scene observer could not start, a completed workshop phase and
// the exact station option we just selected can identify this one movie.
internal sealed class WorkshopProductionScene
{
    private readonly WorkshopQueueSave queue;
    private readonly WorkshopPhase phase;
    private readonly int completed;
    private readonly uint territory,world;
    private readonly ulong character;
    private readonly string house,identity;
    private readonly DateTimeOffset selected;
    internal string Choice {get;}
    internal bool JobRejected {get;private set;}
    internal bool Retried {get;}

    private WorkshopProductionScene(WorkshopQueueSave q,WorkshopPhase p,uint zone,DateTimeOffset now,string choice,bool retried)
    {
        Choice=choice;Retried=retried;
        queue=q;phase=p;territory=zone;selected=now;completed=q.Completed;
        character=q.Character;world=q.World;house=q.House;
        identity=$"production {p.ItemId} phase {p.Phase+1} project {completed+1}";
    }

    internal static WorkshopProductionScene? Arm(WorkshopQueueSave q,WorkshopPhase? p,uint zone,string choice,DateTimeOffset now,bool retried=false)
    {
        if(zone==0||q.Character==0||q.World==0||string.IsNullOrWhiteSpace(q.House)||q.Completed<0||
           p==null||!WorkshopPolicy.Valid(p)||p.Rows.Any(r=>r.RemainingSets!=0)||
           WorkshopPolicy.Next(q) is not {} next||next.ItemId!=p.ItemId)return null;
        if(!MatchesChoice(p,next.Name,choice))return null;
        return new(q,p,zone,now,choice,retried);
    }

    internal static bool MatchesChoice(WorkshopPhase p,string name,string choice)
    {
        var action="Advance to the next phase of production.";
        if(p.Phase+1==p.TotalPhases)
        {
            action=$"Complete the construction of the {name}.";
            if(p.ResultSingular.Length>0 && !choice.StartsWith(action,StringComparison.OrdinalIgnoreCase))
                action=$"Complete the construction of the {p.ResultSingular}.";
        }
        if(!choice.StartsWith(action,StringComparison.OrdinalIgnoreCase))return false;
        var suffix=choice[action.Length..];
        const string prefix=" (Quality: ",end="/100)";
        if(suffix.Length!=0){
            if(!suffix.StartsWith(prefix,StringComparison.Ordinal)||!suffix.EndsWith(end,StringComparison.Ordinal))return false;
            var digits=suffix.AsSpan(prefix.Length,suffix.Length-prefix.Length-end.Length);
            if(digits.Length is <1 or >3||!int.TryParse(digits,System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,out int quality)||quality>100)return false;
        }
        return true;
    }

    internal bool Matches(WorkshopQueueSave? current,WorkshopPhase? before,uint zone)=>
        zone==territory && ReferenceEquals(queue,current) && ReferenceEquals(phase,before) &&
        queue.Completed==completed && queue.Character==character && queue.World==world && queue.House==house &&
        WorkshopPolicy.Next(queue)?.ItemId==phase.ItemId;

    // Only an explicit refusal of our phase command allows a replay. A closed
    // menu, a slow movie, or a gearset warning do not authorize another click.
    internal bool ObserveJobError(string message,DateTimeOffset now)
    {
        if(JobRejected || now<selected || now-selected>TimeSpan.FromSeconds(5) ||
           message.Trim()!="Unable to execute command. You must be a Disciple of the Hand.")return false;
        return JobRejected=true;
    }

    internal string Identity(WorkshopQueueSave? current,WorkshopPhase? before,uint zone,DateTimeOffset now)=>
        now>=selected && now-selected<=TimeSpan.FromSeconds(10) && Matches(current,before,zone)?identity:"";
}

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
