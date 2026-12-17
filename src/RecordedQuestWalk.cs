using System.Numerics;

namespace EquinoxCompanion;

// A recording can end at interaction range or at a pause in manual input.
// Both are useful movement hints. Neither confirms arrival or advances a quest.
internal static class RecordedQuestWalk
{
    internal static float ApproachRange(float range,uint targetId)=>
        targetId==0 ? range : Math.Max(range,InteractionApproachPolicy.Limit(targetId,false,false));

    private readonly record struct Candidate(Vector3[] Points,int Join,int End,float Gap,float Remaining,bool Directed);

    // Rejoin one continuous, useful stretch. Re-evaluate from the live position
    // at the end, so the next recording need not share a bit-identical sample.
    // Do not raycast a whole distant route in one frame. Steering checks every
    // subsequent movement against live collision, just like a complete replay.
    internal static Vector3[]? Section(IReadOnlyList<RememberedWalkingRoute> routes,uint territory,
        Vector3 start,Vector3 goal,Func<Vector3,Vector3,bool> clear,IReadOnlyList<Vector3> blocked)
    {
        float initial=Vector3.Distance(start,goal);
        if(initial<3)return null;
        var options=new List<Candidate>();
        for(int k=routes.Count-1;k>=0;k--)
        {
            var r=routes[k];
            if(!r.Manual || r.Airborne || r.Territory!=territory || r.Points.Length<2 ||
                r.IntendedGoal is {} intended && Vector3.DistanceSquared(intended,goal)>4)continue;
            bool directed=r.IntendedGoal.HasValue;
            int join=-1;float best=directed?64:16;
            var points=r.Points;
            for(int i=0;i<points.Length;i++)
            {
                float d=Vector3.DistanceSquared(start,points[i]);
                if(d<=best && MathF.Abs(start.Y-points[i].Y)<=1.2f){join=i;best=d;}
            }
            if(join<0)continue;
            for(int sign=1;sign>=(directed?1:-1);sign-=2)
            {
                int end=join;
                float remaining=initial;
                for(int j=join+sign;j>=0 && j<points.Length;j+=sign)
                {
                    var a=points[j-sign];var b=points[j];
                    if(Vector3.DistanceSquared(a,b)>8.41f || MathF.Abs(a.Y-b.Y)>1.2f ||
                        blocked.Count>0 && !AvoidStalledTargets.ClearOfBlocked(a,b,blocked))break;
                    float d=Vector3.Distance(b,goal);
                    if(directed || d<remaining){end=j;remaining=d;}
                }
                // An unlabelled stroll must make measurable progress. A correction
                // recorded for this goal may initially bend away around a wall.
                if(end==join || Vector3.DistanceSquared(start,points[end])<2.25f ||
                    !directed && remaining>initial-4 || best>4.84f && remaining>initial-1)continue;
                options.Add(new(points,join,end,MathF.Sqrt(best),remaining,directed));
            }
        }
        int budget=14;
        foreach(var c in options.OrderByDescending(c=>c.Directed).ThenBy(c=>c.Remaining+c.Gap).Take(8))
        {
            var result=new List<Vector3>{start};
            var anchor=c.Points[c.Join];
            int count=(int)MathF.Ceiling(c.Gap/2.2f);
            for(int i=1;i<=count;i++)
            {
                var p=i==count?anchor:Vector3.Lerp(start,anchor,(float)i/count);
                if(--budget<0)return null;
                if(!AvoidStalledTargets.ClearOfBlocked(result[^1],p,blocked) || !clear(result[^1],p))break;
                result.Add(p);
            }
            if(result[^1]!=anchor)continue;
            int sign=Math.Sign(c.End-c.Join);
            if(--budget<0)return null;
            if(!clear(anchor,c.Points[c.Join+sign]))continue;
            for(int j=c.Join+sign;j!=c.End+sign;j+=sign)result.Add(c.Points[j]);
            return result.ToArray();
        }
        return null;
    }

