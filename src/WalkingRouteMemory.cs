using System.Numerics;
namespace EquinoxCompanion;
internal sealed record RememberedWalkingRoute(uint Territory,Vector3 Goal,float Range,Vector3[] Points,bool Manual=false,bool Airborne=false,Vector3? IntendedGoal=null);
internal static class VerifiedWalkingOpening
{
    public static Vector3[] ShortDirect(IWalkingCollision collision,Vector3 start,Vector3 goal,float maxDistance=4){
        var distance=CollisionRouteSearch.Horizontal(start,goal);
        if(distance>Math.Clamp(maxDistance,0,8)||MathF.Abs(start.Y-goal.Y)>1.2f)return [];
        var steps=Math.Max(1,(int)MathF.Ceiling(distance/.25f));
        var path=new List<Vector3>{start};
        for(var i=1;i<=steps;i++){
            var near=Vector3.Lerp(start,goal,(float)i/steps);near.Y=path[^1].Y;
            if(!collision.Ground(near,out var floor)||!collision.Traverse(path[^1],floor))return [];
            path.Add(floor);
        }
        return MathF.Abs(path[^1].Y-goal.Y)<=1.2f?path.ToArray():[];
    }
    // Bounded gate alignment: stay within one yalm of the forward corridor.
    // Every segment uses the same ground/body collision checks as direct walking.
    public static Vector3[] Entrance(IWalkingCollision collision,Vector3 start,Vector3 goal){
        var direct=ShortDirect(collision,start,goal);if(direct.Length>1)return direct;
        var delta=goal-start;delta.Y=0;
        if(delta.Length()<.1f||delta.Length()>4||MathF.Abs(start.Y-goal.Y)>1.2f)return [];
        var side=Vector3.Normalize(new Vector3(-delta.Z,0,delta.X));
        foreach(var offset in new[]{.45f,-.45f,.9f,-.9f}){
            var a=start+delta*.25f+side*offset;
            var b=start+delta*.75f+side*offset;
            var first=ShortDirect(collision,start,a);if(first.Length<2)continue;
            b.Y=first[^1].Y;
            var middle=ShortDirect(collision,first[^1],b);if(middle.Length<2)continue;
            var last=ShortDirect(collision,middle[^1],goal);if(last.Length<2)continue;
            return first.Concat(middle.Skip(1)).Concat(last.Skip(1)).ToArray();
        }
        return [];
    }
    public static Vector3[] Build(IWalkingCollision collision,Vector3 start,Vector3 goal,float range){
        var delta=goal-start;delta.Y=0;var length=delta.Length();
        // Different floors require the planned stair/ramp route, not a direct opening.
        if(length<range+8||MathF.Abs(goal.Y-start.Y)>1.2f)return [];
        var direction=delta/length;var path=new List<Vector3>{start};
        for(var i=1;i<=8;i++){
            var next=start+direction*i;next.Y=path[^1].Y;
            if(!collision.Ground(next,out var floor)||!collision.Traverse(path[^1],floor)||collision.WallPenalty(floor)>.1f)return [];
            path.Add(floor);
        }
        // Keep two checked yalms beyond the opening, so it does not end facing a wall.
        return path.Take(7).ToArray();
    }
}
internal static class WalkingRouteMemory
{
    // Keep the existing disk and sample limits. Manual corrections aimed at
    // an objective survive a busy account's automatic and incidental walks.
    internal static void Trim(List<RememberedWalkingRoute> routes)
    {
        int samples=routes.Sum(r=>r.Points.Length);
        while(routes.Count>256 || samples>24000)
        {
            // Keep a recent working set for new automatic journeys too.
            int older=Math.Max(0,routes.Count-32);
            int index=routes.FindIndex(0,older,r=>!r.Manual);
            if(index<0)index=routes.FindIndex(0,older,r=>r.IntendedGoal==null);
            if(index<0)index=0;
            samples-=routes[index].Points.Length;
            routes.RemoveAt(index);
        }
    }

