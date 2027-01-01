using System.Numerics;
namespace EquinoxCompanion;
internal static class WalkingBacktrack
{
    // Only reverse the observed trail, checking every connector against current geometry.
    public static Vector3[] Build(Vector3 current,IReadOnlyList<Vector3> trail,Func<Vector3,Vector3,bool> clear)
    {
        if(!WalkingTrail.Finite(current) || trail.Count==0)return [];
        var points=new List<Vector3>(8){current};
        float travelled=0;
        for(int i=trail.Count-1;i>=0;i--)
        {
            var from=points[^1];
            var to=trail[i];
            if(!WalkingTrail.Finite(to))break;
            float length=CollisionRouteSearch.Horizontal(from,to);
            if(length>1.3f || MathF.Abs(from.Y-to.Y)>.45f)break;
            if(length<.46f && (i>0 || length<.22f))continue;
            // Do not double back toward the trouble spot on a looping trail.
            if(CollisionRouteSearch.Horizontal(current,to)<=CollisionRouteSearch.Horizontal(current,from) ||
                travelled+length>3.001f || !clear(from,to))break;
            points.Add(to);
            travelled+=length;
            if(travelled>=2.35f || points.Count>=8)break;
        }
        return CollisionRouteSearch.Horizontal(current,points[^1])>=.8f?points.ToArray():[];
    }
}
internal static class FlameCounterApproach
{
    // The earlier successful walk ends its last recorded section 1.65 yalms
    // from this failed ground check. Keep the recording and avoid only the
    // contact point. AvoidStalledTargets permits a checked exit from inside.
    internal static readonly Vector3 LandingEdge=new(-115.81144f,3.8227055f,-105.7947f);
    internal static bool AvoidEdge(uint territory,uint npc,Vector3 start,Vector3 goal)=>
        territory==130 && npc is 1002390 or 1002391 &&
        Vector3.DistanceSquared(goal,new(-143.45f,4.55f,-108.54f))<25 &&
        CollisionRouteSearch.Horizontal(start,goal)>12;
}

internal sealed class RecentWalkingBlocks
{
    private sealed record Block(uint Territory,uint World,Vector3 Point,DateTimeOffset At);
    private readonly List<Block> entries=[];
    public void Add(uint territory,uint world,Vector3 point,DateTimeOffset now){
        entries.RemoveAll(x=>now-x.At>TimeSpan.FromMinutes(5)||x.Territory==territory&&x.World==world&&Vector3.DistanceSquared(x.Point,point)<.25f);
        entries.Add(new(territory,world,point,now));if(entries.Count>32)entries.RemoveAt(0);
    }
    public Vector3[] Get(uint territory,uint world,DateTimeOffset now){
        entries.RemoveAll(x=>now-x.At>TimeSpan.FromMinutes(5));
        return entries.Where(x=>x.Territory==territory&&x.World==world).Select(x=>x.Point).ToArray();
    }
}
