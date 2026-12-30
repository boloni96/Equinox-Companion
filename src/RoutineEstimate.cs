namespace EquinoxCompanion;

// The history is local to this installation. Replace each array on write so
// an in-flight configuration snapshot can safely retain its copy.
public readonly record struct VisitSample(long At,int Seconds);

internal readonly record struct TimedVisit(string Kind,string Id,int Units)
{
    internal string Key=>$"{Kind}/{Id}/{Units}";
}

internal static class VisitHistory
{
    internal const int Minimum=3, Window=9, MaxGroups=512;
    private static bool Recent(VisitSample sample,long stamp)=>
        sample.Seconds is >=5 and <=1800 && sample.At<=stamp && sample.At>=stamp-28*86400;

    internal static bool Record(Dictionary<string,VisitSample[]> history,TimedVisit visit,double duration,long stamp)
    {
        if(visit.Units<=0 || string.IsNullOrEmpty(visit.Id) || !double.IsFinite(duration) || duration is <5 or >1800)
            return false;
        var key=visit.Key;
        var prior=history.GetValueOrDefault(key)??[];
        history[key]=[..prior.Where(s=>Recent(s,stamp)).TakeLast(Window-1),new(stamp,(int)Math.Round(duration))];
        if(history.Count>MaxGroups)
            foreach(var old in history.OrderByDescending(p=>p.Value?.LastOrDefault().At??0).Skip(MaxGroups).ToArray())
                history.Remove(old.Key);
        return true;
    }

    internal static (double? Seconds,int Count) Typical(Dictionary<string,VisitSample[]> history,TimedVisit visit,long stamp)
    {
        if(visit.Units<=0 || history.GetValueOrDefault(visit.Key) is not {} samples)return (null,0);
        var times=samples.Where(s=>Recent(s,stamp)).TakeLast(Window).Select(s=>s.Seconds).Order().ToArray();
        int n=times.Length;
        return (n<Minimum?null:(times[(n-1)/2]+times[n/2])/2d,n);
    }
}

// One instance per run, including the whole character-switch sequence. Only
// successful visits provide a pace. A skip discards the current measurement.
internal sealed class RoutineEstimate(DateTimeOffset start)
{
    private DateTimeOffset last=start;
    private double boundary,measured;
    private int units;
    private readonly HashSet<string> confirmedIds=[];
    private double firstReceipt,lastReceipt;
    internal int Confirmed=>confirmedIds.Count;
    internal double Active {get;private set;}
    internal double Breaks {get;private set;}
    internal string Pause {get;private set;}="";
    internal TimedVisit? Current {get;private set;}
    internal double VisitSeconds=>Active-boundary;
    internal DateTimeOffset Refresh;
    internal (string Units,string Time,string Detail,string Extra)? Reading;

    internal void Tick(DateTimeOffset now,string pause="")
    {
        if(now<last)return;
        double delta=(now-last).TotalSeconds;
        if(Pause=="")Active+=delta;
        else Breaks+=delta;
        last=now;
        if(Pause!=pause)Refresh=default;
        Pause=pause;
    }

    internal void Begin(TimedVisit visit,DateTimeOffset now)
    {
        if(Current.HasValue)return;
        Tick(now,Pause);
        Current=visit;
        boundary=Active;
        Refresh=default;
    }

    // A collection and its reassignment are one retainer. Ignore duplicates,
    // unfinished menu actions and updates received after a skip.
    internal void Confirm(string id,DateTimeOffset now)
    {
        if(Current==null || now<last || string.IsNullOrEmpty(id) || !confirmedIds.Add(id))return;
        Tick(now,Pause);
        if(Confirmed==1)firstReceipt=VisitSeconds;
        lastReceipt=VisitSeconds;
        Refresh=default;
    }

    internal double? ProjectVisit(int expected)
    {
        if(Confirmed==0 || Confirmed>=expected || lastReceipt<5)return null;
        // Keep initial travel/login out of the per-retainer or per-sub rate.
        if(Confirmed==1)return expected==2?2*firstReceipt:null;
        return lastReceipt+(lastReceipt-firstReceipt)*(expected-Confirmed)/(Confirmed-1);
    }

    internal void Discard()
    {
        confirmedIds.Clear();
        firstReceipt=lastReceipt=0;
        Current=null;
        Refresh=default;
    }

    internal bool Finish(Dictionary<string,VisitSample[]> history,DateTimeOffset now,int confirmed)
    {
        Tick(now);
        var current=Current;
        Discard();
        if(current is not {} visit || confirmed<=0)return false;
        double seconds=Active-boundary;
        if(!VisitHistory.Record(history,visit with{Units=confirmed},seconds,now.ToUnixTimeSeconds()))return false;
        measured+=seconds;
        units+=confirmed;
        return true;
    }

    internal (double? Seconds,int Matched,int Samples) Forecast(Dictionary<string,VisitSample[]> history,
        IReadOnlyList<TimedVisit> pending,long stamp,double? localSeconds=null)
    {
        double total=0;
        int matched=0,samples=0;
        bool unknown=false;
        for(int i=0;i<pending.Count;i++)
        {
            var visit=pending[i];
            var typical=VisitHistory.Typical(history,visit,stamp);
            double? estimate=typical.Seconds;
            if(i==0)samples=typical.Count;
            if(estimate!=null)matched++;
            else if(i==0 && localSeconds!=null)estimate=localSeconds;
            else if(units>0 && visit.Units>0)estimate=measured*visit.Units/units;
            if(estimate==null){unknown=true;continue;}
            double spent=i==0 && Current!=null?Active-boundary:0;
            total+=Math.Max(0,estimate.Value-spent);
        }
        return (pending.Count==0 || unknown?null:total,matched,samples);
    }
}
