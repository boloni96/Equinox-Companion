using System.Numerics;
namespace EquinoxCompanion;

// Only live, supported positions of the player on this walking leg. Never
// reconstruct a return path from waypoints that were merely planned.
internal sealed class WalkingTrail
{
    private readonly List<Vector3> trail=new(40);
    internal void Reset()=>trail.Clear();

    internal static bool Finite(Vector3 p)=>float.IsFinite(p.X)&&float.IsFinite(p.Y)&&float.IsFinite(p.Z);
    internal static bool CanTry(Vector3 position,IReadOnlyList<Vector3> tried)=>
        tried.Count<8 && !tried.Any(p=>Vector3.DistanceSquared(position,p)<=36);

    internal void Observe(Vector3 position)
    {
        if(!Finite(position)){Reset();return;}
        if(trail.Count>0)
        {
            float gap=CollisionRouteSearch.Horizontal(trail[^1],position);
            if(gap>1.3f || MathF.Abs(position.Y-trail[^1].Y)>.45f)Reset();
            else if(gap<.16f)return;
        }
        if(trail.Count==40)trail.RemoveAt(0);
        trail.Add(position);
    }

    internal Vector3[] Retreat(Vector3 current,Func<Vector3,Vector3,bool> clear)=>
        WalkingBacktrack.Build(current,trail,clear);

    internal static bool Reached(Vector3 from,Vector3 target,Vector3 here)
    {
        if(MathF.Abs(target.Y-here.Y)>.25f)return false;
        float remaining=CollisionRouteSearch.Horizontal(target,here);
        if(remaining<=.12f)return true;
        var leg=target-from;
        var beyond=here-target;
        return remaining<=.25f && leg.X*beyond.X+leg.Z*beyond.Z>=0;
    }
}

// A real, upward-facing contact can be too steep to use as a route node.
// Only a retreat may leave that exact point toward normal, walkable ground.
// The planner and the ordinary live collision caches never learn this exception.
internal static class WalkingExit
{
    private sealed class Origin(IWalkingCollision live,Vector3 contact):IWalkingCollision
    {
        public bool Ground(Vector3 near,out Vector3 floor)
        {
            if(live.Ground(near,out floor))return true;
            if(CollisionRouteSearch.Horizontal(near,contact)>.01f ||
                MathF.Abs(near.Y-contact.Y)>.25f)return false;
            floor=contact;
            return true;
        }
        public bool Traverse(Vector3 from,Vector3 to)=>live.Traverse(from,to);
    }

    internal static bool Check(IWalkingCollision live,Vector3 from,Vector3 to,Vector3 contact,Vector3 normal,
        Func<Vector3,Vector3,bool> blocked)
    {
        if(!WalkingTrail.Finite(from)||!WalkingTrail.Finite(to)||!WalkingTrail.Finite(contact)||
            !WalkingTrail.Finite(normal)||CollisionRouteSearch.Horizontal(from,contact)>.01f ||
            MathF.Abs(from.Y-contact.Y)>.2f ||
            CollisionRouteSearch.Horizontal(from,to) is <.08f or >1.3f ||
            !(Vector3.Normalize(normal).Y is >=.50f and <.65f))return false;
        if(!live.Ground(to,out var end) || !WalkingTrail.Finite(end) ||
            CollisionRouteSearch.Horizontal(end,to)>.01f || MathF.Abs(end.Y-to.Y)>.2f ||
            MathF.Abs(end.Y-contact.Y)>.25f)return false;
        // Ordinary support must resume immediately in the direction of the
        // previously occupied floor. A missed center ray cannot be bridged.
        float t=Math.Min(1,.15f/CollisionRouteSearch.Horizontal(contact,end));
        var probe=Vector3.Lerp(contact,end,t);
        if(!live.Ground(probe,out var next) || !WalkingTrail.Finite(next) ||
            MathF.Abs(next.Y-contact.Y)>.25f)return false;
        var departure=new Origin(live,contact);
        return WalkingGroundTraversal.TerrainBodyRoom(departure,contact,blocked) &&
            WalkingGroundTraversal.Check(departure,from,end,blocked,out _);
    }
}
