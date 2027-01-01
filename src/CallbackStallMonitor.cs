namespace EquinoxCompanion;

// Observe elapsed time from a worker. Only the framework thread touches
// ImGui or game services. A normal frame never creates a task or writes a log.
internal sealed class CallbackStallMonitor : IDisposable
{
    internal const int ThresholdMs=5000;
    private readonly Action<string> record;
    private readonly Func<string> context;
    private readonly System.Threading.Timer timer;
    private long entered,reported;
    private int active;
    private volatile bool disposed;

    internal CallbackStallMonitor(Action<string> record,Func<string> context)
    {
        this.record=record;
        this.context=context;
        timer=new System.Threading.Timer(static state=>((CallbackStallMonitor)state!).Poll(),this,1000,1000);
    }
    internal readonly struct Scope(CallbackStallMonitor owner) : IDisposable
    {
        public void Dispose()=>Volatile.Write(ref owner.active,0);
    }
    internal Scope Begin(bool drawing)
    {
        Volatile.Write(ref entered,Environment.TickCount64);
        Volatile.Write(ref active,drawing?1:2);
        return new(this);
    }
    internal static bool Due(int kind,long start,long previous,long now)=>
        kind!=0 && start!=previous && now>=start && now-start>=ThresholdMs;

    private void Poll()
    {
        try
        {
            int kind=Volatile.Read(ref active);
            long start=Volatile.Read(ref entered);
            if(disposed || !Due(kind,start,Volatile.Read(ref reported),Environment.TickCount64))return;
            var detail=context();
            if(disposed || kind!=Volatile.Read(ref active) || start!=Volatile.Read(ref entered) ||
                Interlocked.Exchange(ref reported,start)==start)return;
            record((kind==1?"Draw":"Update")+detail);
        }
        catch(Exception){ /* Diagnostics must not interrupt the client. */ }
    }
    public void Dispose(){disposed=true;timer.Dispose();}
}