    // Split only connections near the obstruction. Other traversed sections
    // remain usable by the route network, including the opposite side.
    public static IEnumerable<RememberedWalkingRoute> Cut(RememberedWalkingRoute route,Vector3 blocked){
        var chunk=new List<Vector3>();
        for(var i=0;i<route.Points.Length;i++){
            var p=route.Points[i];
            var safePoint=Vector3.Distance(p,blocked)>.8f;
            var safeEdge=i==0||AvoidStalledTargets.ClearOfBlocked(route.Points[i-1],p,[blocked]);
            if(!safePoint||!safeEdge){
                if(chunk.Count>=2)yield return route with { Goal=chunk[^1], Range=.25f, Points=chunk.ToArray() };
                chunk.Clear();
            }
            if(safePoint)chunk.Add(p);
        }
        if(chunk.Count>=2)yield return route with { Goal=chunk[^1], Range=.25f, Points=chunk.ToArray() };
    }
    // Older recordings were saved in 128-point sections. Join only an exact
    // shared sample. Never bridge a drop or two unrelated recordings on nearby floors.
    internal static Vector3[]? CompleteManual(IEnumerable<RememberedWalkingRoute> routes,uint territory,
        Vector3 start,Vector3 goal,float range,Func<Vector3,Vector3,bool> clear,IReadOnlyList<Vector3> blocked,
        bool reuseArrivals=false)
    {
        bool Arrives(Vector3 p)=>CollisionRouteSearch.Horizontal(p,goal)<=range && MathF.Abs(p.Y-goal.Y)<=1.2f;
        var eligible=routes.Where(r=>!r.Airborne && r.Territory==territory && r.Points.Length>=2 &&
            (r.Manual ? r.IntendedGoal is not {} g || Vector3.DistanceSquared(g,goal)<=4 :
             reuseArrivals && r.Range>=1 && Vector3.DistanceSquared(r.Goal,goal)<=1 && Arrives(r.Points[^1])))
            .OrderBy(r=>r.Manual).ToArray();
        foreach(var tail in eligible.Reverse().Where(r=>Arrives(r.Points[^1]) ||
            Vector3.DistanceSquared(r.Points[^1],goal)<=4.84f).Take(12))
        {
            var points=new List<Vector3>(tail.Points);
            for(int i=Array.IndexOf(eligible,tail)-1;tail.Manual && i>=0 && eligible[i].Manual;i--){
                var earlier=eligible[i].Points;
                if(earlier[^1]!=points[0] || earlier.Length+points.Count>2049)continue;
                points.InsertRange(0,earlier.Take(earlier.Length-1));
            }
            // A mid-route restart must not send the player back to the beginning.
            int join=-1;
            float best=100;
            for(int i=0;i<points.Count;i++){
                float d=Vector3.DistanceSquared(start,points[i]);
                if(d<=best && MathF.Abs(start.Y-points[i].Y)<=1.2f){best=d;join=i;}
            }
            if(join<0)continue;
            var path=new List<Vector3>{start};
            var steps=(int)MathF.Ceiling(MathF.Sqrt(best)/2.2f);
            for(int i=1;i<=steps;i++){
                var p=i==steps?points[join]:Vector3.Lerp(start,points[join],(float)i/steps);
                if(!clear(path[^1],p))break;
                path.Add(p);
            }
            if(path[^1]!=points[join])continue;
            if(!Arrives(points[^1])){
                if(!clear(points[^1],goal))continue;
                points.Add(goal);
            }
            path.AddRange(points.Skip(join+1));
            if(path.Count<2)continue;
            bool valid=true;
            for(int i=1;i<path.Count;i++){
                if(Vector3.DistanceSquared(path[i-1],path[i])>8.41f || MathF.Abs(path[i-1].Y-path[i].Y)>1.2f ||
                    blocked.Count!=0 && !AvoidStalledTargets.ClearOfBlocked(path[i-1],path[i],blocked)){
                    valid=false;break;
                }
            }
            // Only check the join and first edge now. The steering loop checks
            // each following edge against live geometry as it comes into range.
            if(valid && (steps+1>=path.Count || clear(path[steps],path[steps+1])))return path.ToArray();
        }
        return null;
    }

