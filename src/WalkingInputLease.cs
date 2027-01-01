namespace EquinoxCompanion;
internal enum WalkingInputDecision { Inactive, Expired, Allowed }
// Refreshed only after all framework-thread checks and route work succeed.
internal sealed class WalkingInputLease
{
    public static bool CanSupplyGround(float left,float forward,float turn)=>
        float.IsFinite(left)&&float.IsFinite(forward)&&float.IsFinite(turn)&&left==0&&forward==0&&turn==0;
    public DateTimeOffset Until { get; private set; }
    // Only count time during an actual request to move. A route may have
    // been planning for seconds before the first input can be submitted.
    private DateTimeOffset requestedSince;
    public void Arm(DateTimeOffset readyAt)=>Arm(readyAt,true);
    public void Arm(DateTimeOffset readyAt,bool moving)
    {
        Until=readyAt.AddMilliseconds(180);
        if(!moving)requestedSince=default;
        else if(requestedSince==default)requestedSince=readyAt;
    }
    internal void ArmRetreat(DateTimeOffset readyAt)
    {
        Arm(readyAt);
        Until=readyAt.AddMilliseconds(75);
    }
    public void Revoke(){Until=requestedSince=default;}
    public bool Stalled(DateTimeOffset now,DateTimeOffset progressAt,bool delivered)=>
        requestedSince!=default && now-(progressAt>requestedSince?progressAt:requestedSince)>
            TimeSpan.FromSeconds(delivered?1.5:4);
    public WalkingInputDecision Check(DateTimeOffset now)=>Until==default?WalkingInputDecision.Inactive:
        now>=Until?WalkingInputDecision.Expired:WalkingInputDecision.Allowed;
}

// Yield to native/other-plugin input without abandoning a valid route on one frame.
internal sealed class WalkingInputYield
{
    private DateTimeOffset since,until;
    public void Conflict(DateTimeOffset now){if(since==default)since=now;until=now.AddMilliseconds(500);}
    public bool Waiting(DateTimeOffset now)=>now<until;
    public bool Expired(DateTimeOffset now)=>Waiting(now)&&since!=default&&now-since>=TimeSpan.FromSeconds(30);
    public void Clear(){since=until=default;}
}
