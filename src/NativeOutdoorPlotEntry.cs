using System.Numerics;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private void WalkOutdoorPlotEntry(OutdoorPlotEntry entry,DateTimeOffset now)
    {
        if(Objects.LocalPlayer is not {} player)return;
        if (entry.ForwardDistanceReached(player.Position))
        {
            if (entry.ForwardFinishedAt == null)
            {
                StopIndependentWalk("Forward plot entry complete");
                entry.ForwardFinishedAt = now;
            }
            if (now - entry.ForwardFinishedAt.Value < TimeSpan.FromSeconds(3)) return;
            throw new InvalidOperationException("Walked 12 yalms forward without confirming the requested plot.");
        }
        var goal=entry.Goal??entry.Next(player.Position);
        if(entry.GeometryRoute){
            if(IndependentWalk(goal,.4f,now,allowFlight:false,directDistance:3,geometryOnly:true))
                throw new InvalidOperationException("Reached the yard destination without confirming the requested plot boundary.");
            return;
        }
        // Prepare the following checked segment before the current one ends.
        // Keep the existing path and input lease instead of stop/start per step.
        if(!entry.FinishingEntry&&entry.Steps<6&&independentPath is {Length:>1}&&independentSearch==null&&
            Vector3.Distance(independentGoal,goal)<.1f&&Vector3.Distance(player.Position,goal)<1.2f){
            var end=goal;var next=end+entry.Direction*3;
            var continuation=VerifiedWalkingOpening.ShortDirect(independentCollision,end,next);
            if(continuation.Length>1){
                independentPath=independentPath.Concat(continuation.Skip(1)).ToArray();
                goal=independentGoal=entry.Next(end);independentArrived=false;
            }
        }
        if(!IndependentWalk(goal,.3f,now,allowFlight:false,directOnly:true))return;
        entry.Goal=null;
    }
}
