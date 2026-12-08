using System.Numerics;
namespace EquinoxCompanion;
// Validate the map's road line as small supported steps before expanding a grid.
// Artwork supplies X/Z only. Ground height and every connection come from geometry.
internal sealed class WalkingRoadSeed(IWalkingCollision collision,Vector3 start,IReadOnlyList<Vector3> guide,bool preserveBends=false,bool matchHeight=false)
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
    public void Step(){
        if(Finished)return;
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
        if(!collision.Ground(probe,out var floor)){BlockedPoint=probe;StopReason=$"Ground unavailable at {probe}";Finished=true;return;}
        if(MathF.Abs(floor.Y-current.Y)>.45f){BlockedPoint=floor;StopReason=$"Step height rejected from {current} to {floor}";Finished=true;return;}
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
            BlockedPoint=floor;StopReason=$"Connection blocked from {current} to {floor}: {rejection??"unspecified collision rejection"}";Finished=true;return;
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
