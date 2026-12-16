using System.Numerics;
namespace EquinoxCompanion;
// Validate the map's road line as small supported steps before expanding a grid.
// Artwork supplies X/Z only. Ground height and every connection come from geometry.
internal sealed class WalkingRoadSeed(IWalkingCollision collision,Vector3 start,IReadOnlyList<Vector3> guide,bool preserveBends=false,
    bool matchHeight=false,bool repairCorners=false)
{
    private readonly List<Vector3> points=[start];
    private const int MaxSamples=4097;
    private int next,published;
    public bool HasPublished=>published>0;
    public Vector3[]? TakeSection(bool final){
        var available=points.Count-1-published;
        if(available<=0||(!final&&available<(published==0?6:24)))return null;
        var section=points.GetRange(published,available+1).ToArray();
        published=points.Count-1;
        return section;
    }
    private int shortcutIndex=-1,shortcutAttempt=-1;
    private List<Vector3>? shortcut;
    private bool TryShortcut(){
        if(shortcut==null){
            if(shortcutAttempt==next)return false;
            shortcutAttempt=next;
            var current=points[^1];var arc=0f;var prior=current;var candidate=-1;
            for(var i=next;i<guide.Count&&i<=next+32;i++){
                arc+=CollisionRouteSearch.Horizontal(prior,guide[i]);prior=guide[i];
                if(arc>20)break;
                var distance=CollisionRouteSearch.Horizontal(current,guide[i]);
                if(i>next&&distance>=2&&distance<=12&&arc>distance+.5f)candidate=i;
            }
            if(candidate<0)return false;
            shortcutIndex=candidate;shortcut=[current];
        }
        var from=shortcut[^1];var delta=guide[shortcutIndex]-from;delta.Y=0;
        if(delta.Length()<.1f){
            if(points.Count+shortcut.Count-1>MaxSamples){shortcut=null;return false;}
            points.AddRange(shortcut.Skip(1));next=shortcutIndex+1;shortcut=null;return true;
        }
        var probe=from+Vector3.Normalize(delta)*MathF.Min(.5f,delta.Length());
        // Commit nothing until the entire shorter connection passes the same
        // support, stair and swept-body checks as the original guide.
        if(!collision.Ground(probe,out var floor)||MathF.Abs(floor.Y-from.Y)>.45f||!collision.Traverse(from,floor)){
            shortcut=null;return false;
        }
        shortcut.Add(floor);return true;
    }
    public bool Finished { get; private set; }
    public string? StopReason { get; private set; }
    public Vector3? BlockedPoint { get; private set; }
    public Vector3[] Points=>points.ToArray();
    public Vector3 End=>points[^1];
    public int Count=>points.Count;
    private int repairs;
    private CornerRepair? repair;
    private sealed class CornerRepair(int anchor,int resume,Vector3 from,Vector3 to,Vector3 block,string reason)
    {
        public readonly int Anchor=anchor,Resume=resume;
        public readonly Vector3 From=from,To=to,Block=block;
        public readonly string Reason=reason;
        public readonly List<Vector3> Candidate=[];
        public int Attempt,Leg;
    }

    private void Blocked(Vector3 block,string reason)
    {
        // On a layered street nothing has been published yet. Try to go around
        // a blocked map cell and rejoin a few cells later, before discarding the
        // entire guide. Rewind only uncommitted probes, never the character.
        if(repairCorners && repairs<4 && !HasPublished && points.Count+48<MaxSamples && next+1<guide.Count)
        {
            int anchor=points.Count-1;
            while(anchor>0 && points.Count-anchor<8 && CollisionRouteSearch.Horizontal(points[anchor],End)<2.5f)anchor--;
            int resume=next;
            float span=CollisionRouteSearch.Horizontal(points[anchor],guide[resume]);
            while(span<7 && resume+1<guide.Count && resume<next+5)
            {
                span+=CollisionRouteSearch.Horizontal(guide[resume],guide[resume+1]);
                resume++;
            }
            if(span<=11 && CollisionRouteSearch.Horizontal(points[anchor],guide[resume])>=3)
            {
                repairs++;
                repair=new(anchor,resume,points[anchor],guide[resume],block,reason);
                return;
            }
        }
        Finished=true;BlockedPoint=block;StopReason=reason;
    }

    private void RepairStep(CornerRepair r)
    {
        // Preserve the candidate across frame budgets. Publish no part of it
        // until the entire bend, including the return to the guide, is checked.
        ReadOnlySpan<float> widths=[0,1.25f,-1.25f,2.5f,-2.5f,3.75f,-3.75f,5,-5];
        if(r.Attempt>=widths.Length)
        {
            Finished=true;BlockedPoint=r.Block;StopReason=r.Reason;repair=null;return;
        }
        var delta=r.To-r.From;
        var offset=Vector3.Normalize(new Vector3(-delta.Z,0,delta.X))*widths[r.Attempt];
        var target=r.Leg==2?r.To:Vector3.Lerp(r.From,r.To,r.Leg==0?.27f:.73f)+offset;
        var from=r.Candidate.Count==0?r.From:r.Candidate[^1];
        var step=target-from;step.Y=0;
        if(step.Length()<.05f)
        {
            if(++r.Leg<3)return;
            if(!matchHeight || MathF.Abs(from.Y-r.To.Y)<=1.25f)
            {
                points.RemoveRange(r.Anchor+1,points.Count-r.Anchor-1);
                points.AddRange(r.Candidate);
                next=r.Resume+1;repair=null;return;
            }
        }
        else if(r.Candidate.Count<48 && collision.Ground(from+Vector3.Normalize(step)*MathF.Min(.5f,step.Length()),out var floor)
            && MathF.Abs(floor.Y-from.Y)<=.45f && collision.Traverse(from,floor))
        {
            r.Candidate.Add(floor);return;
        }
        r.Candidate.Clear();r.Leg=0;r.Attempt++;
    }
    public void Step(){
        if(Finished)return;
        if(repair!=null){RepairStep(repair);return;}
        if(next>=guide.Count||points.Count>=MaxSamples){StopReason=next>=guide.Count?"Guide completed":"Step limit reached";Finished=true;return;}
        if(!preserveBends&&TryShortcut())return;
        var current=points[^1];var delta=guide[next]-current;delta.Y=0;
        if(delta.Length()<.1f){
            if(matchHeight && MathF.Abs(current.Y-guide[next].Y)>1.25f){
                Finished=true;BlockedPoint=guide[next];StopReason="Surface guide reaches a different floor";return;
            }
            next++;return;
        }
        var probe=current+Vector3.Normalize(delta)*MathF.Min(.5f,delta.Length());
        if(!collision.Ground(probe,out var floor)){Blocked(probe,$"Ground unavailable at {probe}");return;}
        if(MathF.Abs(floor.Y-current.Y)>.45f){Blocked(floor,$"Step height rejected from {current} to {floor}");return;}
        if(!collision.Traverse(current,floor)){
            var rejection=collision.TraversalFailure;
            // Map centerlines are only hints. Try a fully checked side passage
            // around a railing/post before abandoning the connected street.
            if(TrySidePass(current,guide[next]))return;
            // A snapped cell may touch a rail beside an otherwise open deck.
            // Rejoin the same guide one cell ahead, across two checked edges.
            if(matchHeight && next+1<guide.Count &&
                CollisionRouteSearch.Horizontal(current,guide[next+1])<=2.8f &&
                TrySidePass(current,guide[next+1],requireGuideHeight:true)){
                next++;
                return;
            }
            Blocked(floor,$"Connection blocked from {current} to {floor}: {rejection??"unspecified collision rejection"}");return;
        }
        points.Add(floor);
    }
    private bool TrySidePass(Vector3 current,Vector3 guidePoint,bool requireGuideHeight=false){
        if(points.Count>MaxSamples-2)return false;
        var delta=guidePoint-current;delta.Y=0;var distance=delta.Length();
        if(distance<.2f)return false;
        var direction=delta/distance;var side=new Vector3(-direction.Z,0,direction.X);
        foreach(var reach in (ReadOnlySpan<float>)[1f,2f]){
            if(requireGuideHeight && reach<2)continue;
            var probe=requireGuideHeight?new Vector3(guidePoint.X,current.Y,guidePoint.Z):current+direction*MathF.Min(reach,distance);
            if(!collision.Ground(probe,out var onward) || requireGuideHeight && MathF.Abs(onward.Y-guidePoint.Y)>1.25f)continue;
            foreach(var width in (ReadOnlySpan<float>)[.75f,1.25f])foreach(var sign in (ReadOnlySpan<float>)[1,-1]){
                var near=Vector3.Lerp(current,onward,.5f)+side*(width*sign);
                if(!collision.Ground(near,out var bend))continue;
                if(!collision.Traverse(current,bend)||!collision.Traverse(bend,onward))continue;
                points.Add(bend);points.Add(onward);return true;
            }
        }
        return false;
    }
}

