using System.Diagnostics;
using System.Numerics;
namespace EquinoxCompanion;
internal interface IFlightCollision { bool Clear(Vector3 from,Vector3 to); }
internal sealed class FlightRouteSearch
{
    private readonly record struct Cell(int X,int Y,int Z);
    private sealed record Node(Cell Cell,Vector3 Point,float Cost,Node? Previous);
    private readonly IFlightCollision collision;private readonly Vector3 start,goal;
    private readonly PriorityQueue<Node,float> open=new();private readonly Dictionary<Cell,float> costs=[];private readonly HashSet<Cell> closed=[];
    private static readonly Vector3[] directions=(from x in new[]{-1,0,1} from y in new[]{-1,0,1} from z in new[]{-1,0,1} where x!=0||y!=0||z!=0 select new Vector3(x,y,z)*4).ToArray();
    private readonly bool cruise;
    private readonly List<Vector3> directPath=[];
    private bool checkingDirect=true;
    private readonly Vector3 forward;
    private Node? expanding;private int neighbor;
    public Vector3[]? Path {get;private set;}
    public string Error {get;private set;}="";
    public int Expanded=>closed.Count;
    public FlightRouteSearch(IFlightCollision collision,Vector3 start,Vector3 goal,bool cruise=false){
        this.cruise=cruise;var delta=goal-start;delta.Y=0;forward=delta.LengthSquared()>0?Vector3.Normalize(delta):Vector3.Zero;
        this.collision=collision;this.start=start;this.goal=goal;
        if(!Finite(start)||!Finite(goal)||Vector3.Distance(start,goal)>2048)throw new InvalidOperationException("Flight destination is invalid or exceeds 2048 yalms.");
        directPath.Add(start);
        var n=new Node(new(0,0,0),start,0,null);open.Enqueue(n,Vector3.Distance(start,goal));costs[n.Cell]=0;
    }
    // Join a nearby observed flight in either direction. The live controller
    // sweeps each upcoming leg again as it enters loaded terrain.
    public static FlightRouteSearch? Recall(IEnumerable<RememberedWalkingRoute> routes,uint territory,
        Vector3 start,Vector3 goal,IFlightCollision collision)
    {
        var best=Vector3.Distance(start,goal)-6;
        RememberedWalkingRoute? match=null;
        int first=0,last=0;
        foreach(var route in routes){
            if(!route.Airborne || route.Territory!=territory || route.Points.Length<2)continue;
            int join=-1;float nearest=36;
            for(int i=0;i<route.Points.Length;i++){
                var distance=Vector3.DistanceSquared(start,route.Points[i]);
                if(distance<nearest){nearest=distance;join=i;}
            }
            if(join<0 || !collision.Clear(start,route.Points[join]))continue;
            foreach(int direction in new[]{-1,1}){
                for(int i=join+direction;i>=0 && i<route.Points.Length;i+=direction){
                    if(Vector3.DistanceSquared(route.Points[i],route.Points[i-direction])>49)break;
                    if(i==join+direction && !collision.Clear(route.Points[join],route.Points[i]))break;
                    var remaining=Vector3.Distance(route.Points[i],goal);
                    if(remaining>=best)continue;
                    best=remaining; match=route; first=join; last=i;
                }
            }
        }
        if(match==null)return null;
        var points=new List<Vector3>{start};
        int step=Math.Sign(last-first);
        for(int i=first;i!=last+step;i+=step)points.Add(match.Points[i]);
        return new FlightRouteSearch(collision,start,points[^1],true){Path=points.ToArray()};
    }
    // A distant cruise target may be above a low overhang. Try short, forward
    // corridors at the current altitude and to either side before a clearance climb.
    public static FlightRouteSearch? LocalCruise(IFlightCollision collision, Vector3 start, Vector3 destination)
    {
        var delta = destination - start;
        delta.Y = 0;
        if (delta.LengthSquared() < 36) return null;
        var forward = Vector3.Normalize(delta);
        var side = new Vector3(-forward.Z, 0, forward.X);
        foreach (float length in new[] { 6f, 3f, 1.5f })
        foreach (var (lateral, vertical) in CruiseOffsets)
        {
            var direction = Vector3.Normalize(forward + lateral * side + vertical * Vector3.UnitY);
            var end = start + length * direction;
            if (!collision.Clear(start, end)) continue;
            return new FlightRouteSearch(collision, start, end, true) { Path = [start, end] };
        }
        return null;
    }

    private static readonly (float Side, float Height)[] CruiseOffsets =
        [(0,0), (.7f,0), (-.7f,0), (0,.5f), (0,-.5f), (.7f,.5f), (-.7f,.5f)];

    public static Vector3[]? JoinCruise(Vector3 position, Vector3[] next, IFlightCollision collision)
    {
        if(next.Length<2 || Vector3.DistanceSquared(position,next[0])>16) return null;
        int i=1;
        while(i<next.Length-1 && Vector3.DistanceSquared(next[0],next[i])<.25f)i++;
        if(collision.Clear(position,next[i])) return i==1 ? next : next.Skip(i-1).ToArray();
        var leg=next[i]-next[0];
        if(leg.LengthSquared()<=4)return null;
        var join=next[0]+Vector3.Normalize(leg)*2;
        if(!collision.Clear(position,join))return null;
        return new[]{position,join}.Concat(next.Skip(i)).ToArray();
    }

