namespace EquinoxCompanion;

// A run owns its actions. These clocks never invoke a callback or infer that
// an unacknowledged action succeeded. Polls and heartbeats are not progress.
internal sealed class WorkflowRecovery
{
    private sealed record State(string Key, DateTimeOffset Since, DateTimeOffset Reported);
    private readonly Dictionary<string,State> states=new();
    private readonly Queue<RoutineStatusEntry> incidents=new();
    internal RoutineStatusEntry[] History=>incidents.ToArray();
    internal void Record(DateTimeOffset now,string name,string action)
    {
        while(incidents.Count>=128)incidents.Dequeue();
        incidents.Enqueue(new(now,name,true,action));
    }
    internal TimeSpan Observe(DateTimeOffset now,string name,bool active,string key,string? detail=null)
    {
        if(!active){states.Remove(name);return TimeSpan.Zero;}
        if(!states.TryGetValue(name,out var previous)||previous.Key!=key||now<previous.Since)
        {
            states[name]=new(key,now,now);
            return TimeSpan.Zero;
        }
        var age=now-previous.Since;
        if(age.TotalSeconds>=90 && (now-previous.Reported).TotalSeconds>=90)
        {
            Record(now,name,$"{(int)age.TotalSeconds}s without a new checkpoint · {detail??key}");
            states[name]=previous with{Reported=now};
        }
        return age;
    }
    internal static string Phase(string? message)
    {
        if(string.IsNullOrWhiteSpace(message))return "";
        // Ignore countdowns and distance readings. Keep the named task and step.
        int first=message.AsSpan().IndexOfAnyInRange('0','9');
        return first<0?message:message[..first].TrimEnd();
    }
    internal static bool MayReroute(bool ready,bool started,int armed,int baselines,int receipts,
        bool trading,bool changingWorld,bool manualPause)=>ready&&!started&&armed==0&&baselines==0&&receipts==0&&
        !trading&&!changingWorld&&!manualPause;
}