// Straight approach to an interaction region, checked a half-yalm at a time.
// The marker itself need not be a walkable position (e.g. a raised crystal).
internal sealed class WalkingDirectApproach(IWalkingCollision collision,Vector3 start,Vector3 marker,Func<Vector3,bool> arrived)
{
    private readonly List<Vector3> points=[start];
    private int published;
    public Vector3[] Points=>points.ToArray();
    public bool Finished { get; private set; }
    public bool Arrived { get; private set; }
    public string? Reason { get; private set; }
    public Vector3? RejectedPoint { get; private set; }
    public Vector3[]? TakePrefix(){
        if(points.Count-published<2||!Finished&&Vector3.Distance(points[published],points[^1])<3)return null;
        var result=points.Skip(published).ToArray();published=points.Count-1;return result;
    }
    public void Step(){
        if(Finished)return;
        var current=points[^1];
        if(arrived(current)){Finished=Arrived=true;Reason="Interaction region reached directly";return;}
        var delta=marker-current;delta.Y=0;
        if(delta.Length()<.1f||points.Count>=257){Finished=true;Reason="Direct approach ended without interaction reach";return;}
        var probe=current+Vector3.Normalize(delta)*MathF.Min(.5f,delta.Length());
        if(!collision.Ground(probe,out var floor)){Finished=true;RejectedPoint=probe;Reason="Direct approach has no supported floor";return;}
        if(MathF.Abs(floor.Y-current.Y)>.45f||!collision.Traverse(current,floor)){
            Finished=true;RejectedPoint=floor;Reason=collision.TraversalFailure??"Direct approach step or body clearance rejected";return;
        }
        points.Add(floor);
    }
}