    public static Vector3 LiveTarget(Vector3 position,Vector3 waypoint){
        var delta=waypoint-position;
        return delta.LengthSquared()<=49?waypoint:position+7*Vector3.Normalize(delta);
    }
    private static bool Finite(Vector3 p)=>float.IsFinite(p.X)&&float.IsFinite(p.Y)&&float.IsFinite(p.Z);
    public void Advance(double milliseconds=4,int budget=64){
        if(Path!=null||Error.Length>0)return;var clock=Stopwatch.StartNew();
        while(budget-->0&&clock.Elapsed.TotalMilliseconds<milliseconds){
            if(checkingDirect){
                // Each slice checks a bounded piece of the direct line before paying for a grid search.
                var from=directPath[^1];
                var delta=goal-from;
                var next=delta.LengthSquared()<=49?goal:from+Vector3.Normalize(delta)*7;
                if(collision.Clear(from,next)){
                    directPath.Add(next);
                    if(next==goal || cruise && Vector3.Dot(next-start,forward)>=24){
                        Path=directPath.ToArray();
                        return;
                    }
                    continue;
                }
                checkingDirect=false;
                directPath.Clear();
            }
            if(expanding==null){
                Node? n=null;while(open.TryDequeue(out var candidate,out _))if(!closed.Contains(candidate.Cell)&&candidate.Cost<=costs[candidate.Cell]){n=candidate;break;}
                if(n==null){Error="No clear flight corridor found.";return;}
                closed.Add(n.Cell);if(closed.Count>48000){Error="Flight search limit reached.";return;}
                if(Vector3.Distance(n.Point,goal)<=7&&collision.Clear(n.Point,goal)){
                    var path=new List<Vector3>{goal};for(var p=n;p!=null;p=p.Previous)path.Add(p.Point);path.Reverse();Path=path.ToArray();return;
                }
                // Intermediate targets only need forward progress. A cliff may occupy
                // the requested point while a connected corridor passes above it.
                if(cruise && Vector3.Dot(n.Point-start,forward)>=24){
                    var points=new List<Vector3>();for(var p=n;p!=null;p=p.Previous)points.Add(p.Point);
                    points.Reverse();Path=points.ToArray();return;
                }
                expanding=n;neighbor=0;
            }
            var parent=expanding;var offset=directions[neighbor++];if(neighbor==directions.Length)expanding=null;
            var point=parent.Point+offset;
            if(point.Y<MathF.Min(start.Y,goal.Y)-32||point.Y>MathF.Max(start.Y,goal.Y)+128||Vector3.Distance(point,start)>2048||Vector3.Distance(point,goal)>Vector3.Distance(start,goal)+128)continue;
            var d=(point-start)/4;var cell=new Cell((int)MathF.Round(d.X),(int)MathF.Round(d.Y),(int)MathF.Round(d.Z));
            if(closed.Contains(cell))continue;var cost=parent.Cost+offset.Length();
            if(costs.TryGetValue(cell,out var old)&&old<=cost||!collision.Clear(parent.Point,point))continue;
            costs[cell]=cost;open.Enqueue(new(cell,point,cost,parent),cost+Vector3.Distance(point,goal));
        }
    }
}
internal static class FlightNavigationPolicy
{
    public static bool CanContinueChecked(Vector3 position,Vector3 start,Vector3 end,TimeSpan age){
        if(age<TimeSpan.Zero || age>TimeSpan.FromMilliseconds(350))return false;
        var leg=end-start;
        var length=leg.Length();
        if(length<1)return false;
        var direction=leg/length;
        var progress=Vector3.Dot(position-start,direction);
        return progress>=0 && progress<length-1 &&
            Vector3.DistanceSquared(position,start+progress*direction)<=.15f*.15f;
    }
    public static Vector3 InputAxes(float relativeHeading,Vector3 delta,bool throughPoint){
        // Pitch carries the vertical component. Scaling drive by horizontal
        // distance a second time would drop thrust during a vertical climb.
        float drive=throughPoint?1f:Math.Clamp(delta.Length()/3,.15f,1);
        float pitch=MathF.Atan2(delta.Y,new Vector2(delta.X,delta.Z).Length());
        return new(MathF.Sin(relativeHeading)*drive,pitch,MathF.Cos(relativeHeading)*drive);
    }
    public static bool WithinCeiling(Vector3 from,Vector3 to,float? ceiling)=>
        ceiling==null || to.Y<=ceiling.Value+.05f || to.Y<=from.Y && from.Y>ceiling.Value;
    public static Vector3 LandingApproach(Vector3 floor,float? ceiling)=>
        floor with{Y=MathF.Max(floor.Y,MathF.Min(floor.Y+4,ceiling??float.PositiveInfinity))};
    public static bool StalledClimb(Vector3 position,Vector3 target)=>
        target.Y-position.Y>1 && CollisionRouteSearch.Horizontal(position,target)<1;
    public static bool Prefer(bool allowed,bool enabled,bool requested,float distance)=>allowed&&enabled&&(requested||distance>=80);
    public static bool Arrived(Vector3 position,Vector3 goal,float range)=>CollisionRouteSearch.Horizontal(position,goal)<=MathF.Max(.5f,range)&&MathF.Abs(position.Y-goal.Y)<=1;
    public static bool CanSupply(float forward,float left,float up,float turn)=>float.IsFinite(forward)&&float.IsFinite(left)&&float.IsFinite(up)&&float.IsFinite(turn)&&forward==0&&left==0&&up==0&&turn==0;
}

internal sealed class FlightWaypointProgress
{
    private Vector3? target;
    private float closest;
    public void Reset()=>target=null;
    public bool Advanced(Vector3 position,Vector3 waypoint)
    {
        float distance=Vector3.Distance(position,waypoint);
        if(target==waypoint && distance>closest-.4f)return false;
        target=waypoint;
        closest=distance;
        return true;
    }
}