    public static Vector3[]? ManualOpening(IEnumerable<RememberedWalkingRoute> routes,uint territory,Vector3 start,Vector3 goal,Func<Vector3,Vector3,bool> clear,bool nearby=false)
    {
        var candidates = routes.Reverse().Where(r => r.Manual && !r.Airborne && r.Territory == territory && r.Points.Length >= 2)
            .Select(r => (Route:r, Join:Array.FindIndex(r.Points, p => Vector3.DistanceSquared(p,start) <= (nearby?49f:4.84f))))
            .Where(c => c.Join >= 0).OrderByDescending(c => c.Route.IntendedGoal is {} g && Vector3.DistanceSquared(g,goal) <= 4);
        foreach (var (route, first) in candidates.Take(8))
        {
            int join = first;
            for (int i=first+1; i<route.Points.Length; i++)
                if (Vector3.DistanceSquared(start,route.Points[i]) < Vector3.DistanceSquared(start,route.Points[join])) join=i;
            var anchor=route.Points[join];
            bool sameGoal=route.IntendedGoal is {} g && Vector3.DistanceSquared(g,goal)<=4;
            foreach (int direction in sameGoal ? new[]{1} : new[]{1,-1})
            {
                var points=new List<Vector3>{start};
                if (Vector3.DistanceSquared(start,anchor)>.01f)
                {
                    var steps=(int)MathF.Ceiling(Vector3.Distance(start,anchor)/2.2f);
                    for(int step=1;step<=steps;step++){
                        var point=step==steps?anchor:Vector3.Lerp(start,anchor,(float)step/steps);
                        if(!clear(points[^1],point))break;
                        points.Add(point);
                    }
                    if(points[^1]!=anchor)break;
                }
                int end=join;
                for(int n=1;n<=12;n++)
                {
                    int i=join+n*direction;
                    if(i<0 || i>=route.Points.Length || Vector3.DistanceSquared(route.Points[i],route.Points[i-direction])>8.41f) break;
                    if(sameGoal || Vector3.Distance(route.Points[i],goal)+1f<Vector3.Distance(start,goal)) end=i;
                }
                if(end==join) continue;
                for(int i=join+direction;i!=end+direction;i+=direction)
                {
                    if (!clear(points[^1],route.Points[i])) break;
                    points.Add(route.Points[i]);
                }
                if(points.Count>=2 && (sameGoal || Vector3.Distance(points[^1],goal)+1f<Vector3.Distance(start,goal)) &&
                    Vector3.DistanceSquared(points[^1],start)>1f && points[^1]!=anchor) return points.ToArray();
            }
        }
        return null;
    }

    public static Vector3[]? Prefix(IEnumerable<RememberedWalkingRoute> routes,uint territory,Vector3 start,Vector3 goal,Func<Vector3,Vector3,bool> clear){
        Vector3[]? best=null;var bestRemaining=Vector3.Distance(start,goal)-6;var checks=32;
        foreach(var route in routes.Reverse().Where(r=>!r.Airborne && r.Territory==territory)){
            for(var i=0;i<route.Points.Length;i++){
                if(Vector3.Distance(start,route.Points[i])>2.2f)continue;
                if(checks--<=0)return best;
                if(!clear(start,route.Points[i]))continue;
                foreach(var direction in new[]{1,-1}){
                    for(var end=i+direction;end>=0&&end<route.Points.Length;end+=direction){
                        // Do not bridge a discontinuity in observed movement.
                        if(Vector3.Distance(route.Points[end-direction],route.Points[end])>2.9f)break;
                        var remaining=Vector3.Distance(route.Points[end],goal);
                        if(remaining>=bestRemaining)continue;
                        bestRemaining=remaining;
                        best=new[]{start}.Concat(Enumerable.Range(0,Math.Abs(end-i)+1).Select(n=>route.Points[i+n*direction])).ToArray();
                    }
                }
                break;
            }
        }
        return best;
    }
    public static Vector3[]? Join(IEnumerable<RememberedWalkingRoute> routes,uint territory,Vector3 position,Vector3 goal,float range,Func<Vector3,Vector3,bool> clear){
        foreach(var route in routes.Reverse()){
            if(route.Airborne || route.Territory!=territory||Vector3.Distance(route.Goal,goal)>.1f||MathF.Abs(route.Range-range)>.1f||route.Points.Length<2)continue;
            var joins=route.Points.Select((p,i)=>(Point:p,Index:i,Distance:Vector3.Distance(position,p)))
                .Where(p=>p.Distance<=2.2f).OrderBy(p=>p.Distance);
            foreach(var join in joins){
                if(!clear(position,join.Point))continue;
                return new[]{position}.Concat(route.Points.Skip(join.Index)).ToArray();
            }
        }
        return null;
    }
}