// In layered streets the fastest route can start by moving away from the
// marker. Find a provisional chain of supported positions before spending
// full collision sweeps on it. Never expose a partial or unverified chain.
internal sealed class WalkingFloorProbe
{
    private readonly record struct Cell(int X,int Y,int Z);
    private sealed record Node(Cell Cell,Vector3 Position,float Cost,Node? Previous);
    private readonly IWalkingCollision collision;
    private readonly Vector3 origin,goal;
    private readonly Func<Vector3,bool> arrived;
    private readonly float stride;
    private readonly PriorityQueue<Node,float> open=new();
    private readonly Dictionary<Cell,float> best=[];
    private readonly HashSet<Cell> closed=[];
    private readonly List<Vector3> blocked=[];
    private static readonly (int X,int Z)[] Moves=[(1,0),(-1,0),(0,1),(0,-1),(1,1),(-1,1),(1,-1),(-1,-1)];
    private Node? current;
    private int neighbor;
    private WalkingRoadSeed? checking;
    internal int Expanded { get; private set; }
    internal string? Rejection { get; private set; }
    internal bool Finished { get; private set; }
    internal Vector3[]? Path { get; private set; }
    internal string Status=>checking!=null?"Verifying the route between floors":$"Looking for stairs or a ramp · {Expanded} areas checked";

    internal WalkingFloorProbe(IWalkingCollision collision,Vector3 origin,Vector3 goal,float stride,Func<Vector3,bool> arrived)
    {
        this.collision=collision;this.origin=origin;this.goal=goal;
        this.stride=Math.Clamp(stride,.75f,1.5f);this.arrived=arrived;
        Start();
    }
    private void Start()
    {
        current=null;checking=null;
        best.Clear();open.Clear();closed.Clear();
        var key=new Cell(0,(int)MathF.Round(origin.Y*2),0);
        best[key]=0;open.Enqueue(new(key,origin,0,null),0);
    }
    internal void Step()
    {
        if(Finished)return;
        if(checking is {} seed)
        {
            seed.Step();
            if(seed.Count>1 && arrived(seed.End))
            {
                Path=seed.Points;Finished=true;return;
            }
            if(!seed.Finished)return;
            Rejection=seed.StopReason;
            if(seed.BlockedPoint is not {} failed || blocked.Count>=3)
            {Finished=true;return;}
            blocked.Add(failed);
            Start();
            return;
        }
        if(current==null)
        {
            if(Expanded>=5200 || !open.TryDequeue(out var node,out _)){Finished=true;return;}
            if(!closed.Add(node.Cell))return;
            current=node;neighbor=-1;Expanded++;
        }
        // A frame budget exception may interrupt any ray. Only advance the
        // cursor after all probes for the current candidate have returned.
        if(neighbor<0)
        {
            if(current.Previous!=null && arrived(current.Position))
            {
                var path=new List<Vector3>();
                for(Node? n=current;n!=null;n=n.Previous)path.Add(n.Position);
                path.Reverse();
                checking=new(collision,origin,path,preserveBends:true,matchHeight:true,repairCorners:true);
                return;
            }
            neighbor=0;
        }
        Consider(current,Moves[neighbor]);
        if(++neighbor==Moves.Length)current=null;
    }
    private void Consider(Node from,(int X,int Z) move)
    {
        int x=from.Cell.X+move.X,z=from.Cell.Z+move.Z;
        var sample=new Vector3(origin.X+x*stride,from.Position.Y,origin.Z+z*stride);
        if(!collision.Ground(sample,out var floor) &&
           !collision.Ground(sample+Vector3.UnitY*.4f,out floor) &&
           !collision.Ground(sample-Vector3.UnitY*.4f,out floor))return;
        if(MathF.Abs(floor.Y-from.Position.Y)>1.05f)return;
        var key=new Cell(x,(int)MathF.Round(floor.Y*2),z);
        if(closed.Contains(key))return;
        float cost=from.Cost+Vector3.Distance(from.Position,floor);
        if(best.TryGetValue(key,out var prior) && prior<=cost+.001f)return;
        if(blocked.Any(p=>MathF.Abs(p.Y-floor.Y)<1.25f && CollisionRouteSearch.Horizontal(p,floor)<1.6f) ||
            !collision.GuidePassage(from.Position,floor))return;
        best[key]=cost;
        float estimate=CollisionRouteSearch.Horizontal(floor,goal)+2*MathF.Abs(goal.Y-floor.Y);
        open.Enqueue(new(key,floor,cost,from),cost+1.6f*estimate);
    }
}