    // The west entrance bends south before the steps. Anchor this approach
    // only to the Old Gridania receptionist, never a nearby guild objective.
    internal static readonly Vector3 BotanistGoal=new(-238.05603f,8,-142.93127f);
    private static readonly RememberedWalkingRoute Botanist=BuildBotanist();
    // On the Limsa rescue the map has no road guide. The west ramp leads
    // away from the objective at first. Rejoin the normal terrain planner
    // below the settlement, where a verified path to the rescue was found.
    internal static readonly Vector3 LimsaGoal=new(248.49304f,-11.838913f,97.45935f);
    private static readonly RememberedWalkingRoute LimsaRamp=FromBends(138,null,[
        new(260.51f,-22.75f,212.89f),new(264.16f,-22.75f,215.03f),new(265.55f,-22.75f,219.41f),
        new(266.86f,-22.75f,223.65f),new(258.97f,-22.75f,228.33f),new(258.13f,-22.68f,228.82f),
        new(257.36f,-23.28f,229.89f),new(255.51f,-25,232.62f),new(252.98f,-25,234.75f),
        new(248.91f,-25,236.89f),new(244.70f,-25,238.86f),new(240.29f,-25,239.23f),
        new(235.96f,-25,240.32f),new(231.47f,-25,241.37f),new(226.95f,-25,240.47f),
        new(222.65f,-25,238.77f),new(218.97f,-25,236.24f),new(215.86f,-25.01f,232.85f),
        new(213.22f,-25.01f,229.41f),new(213.48f,-25.01f,224.82f),new(213.74f,-24.96f,220.16f),
        new(213.95f,-25,215.30f),new(213.99f,-24.92f,210.39f),new(213.94f,-24.83f,205.51f)]);
    internal static Vector3[]? RescueApproach(uint quest,uint territory,Vector3 start,Vector3 goal,
        Func<Vector3,Vector3,bool> clear,IReadOnlyList<Vector3> blocked)
    {
        if(quest!=1433 || territory!=138 || Vector3.DistanceSquared(goal,LimsaGoal)>.04f ||
            start.Z<205 || Vector3.DistanceSquared(start,LimsaRamp.Points[^1])<4)return null;
        return WalkingRouteMemory.CompleteManual([LimsaRamp],138,start,LimsaRamp.Goal,.4f,clear,blocked);
    }
    internal static Vector3[]? GuildApproach(uint quest,uint target,uint territory,Vector3 start,Vector3 goal,
        float range,Func<Vector3,Vector3,bool> clear,IReadOnlyList<Vector3> blocked)
    {
        if(quest is not (193 or 3) || territory!=133 || target!=1000294 ||
            Vector3.DistanceSquared(goal,BotanistGoal)>1)return null;
        return WalkingRouteMemory.CompleteManual([Botanist],territory,start,goal,range,clear,blocked);
    }

    private static RememberedWalkingRoute BuildBotanist()
    {
        Vector3[] bends=[
            new(-308.38f,7.06f,-175.01f),new(-296.14f,7.04f,-172.81f),new(-288.43f,7.65f,-171.60f),
            new(-285.49f,8.03f,-171.14f),new(-267.10f,7.79f,-168.23f),new(-266.44f,7.73f,-168),
            new(-265.86f,7.75f,-167.58f),new(-265.48f,7.80f,-167.09f),new(-264.92f,7.92f,-165.76f),
            new(-264.49f,7.93f,-165.18f),new(-263.84f,7.85f,-164.89f),new(-261.87f,7.43f,-164.91f),
            new(-256.43f,6.54f,-165.72f),new(-251.73f,6.18f,-165.93f),new(-247.74f,6.16f,-165.76f),
            new(-246.38f,6.10f,-165.58f),new(-244.67f,6.02f,-165.01f),new(-242.03f,5.99f,-163.87f),
            new(-240.69f,6.02f,-163.12f),new(-239.57f,5.99f,-162.27f),new(-239.11f,5.99f,-161.72f),
            new(-238.82f,6.06f,-161.03f),new(-238.26f,7.81f,-157.56f),new(-238.16f,8,-156.87f),
            new(-237.87f,8,-154.76f),new(-238.15f,8,-152.74f),new(-238.11f,8,-150.76f),
            new(-237.48f,8,-149.62f),new(-237.08f,8,-147.76f),new(-237.16f,8,-145.19f)];
        return FromBends(133,BotanistGoal,bends);
    }

    private static RememberedWalkingRoute FromBends(uint territory,Vector3? actor,Vector3[] bends)
    {
        var points=new List<Vector3>{bends[0]};
        for(int i=1;i<bends.Length;i++){
            int n=(int)MathF.Ceiling(Vector3.Distance(bends[i-1],bends[i])/1.1f);
            for(int j=1;j<=n;j++)points.Add(j==n?bends[i]:Vector3.Lerp(bends[i-1],bends[i],(float)j/n));
        }
        // A partial recording must match its own endpoint. The caller
        // independently verifies the actual quest and final objective.
        var goal=actor??bends[^1];
        return new(territory,goal,actor.HasValue?3.2f:.4f,points.ToArray(),true,false,goal);
    }
}

internal static class QuestMountPolicy
{
    internal static bool Ride(bool permitted,bool direct,bool escort)=>permitted && !direct && !escort;
    internal static bool CanFlyToRescue(bool mounted,bool allowed,bool confirmed,bool attempted,float distance)=>
        mounted && allowed && confirmed && !attempted && distance>=40;
    internal static bool AtAction(bool navigationOnly,bool inRange,bool flying)=>
        !navigationOnly && inRange && !flying;
}
