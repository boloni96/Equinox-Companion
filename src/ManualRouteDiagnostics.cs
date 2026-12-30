using System.Numerics;
using Dalamud.Game.ClientState.Conditions;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record RouteContext(string Run, ulong Character, uint World, uint Territory,
        uint Quest, int Sequence, int Step, FollowTravelPosition Goal, FollowTravelPosition? Waypoint,
        string Status);
    private sealed record CorrectionPoint(DateTimeOffset At, FollowTravelPosition Position, bool Flying);
    private sealed class ManualSegment(RouteContext context, CorrectionPoint start)
    {
        public RouteContext Context { get; } = context;
        public List<CorrectionPoint> Points { get; } = [start];
        public CorrectionPoint Latest = start;
        public bool Truncated;
    }

    private readonly Queue<ManualSegment> manualSegments = new();
    private ManualSegment? currentManualSegment;
    private RouteContext? stoppedRoute;
    private DateTimeOffset stoppedRouteUntil, lastManualInput;
    private int manualSegmentCount;

    private RouteContext CurrentRouteContext(string status)
    {
        var path = FlightActive ? flightPath : independentPath;
        int index = FlightActive ? flightWaypoint : independentWaypoint;
        return new(independentNavigationRun, independentCharacter, Player.CurrentWorld.RowId, independentTerritory,
            independentQuestId, independentSequence, independentStep, FollowTravelPosition.From(independentGoal),
            path != null && index >= 0 && index < path.Length ? FollowTravelPosition.From(path[index]) : null, status);
    }

    private void RememberStoppedRoute(string reason)
    {
        stoppedRoute = CurrentRouteContext(reason);
        stoppedRouteUntil = DateTimeOffset.UtcNow.AddMinutes(2);
    }

    private bool RouteBeingNavigated => FlightActive || independentPath != null || independentSearch != null ||
            independentEntranceForward != null || independentRetryAt != default;

    // A paused batch can stay at the same stop while the player walks over
    // or finishes the dialogue. Keep the correction tied to that exact run.
    private bool PendingVentureWalk(RouteContext route)=>
        ventureRun is {CanGuideWalk:true,SteeringRoute:{} guided} && ReferenceEquals(guided,route) ||
        ventureRun is {Stage:VStage.Unlock,UnlockVisit:{} visit} && visit.BlockedWalk==route.Run &&
        visit.Quest==route.Quest && visit.BlockedSequence==route.Sequence && visit.RouteFailure!="" &&
        (OwnedVentureQuest==visit && visit.Recovery!=null || visit.Stopped=="Stopped: "+visit.RouteFailure);

    private void ObserveManualRoute(DateTimeOffset now)
    {
        bool navigating = RouteBeingNavigated;
        if (navigating || now > stoppedRouteUntil && (stoppedRoute==null || !PendingVentureWalk(stoppedRoute))) stoppedRoute = null;
        if ((!navigating && stoppedRoute == null) || !Player.IsLoaded || Objects.LocalPlayer is not {} player ||
            Player.ContentId != (stoppedRoute?.Character ?? independentCharacter) ||
            Client.TerritoryType != (stoppedRoute?.Territory ?? independentTerritory) ||
            (stoppedRoute != null && Player.CurrentWorld.RowId != stoppedRoute.World) ||
            Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] ||
            Conditions[ConditionFlag.InCombat] || Conditions[ConditionFlag.BoundByDuty])
        {
            currentManualSegment = null;
            stoppedRoute = null;
            return;
        }
        if (FollowStopTextEntryActive() || !FollowMovementKeysHeld())
        {
            if (now - lastManualInput > TimeSpan.FromMilliseconds(600)) currentManualSegment = null;
            return;
        }
        var run = stoppedRoute?.Run ?? independentNavigationRun;
        var position = player.Position;
        bool flying = Conditions[ConditionFlag.InFlight];
        var segment = currentManualSegment;
        if (segment == null || segment.Context.Run != run || now - lastManualInput > TimeSpan.FromMilliseconds(600))
        {
            segment = new(stoppedRoute ?? CurrentRouteContext(independentWalkStatus),
                new(now, FollowTravelPosition.From(position), flying));
            currentManualSegment = segment;
        }
        lastManualInput = now;
        var last = segment.Points[^1];
        float distance = Vector3.DistanceSquared(position, last.Position.Point);
        if (segment.Points.Count == 1 && (distance < .0225f || now - last.At < TimeSpan.FromMilliseconds(100))) return;
        if (segment.Points.Count == 1)
        {
            manualSegmentCount++;
            if (manualSegments.Count == 100) manualSegments.Dequeue();
            manualSegments.Enqueue(segment);
        }
        if (now - segment.Latest.At < TimeSpan.FromMilliseconds(100)) return;
        segment.Latest = new(now, FollowTravelPosition.From(position), flying);
        if (segment.Points.Count > 1 && distance < .25f && last.Flying == flying) return;
        if (segment.Points.Count < 512) segment.Points.Add(segment.Latest);
        else segment.Truncated = true;
    }

    private readonly List<Vector3> learnedWalk = [];
    private uint learnedTerritory, learnedWorld;
    private ulong learnedCharacter;
    private bool learnedAirborne;
    private Vector3? learnedGoal;
    private DateTimeOffset nextWalkSample, lastWalkSample;
    private void FinishManualApproach(Vector3 position,Vector3 target)
    {
        // The game can open the conversation between two 150 ms samples.
        // Only append the observed stopping point for this exact approach.
        if(learnedWalk.Count==0 || learnedAirborne || learnedTerritory!=Client.TerritoryType ||
            learnedCharacter!=Player.ContentId || learnedWorld!=Player.CurrentWorld.RowId ||
            learnedGoal is not {} goal || Vector3.DistanceSquared(target,goal)>1 ||
            DateTimeOffset.UtcNow-lastWalkSample>TimeSpan.FromMilliseconds(500))return;
        var prev=learnedWalk[^1];
        if(Vector3.DistanceSquared(prev,position)>8 || MathF.Abs(prev.Y-position.Y)>1.2f)return;
        if(Vector3.DistanceSquared(prev,position)>.0025f)learnedWalk.Add(position);
        FinishLearnedWalk();
    }
    private void FinishLearnedWalk()
    {
        if(learnedWalk.Count>=2 && learnedWalk.Any(p=>Vector3.DistanceSquared(p,learnedWalk[0])>=1))
            StoreWalk(new(learnedTerritory,learnedWalk[^1],.25f,learnedWalk.ToArray(),true,learnedAirborne,learnedGoal));
        learnedWalk.Clear();
    }

    private void LearnManualWalk(DateTimeOffset now)
    {
        if(now<nextWalkSample)return;
        nextWalkSample=now.AddMilliseconds(150);
        if(!Player.IsLoaded || Objects.LocalPlayer is not {} self ||
            Client.TerritoryType==0 || Conditions[ConditionFlag.Diving] ||
            Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] ||
            Conditions[ConditionFlag.InCombat] || Conditions[ConditionFlag.BoundByDuty] ||
            FollowStopTextEntryActive() || !FollowMovementKeysHeld()){
            if(now-lastWalkSample>TimeSpan.FromMilliseconds(450))FinishLearnedWalk();
            return;
        }
        var airborne=Conditions[ConditionFlag.InFlight];
        var point=self.Position;
        Vector3? goal=RouteBeingNavigated ? independentGoal :
            stoppedRoute is {} previous && (now <= stoppedRouteUntil || PendingVentureWalk(previous)) && previous.Character == Player.ContentId &&
            previous.World == Player.CurrentWorld.RowId && previous.Territory == Client.TerritoryType ? previous.Goal.Point : null;
        if(learnedWalk.Count>0 && (learnedTerritory!=Client.TerritoryType || learnedWorld!=Player.CurrentWorld.RowId ||
            learnedCharacter!=Player.ContentId || learnedAirborne!=airborne || learnedGoal!=goal || Vector3.DistanceSquared(point,learnedWalk[^1])>(airborne?49:8) ||
            now-lastWalkSample>TimeSpan.FromMilliseconds(500)))FinishLearnedWalk();
        learnedGoal=goal; learnedAirborne=airborne; learnedTerritory=Client.TerritoryType; learnedWorld=Player.CurrentWorld.RowId; learnedCharacter=Player.ContentId;
        lastWalkSample=now;
        if(learnedWalk.Count>0 && Vector3.DistanceSquared(point,learnedWalk[^1])<.36f)return;
        if(learnedWalk.Count>=1024){
            var end=learnedWalk[^1];FinishLearnedWalk();learnedWalk.Add(end);
        }
        learnedWalk.Add(point);
    }

    private object ManualRouteReport() => new
    {
        total = manualSegmentCount,
        segments = manualSegments.Select(s => new { s.Context, points = s.Points.ToArray(), end = s.Latest, s.Truncated }).ToArray()
    };
}
