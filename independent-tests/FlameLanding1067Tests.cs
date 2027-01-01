using System.Numerics;
using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class FlameLanding1067Tests
{
    // Positions and the face normal are from the two Ul'dah visits.
    // The export did not record neighboring hits. Model good and bad ones.
    private static readonly Vector3 Contact=new(-115.81144f,3.8227055f,-105.7947f);
    private static readonly Vector3 Normal=new(-3.5554566f,4.0887527f,3.759147f);
    private static readonly Vector3 Across=Vector3.Normalize(Normal with{Y=0});
    private static float Side(Vector3 p)=>Vector3.Dot(p-Contact,Across);

    [ModuleInitializer] internal static void Run()
    {
        int tests=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Flame landing · "+reason);
            tests++;
        }
        var start=new Vector3(-150.6925f,-3.2880316f,-166.13829f);
        var join=new Vector3(-115.12908f,4,-107.30198f);
        var qm=new Vector3(-143.45007f,4.5499268f,-108.537415f);
        var officer=new Vector3(-144.39618f,4.1f,-107.22516f);
        Check(FlameCounterApproach.AvoidEdge(130,1002390,start,qm),"quartermaster trip");
        Check(FlameCounterApproach.AvoidEdge(130,1002391,join,officer),"supply officer trip");
        Check(!FlameCounterApproach.AvoidEdge(130,1002390,officer,qm),"short counter switch");
        Check(!FlameCounterApproach.AvoidEdge(132,1002390,start,qm) &&
            !FlameCounterApproach.AvoidEdge(130,1002393,start,qm) &&
            !FlameCounterApproach.AvoidEdge(130,1002390,start,Vector3.Zero),"other maps, NPCs and destinations");
        Vector3[] avoid=[FlameCounterApproach.LandingEdge];
        Check(!AvoidStalledTargets.ClearOfBlocked(join,Contact,avoid),"reject failed approach");
        Check(AvoidStalledTargets.ClearOfBlocked(Contact,join,avoid),"can leave the exclusion");
        Check(AvoidStalledTargets.ClearOfBlocked(join,join-2*Vector3.UnitX,avoid),"retain the previous junction");
        Check(!AvoidStalledTargets.ClearOfBlocked(Contact-Across,Contact+Across,avoid),"no shortcut through the edge");
        Check(AvoidStalledTargets.ClearOfBlocked(Contact-Across+3*Vector3.UnitY,Contact+Across+3*Vector3.UnitY,avoid),
            "another floor unaffected");
        float y=Vector3.Normalize(Normal).Y;
        Check(y is >.619f and <.621f && !WalkingSupportNormal.Walkable(Normal),"preserve normal slope limit");
        int probes=0;
        Vector3? Floor(Vector3 p){probes++;return p with{Y=Side(p)<0?4f:3.8f};}
        Check(WalkingSupportSeam.SmallBevel(Contact,Contact,Normal,Floor,out var samples) && probes==4 &&
            samples.InnerUp==4f && samples.OuterDown==3.8f,"stable ordinary treads on both sides");
        bool Face(Func<Vector3,Vector3?> sample)=>WalkingSupportSeam.SmallBevel(Contact,Contact,Normal,sample);
        Check(!Face(p=>Side(p)<0?Floor(p):null),"ledge");
        Check(!Face(p=>Side(p)>.22f?null:Floor(p)),"outer support missing");
        Check(!Face(p=>p with{Y=Side(p)<0?4f:3.54f}),"deep drop");
        Check(!Face(p=>p with{Y=Side(p)<0?3.8f:4f}),"opposite slope");
        Check(!Face(p=>p with{Y=Side(p)<0?3.99f:3.89f}),"contact below steps");
        Check(!Face(p=>p with{Y=Side(p)<0?3.78f:3.68f}),"contact above steps");
        Check(!Face(p=>p with{Y=Contact.Y-.5f*Side(p)}),"continuing incline");
        Check(!Face(p=>p with{Y=Side(p)<0?float.NaN:3.8f}),"nonfinite sample");
        Check(!WalkingSupportSeam.SmallBevel(Contact,Contact,-Normal,Floor),"underside");
        Check(!WalkingSupportSeam.SmallBevel(Contact,Contact,Vector3.UnitX,Floor),"vertical face");
        Check(!WalkingSupportSeam.SmallBevel(Contact+Vector3.UnitY,Contact,Normal,Floor),"excessive actor offset");
        var deck=new Landing();
        var top=(Contact-Across*.9f) with{Y=4};
        var bottom=(Contact+Across*.9f) with{Y=3.8f};
        Check(deck.Traverse(Contact,top) && deck.Traverse(top,bottom) &&
            deck.Traverse(bottom,top),"recover and traverse checked steps");
        Check(!new Landing{Rail=true}.Traverse(Contact,top),"body obstruction");
        Check(!new Landing{Drop=true}.Traverse(Contact,top),"missing side of the footprint");
        var wait=new WalkingGroundReadiness();
        var t=DateTimeOffset.UnixEpoch;
        Check(wait.MayWait(Contact,130,1,t,2) && !wait.MayWait(Contact,130,1,t.AddSeconds(2),2) &&
            wait.MayWait(Contact,130,1,t.AddSeconds(4),10) && !wait.MayWait(Contact,130,1,t.AddSeconds(10),10),
            "the first retry does not reset the support clock");
        Console.WriteLine($"PASS Flame landing 1067 · {tests} checks");
    }

    private sealed class Landing:IWalkingCollision
    {
        internal bool Rail,Drop;
        private Vector3? Floor(Vector3 p)
        {
            if(Drop && Vector3.Dot(p-Contact,new Vector3(Across.Z,0,-Across.X))>.45f)return null;
            float s=Side(p);
            if(MathF.Abs(s)<.035f)return null;
            return p with{Y=s<0?4f:3.8f};
        }
        public bool Ground(Vector3 p,out Vector3 floor)
        {
            if(Floor(p) is {} normal){floor=normal;return true;}
            floor=p with{Y=Contact.Y};
            return MathF.Abs(Side(p))<.035f && WalkingSupportSeam.SmallBevel(p,floor,Normal,Floor);
        }
        public bool Traverse(Vector3 a,Vector3 b)=>WalkingGroundTraversal.Check(this,a,b,(x,y)=>Rail,out _);
    }
}