internal enum EntranceProgress { Walking, Arrived, Blocked, OutsideCorridor, Expired }
// A small normal-input attempt at a verified estate landing. The game still
// applies its collision and movement gates; never writes position or jumps.
internal sealed class EntranceForwardProgress
{
    private readonly Vector3 start,direction;
    private readonly float length;
    private readonly DateTimeOffset began;
    private DateTimeOffset progressed;
    private float best;
    internal static Vector3? ShortDoorStep(Vector3 start,Vector3 door){
        var direction=door-start;direction.Y=0;
        float distance=direction.Length();
        if(!Finite(start)||!Finite(door)||distance<.6f||distance>16||MathF.Abs(door.Y-start.Y)>3)return null;
        return start+direction*(Math.Min(1.5f,distance)/distance);
    }
    internal static Vector3? NearDoorStep(Vector3 start,Vector3 door,int side){
        if(side is <0 or >2 || Vector3.DistanceSquared(start,door)>12f*12f ||
            ShortDoorStep(start,door) is not {} straight)return null;
        var direction=straight-start;
        return side==0?straight:start+direction*.8f+new Vector3(-direction.Z,0,direction.X)*(side==1?.6f:-.6f);
    }
    public float Heading=>MathF.Atan2(direction.X,direction.Z);
    public EntranceForwardProgress(Vector3 start,Vector3 goal,DateTimeOffset now){
        var delta=goal-start;delta.Y=0;length=delta.Length();
        if(!Finite(start)||!Finite(goal)||length<.3f||length>3.1f||MathF.Abs(goal.Y-start.Y)>.1f)
            throw new InvalidOperationException("Forward entrance attempt must be a short, level-requested segment.");
        this.start=start;direction=delta/length;began=progressed=now;
    }
    private static bool Finite(Vector3 p)=>float.IsFinite(p.X)&&float.IsFinite(p.Y)&&float.IsFinite(p.Z);
    public EntranceProgress Observe(Vector3 current,DateTimeOffset now){
        if(!Finite(current))return EntranceProgress.OutsideCorridor;
        var delta=current-start;var along=delta.X*direction.X+delta.Z*direction.Z;
        var sideways=new Vector2(delta.X-direction.X*along,delta.Z-direction.Z*along).Length();
        if(sideways>.75f||along<-.5f||along>length+1||delta.Y>2.5f||delta.Y<-.7f)return EntranceProgress.OutsideCorridor;
        if(new Vector2(delta.X-direction.X*length,delta.Z-direction.Z*length).Length()<=.3f)return EntranceProgress.Arrived;
        if(along>=length)return EntranceProgress.OutsideCorridor;
        if(now-began>=TimeSpan.FromSeconds(8))return EntranceProgress.Expired;
        if(along>=best+.1f){best=along;progressed=now;}
        return now-progressed>=TimeSpan.FromSeconds(1.5)?EntranceProgress.Blocked:EntranceProgress.Walking;
    }
}

