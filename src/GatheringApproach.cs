using System.Collections;
using System.Numerics;
using System.Reflection;
using R=EquinoxCompanion.GatherEstimateReader;

namespace EquinoxCompanion;

// A scheduled departure owns just one approach. GBR can already be pathing
// to a second node when the last swing of the first one settles.
internal sealed class GatheringApproach
{
    internal readonly record struct Sample(bool Moving,string Timed,string Status);
    private ulong owner;
    private DateTimeOffset polled,progress,absent;
    private Vector3 origin;
    private uint zone;
    private bool handled,armed;
    private string target="";
    internal string Reason {get;private set;}="";
    internal string Status {get;private set;}="";
    internal void Clear()
    {
        owner=0;handled=armed=false;target=Reason=Status="";polled=progress=absent=default;
    }
    internal void Engaged(ulong player,DateTimeOffset now)
    {
        if(owner!=player){Clear();owner=player;}
        armed=true;
        Interaction(player,now);
    }
    // Sampling a swing is cheap and independent of the slower scheduler.
    internal void Interaction(ulong player,DateTimeOffset now)
    {
        if(player==0 || owner!=player || !armed)return;
        handled=true;progress=now;polled=now;
    }
    internal string? Wait(ulong player,uint territory,Vector3 position,DateTimeOffset now,Sample sample)
    {
        if(player==0 || player!=owner || now<polled || now-polled>TimeSpan.FromSeconds(15)){
            Clear();
            if(player==0)return null;
            owner=player;
        }
        polled=now;
        Status=sample.Status;
        bool timed=sample.Timed.Length!=0;
        if(!armed){
            if(!timed && !sample.Moving)return null;
            armed=true;origin=position;zone=territory;progress=now;
        }
        if(zone!=territory || Vector3.DistanceSquared(position,origin)>=1){
            progress=now;origin=position;zone=territory;
        }
        if(timed && sample.Timed!=target){
            target=sample.Timed;
            progress=now;
        }
        // No second ordinary approach, even if GBR immediately moves again.
        // An open, unvisited timed target can still take precedence.
        if(handled && !timed){Reason="";return null;}
        if(!sample.Moving && !timed){
            if(absent==default)absent=now;
            // Dismounts, path recalculations and opening the gathering window
            // have short gaps with no destination and no condition flags.
            if(now-absent>=TimeSpan.FromSeconds(4)){handled=true;Reason="";return null;}
        }else absent=default;
        // A stale destination cannot block a whole night. This releases
        // only the approach, never an open node, a swing or a transition.
        if(now-progress>=TimeSpan.FromMinutes(timed?7:3)){
            handled=true;Reason="";return null;
        }
        return Reason=timed?"GatherBuddy · waiting for the timed node · "+sample.Timed:
            "GatherBuddy · finishing the node already on the way";
    }

    // Read the optional plugin's own chosen destination and pending targets.
    // No list refresh, node selection, task callbacks or navigation commands.
    internal static Sample Read(object engine)
    {
        string status=R.Member(engine,"AutoStatus")?.ToString()??"";
        bool approach=status.StartsWith("Moving to ",StringComparison.OrdinalIgnoreCase) ||
            status.StartsWith("Generating path",StringComparison.OrdinalIgnoreCase) ||
            status.StartsWith("Waiting for GP",StringComparison.OrdinalIgnoreCase) ||
            status.StartsWith("Waiting for map marker",StringComparison.OrdinalIgnoreCase) ||
            status.StartsWith("Waiting for node",StringComparison.OrdinalIgnoreCase) ||
            status.StartsWith("Teleporting",StringComparison.OrdinalIgnoreCase) ||
            status.StartsWith("Dismounting",StringComparison.OrdinalIgnoreCase) ||
            status.StartsWith("Mounting",StringComparison.OrdinalIgnoreCase) ||
            status.StartsWith("Interacting",StringComparison.OrdinalIgnoreCase);
        string timed="";
        try{
            if(R.Member(engine,"CurrentDestination") is Vector3 destination && destination!=Vector3.Zero &&
                !status.StartsWith("Idle",StringComparison.OrdinalIgnoreCase) &&
                !status.StartsWith("No available",StringComparison.OrdinalIgnoreCase))approach=true;
            if(R.Member(engine,"_activeItemList") is IEnumerable active){
                const BindingFlags flags=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
                var clock=engine.GetType().GetProperty("AdjustedServerTime",flags)?.GetValue(null)
                    ??R.Member(active,"_lastUpdateTime");
                var visited=R.Member(active,"DebugVisitedTimedLocations") as IDictionary;
                if(clock!=null)foreach(var candidate in active){
                    if(candidate==null || R.Member(candidate,"Node") is not {} node)continue;
                    var kind=R.Member(node,"NodeType")?.ToString();
                    if(kind is not ("Legendary" or "Unspoiled" or "Ephemeral" or "Clouded") ||
                        visited?.Contains(node)==true || kind=="Clouded" && R.Member(active,"IsCloudedNodeConsumed") is true ||
                        R.Member(candidate,"Time") is not {} time)continue;
                    // An ephemeral node may keep respawning for the whole
                    // window. Protect one trip without waiting for the window to end.
                    if(kind is "Ephemeral" or "Clouded"){
                        if(candidate.Equals(R.Member(active,"_currentItem")))approach=true;
                        continue;
                    }
                    var check=time.GetType().GetMethod("InRange",new[]{clock.GetType()});
                    if(check?.Invoke(time,[clock]) is not true)continue;
                    var item=R.Member(candidate,"Item");
                    var id=item==null?null:R.Member(item,"ItemId");
                    timed=id==null?kind:kind+" #"+id;
                    break;
                }
            }
        }catch(Exception){ /* Optional GBR members change across versions. Keep the visible status fallback. */ }
        return new(approach,timed,status);
    }
}
