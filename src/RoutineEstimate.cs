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

    internal static object Summary(Dictionary<string,VisitSample[]> history,long stamp)
    {
        // Export timing evidence without adding owner identifiers to reports.
        return history.Select(p=>{
            var key=p.Key.Split('/');
            var activeSeconds=(p.Value??[]).Where(s=>Recent(s,stamp)).TakeLast(Window).Select(s=>s.Seconds).ToArray();
            return new {kind=key[0],units=key[^1],activeSeconds};
        }).Where(group=>group.activeSeconds.Length>0).ToArray();
    }

    // Compare only the same kind of trip and the same workload. Limit each
    // character/FC to three readings so a busy main cannot dominate the fleet.
    internal static Dictionary<(string Kind,int Units),double> Comparable(
        Dictionary<string,VisitSample[]> history,long stamp)
    {
        var groups=new Dictionary<(string Kind,int Units),List<int>>();
        foreach(var (key,samples) in history){
            int split=key.IndexOf('/'),end=key.LastIndexOf('/');
            if(samples==null || split<=0 || end<=split+1 || !int.TryParse(key.AsSpan(end+1),out int units) || units<=0)continue;
            var bucket=(key[..split],units);
            if(!groups.TryGetValue(bucket,out var values))groups[bucket]=values=[];
            values.AddRange(samples.Where(s=>Recent(s,stamp)).TakeLast(3).Select(s=>s.Seconds));
        }
        var estimates=new Dictionary<(string Kind,int Units),double>();
        foreach(var (key,times) in groups){
            int n=times.Count;
            if(n<5)continue;
            times.Sort();
            // With highly variable travel, wait for this run's actual pace.
            if(times[3*n/4]>1.6*times[n/4])continue;
            estimates[key]=(times[(n-1)/2]+times[n/2])/2d;
        }
        return estimates;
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
    internal int ComparableVisits {get;private set;}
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
        ComparableVisits=0;
        Dictionary<(string Kind,int Units),double>? similar=null;
        bool unknown=false;
        for(int i=0;i<pending.Count;i++)
        {
            var visit=pending[i];
            var typical=VisitHistory.Typical(history,visit,stamp);
            double? estimate=typical.Seconds;
            if(i==0)samples=typical.Count;
            if(estimate!=null)matched++;
            else if(i==0 && localSeconds!=null)estimate=localSeconds;
            else if(visit.Units>0 && !string.IsNullOrEmpty(visit.Id) &&
                (similar??=VisitHistory.Comparable(history,stamp)).TryGetValue((visit.Kind,visit.Units),out double median)){
                estimate=median;
                ComparableVisits++;
            }
            else if(units>0 && visit.Units>0)estimate=measured*visit.Units/units;
            if(estimate==null){unknown=true;continue;}
            double spent=i==0 && Current!=null?Active-boundary:0;
            total+=Math.Max(0,estimate.Value-spent);
        }
        return (pending.Count==0 || unknown?null:total,matched,samples);
    }
}

// One clock per live operation. Elapsed time does not require a predictable
// amount of work. Only advances in a confirmed counter can teach a pace.
internal sealed class WorkflowClock(DateTimeOffset started,object? identity)
{
    internal readonly object? Identity=identity;
    private DateTimeOffset last=started,nextRead;
    private double boundary;
    private readonly Queue<double> times=new();
    private bool initialized;
    internal double Active {get;private set;}
    internal double Breaks {get;private set;}
    internal int Done {get;private set;}
    internal int Total {get;private set;}
    internal string Phase {get;private set;}="";
    internal string Pause {get;private set;}="";
    internal double? Left {get;private set;}
    internal (string Units,string Time,string Detail,string Extra)? Reading;

    internal void Sample(DateTimeOffset now,string name,string pause="",int done=0,int total=0,
        string unit="step",string phase="",bool skip=false)
    {
        if(now<last)return;
        double dt=(now-last).TotalSeconds;
        if(Pause.Length==0)Active+=dt;
        else Breaks+=dt;
        last=now;
        total=Math.Max(0,total);
        done=Math.Clamp(done,0,total);
        bool changed=done!=Done || total!=Total || pause!=Pause || phase!=Phase;
        if(!initialized || done<Done || total==0 || Total==0){
            times.Clear();
            boundary=Active;
        }else if(done>Done){
            double seconds=Active-boundary;
            if(!skip && Done+1==done && seconds>=1 && Pause=="" && pause==""){
                if(times.Count==9)times.Dequeue();
                times.Enqueue(seconds);
            }
            boundary=Active;
        }
        initialized=true;
        Done=done;Total=total;Phase=phase;Pause=pause;
        if(!changed && now<nextRead)return;
        nextRead=now.AddSeconds(1);
        int pending=total-done;
        Left=null;
        if(pending>0 && times.Count>0 && (times.Count>=2 || times.Peek()>=10)){
            var sorted=times.Order().ToArray();
            double typical=(sorted[(sorted.Length-1)/2]+sorted[sorted.Length/2])/2;
            double eta=typical*(pending-1)+Math.Max(0,typical-(Active-boundary));
            if(eta>0 && eta<31536000)Left=eta;
        }
        string working=WorkshopEstimate.Duration(Math.Floor(Active),true)+" active";
        string paused=WorkshopEstimate.Duration(Math.Floor(Breaks),true)+" paused";
        string count=total>0?$"{done}/{total} {unit}"+(total==1?"":"s"):"";
        string state=phase!=""?phase:count!=""?count:"Elapsed time";
        string detail=name+(count!=""?" · "+count:"")+(phase!=""?" · "+phase:"")+" · "+working+" · "+paused;
        string time=working,extra=Breaks>=1?paused:"";
        if(pause!=""){
            detail+="\nPaused · "+pause;
            time="Paused";extra=working;
        }else if(Left is double secondsLeft){
            time="~"+WorkshopEstimate.Duration(secondsLeft,true)+" left";extra=working;
            detail+="\n"+time+" at this run’s pace · "+times.Count+" timed "+unit+(times.Count==1?"":"s")+".";
        }else if(pending>0)detail+="\nWaiting for enough completed work to estimate time left.";
        Reading=(state,time,detail,extra);
    }
}