// The Hawthorne Hut shortcut has two independent stretches of ground.
// The intervening ledge is never a walkable edge in route memory.
internal static class HawthorneRescue
{
    internal static readonly Vector3 Marker=new(-53.215f,-8.981f,297.152f);
    // The footprint sweep loses side support at X=-174.20. Start on the
    // supported approach, before requesting any walk up to the lip.
    internal static readonly Vector3 Launch=new(-175.05f,3.38f,291.60f);
    internal static readonly Vector3 Landing=new(-167.78f,-7.36f,291.74f);
    internal static bool Matches(uint quest,int sequence,uint territory,Vector3 goal)=>
        quest==1432 && sequence==1 && territory==152 && Vector3.DistanceSquared(goal,Marker)<.04f;
    internal static bool AtLaunch(Vector3 p)=>MathF.Abs(p.X-Launch.X)<=.4f &&
        MathF.Abs(p.Z-Launch.Z)<=.4f && MathF.Abs(p.Y-Launch.Y)<=.55f;
    internal static bool InCrossing(Vector3 p,TimeSpan elapsed)=>elapsed<=TimeSpan.FromSeconds(2.25) &&
        MathF.Abs(p.Z-Landing.Z)<=1 && p.X>=Launch.X-.5f && p.X<=Landing.X+2.5f &&
        p.Y>=Landing.Y-.8f && p.Y<=Launch.Y+2.4f;
    internal static bool AtLanding(Vector3 p)=>p.X>=Landing.X-1.6f && p.X<=Landing.X+2.5f &&
        MathF.Abs(p.Y-Landing.Y)<.6f && MathF.Abs(p.Z-Landing.Z)<=1;
    internal static Vector3 ExpectedLanding(Vector3 start)=>new(start.X+7.27f,Landing.Y,start.Z+.14f);
    internal static Vector3[] Arc(Vector3 start,Vector3 landing)=>
        [start+new Vector3(.70f,.90f,.01f),start+new Vector3(2.14f,1.52f,.04f),
         start+new Vector3(3.62f,.32f,.07f),start+new Vector3(5.06f,-2.6f,.10f),
         start+new Vector3(6.48f,-7.18f,.12f),landing];
    internal static bool OnLowerTrail(Vector3 p)=>Exit.Points.Any(point=>
        MathF.Abs(point.Y-p.Y)<=1.2f && CollisionRouteSearch.Horizontal(point,p)<=5);
    private static RememberedWalkingRoute Leg(params Vector3[] bends)
    {
        var points=new List<Vector3>{bends[0]};
        for(int i=1;i<bends.Length;i++){
            int steps=(int)MathF.Ceiling(Vector3.Distance(bends[i-1],bends[i])/1.4f);
            for(int n=1;n<=steps;n++)points.Add(n==steps?bends[i]:Vector3.Lerp(bends[i-1],bends[i],(float)n/steps));
        }
        return new(152,bends[^1],.6f,points.ToArray(),true);
    }
    internal static readonly RememberedWalkingRoute Approach=Leg(
        new(-196.3f,2.72f,290),new(-191.2f,3.58f,290.15f),new(-188.3f,4.36f,290),
        new(-185.45f,4.7f,290.33f),new(-179.6f,3.59f,291.17f),new(-176.72f,3.45f,291.51f),Launch);
    internal static readonly RememberedWalkingRoute Exit=Leg(
        Landing,new(-165.84f,-7.25f,291.82f),new(-153.1f,-7.31f,291.68f),new(-146,-7.11f,291.6f),new(-142.6f,-7,291.3f),
        new(-135.85f,-7,289.55f),new(-132.3f,-7,289),new(-129,-7,289.23f),new(-103,-7,293.9f),
        new(-100,-7.1f,294.2f),new(-93.4f,-7.56f,294.45f),new(-86.9f,-7.74f,294.69f),
        new(-80.4f,-7.78f,296.31f),new(-77,-7.8f,296.52f),new(-73.76f,-8.21f,296.59f),
        new(-70.48f,-9.31f,296.66f),new(-67.23f,-9.52f,296.73f),new(-64,-9.58f,296.8f),Marker);
}
