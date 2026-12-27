namespace EquinoxCompanion;

[Flags]
internal enum GatheringSignals
{
    None=0, Gathering=1, Swing=2, Fishing=4, Window=8, Collectable=16, Spearfishing=32,
    Casting=64, MountTransition=128
}

// The draw, action and target states change on different frames. Remember the
// actual point across those changes, including a cleared or replaced target.
internal sealed class GatheringHandoff
{
    internal static bool CanRestore(ulong pausedFor,ulong current,bool occupied,bool ventures,bool fleet) =>
        pausedFor!=0 && pausedFor==current && !occupied && !ventures && !fleet;

    private const GatheringSignals Work=GatheringSignals.Gathering|GatheringSignals.Swing|
        GatheringSignals.Fishing|GatheringSignals.Window|GatheringSignals.Collectable|GatheringSignals.Spearfishing;
    private static readonly TimeSpan Settle=TimeSpan.FromMilliseconds(1250);
    private DateTimeOffset? quietSince;
    private DateTimeOffset lastSample;
    private bool settling,pointPresent;
    internal ulong Owner { get; private set; }
    internal uint Territory { get; private set; }
    internal ulong Point { get; private set; }
    internal GatheringSignals Signals { get; private set; }
    internal bool Working=>(Signals&Work)!=0;
    internal bool Active=>Working || pointPresent;
    internal bool Holding=>Active || Signals!=GatheringSignals.None || settling;
    internal bool NeedsPause { get; private set; }
    internal bool ConfirmPause { get; private set; }
    internal bool CanPause(DateTimeOffset now)=>Owner!=0 && !Holding && quietSince is {} since &&
        now>=since+Settle && now>=lastSample && now-lastSample<=TimeSpan.FromMilliseconds(500);

    internal void Observe(ulong owner,uint territory,DateTimeOffset now,GatheringSignals signals,
        ulong currentPoint,bool previousPointPresent)
    {
        if(owner!=Owner || territory!=Territory || owner==0)
        {
            Owner=owner;Territory=territory;Point=0;
            quietSince=null;settling=false;Released();
        }
        if(now<lastSample || now-lastSample>TimeSpan.FromSeconds(2))quietSince=null;
        lastSample=now;
        Signals=signals;
        pointPresent=Point!=0 && previousPointPresent;
        // Selecting a gathering point while idle does not mean the player is using it.
        if(Working && !pointPresent && currentPoint!=0)
        {
            Point=currentPoint;
            pointPresent=true;
        }
        if(Active || Signals!=GatheringSignals.None)
        {
            quietSince=null;
            settling=true;
            return;
        }
        quietSince??=now;
        // Keep the identity through a brief object-table miss or a Revisit.
        if(now-quietSince.Value>=Settle){settling=false;Point=0;}
    }

    // GBR can abandon a node that is still visible if its inventory fills.
    // Only release that object once all gathering windows and actions are idle.
    internal void FullInventoryStop(DateTimeOffset now)
    {
        if(Signals!=GatheringSignals.None || !pointPresent)return;
        Point=0;pointPresent=false;quietSince=now;settling=true;
    }
    internal void Paused(DateTimeOffset now)
    {
        // A node interaction may have already been sent to the server.
        quietSince=now;
        settling=true;
        NeedsPause=false;
        ConfirmPause=true;
    }
    internal bool ShouldFinish(ulong resumeOwner,bool departurePending,bool confirmationOpen)=>
        Working && Owner!=0 && Owner==resumeOwner && departurePending && !confirmationOpen;
    internal void FinishingNode(){NeedsPause=true;ConfirmPause=false;}
    internal void Released(){NeedsPause=false;ConfirmPause=false;}
}
