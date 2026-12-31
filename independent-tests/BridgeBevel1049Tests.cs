using EquinoxCompanion;
using System.Numerics;
using System.Runtime.CompilerServices;

internal static class BridgeBevel1049Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        static void Check(bool condition,string name)
        {
            if(!condition)throw new InvalidOperationException("Bridge support · "+name);
        }

        // Normals from the New Gridania .1048 seed and two failed side probes.
        // Adjacent tread heights are simulated, not guaranteed by the report.
        var near=new Vector3(23.203094f,1.2f,24.053053f);
        var hit=near with{Y=1.2961364f};
        foreach(var normal in new Vector3[]{
            new(-1.2845644f,.927331f,-.7870916f),
            new(-.17396896f,.117355905f,-.072060205f),
            new(-.14317577f,.11735655f,-.12229772f)}){
            Check(!WalkingSupportNormal.Walkable(normal),"general slope threshold unchanged");
            bool Supported(Func<Vector3,Vector3?> sample)=>WalkingSupportSeam.SmallBevel(near,hit,normal,sample);
            Check(Supported(p=>p with{Y=p.X>hit.X?1.2f:1.17f}),"short rib between ordinary treads");
            Check(!Supported(p=>p.X<hit.X?p with{Y=1.2f}:null),"no support beyond the joint");
            Check(!Supported(p=>Vector3.Distance(p,hit)>.2f?null:p with{Y=1.2f}),"short isolated lip");
            Check(!Supported(p=>p with{Y=p.X>hit.X?1.2f:-2.83f}),"floor under the bridge");
            Check(!Supported(p=>p with{Y=1.1f}),"raised obstacle");
            Check(!Supported(p=>p with{Y=hit.Y-.14f}),"reject a high lip even between stable floors");
            Check(!Supported(p=>p with{Y=1.38f}),"deep groove");
            Check(!Supported(p=>p with{Y=Vector3.Distance(p,hit)>.2f?1.29f:1.2f}),"continuing incline");
        }
        foreach(var n in new[]{Vector3.Zero,-Vector3.UnitY,Vector3.UnitX,new Vector3(1,.5f,0)})
            Check(!WalkingSupportSeam.SmallBevel(near,hit,n,p=>p with{Y=1.2f}),"steep wall or invalid face");
        Check(!WalkingSupportSeam.SmallBevel(near with{Y=.9f},hit,new(1,.62f,0),p=>p with{Y=1.2f}),
            "hit too high above current step");
        int calls=0;
        Check(WalkingSupportSeam.SmallBevel(near,near,new(1,.75f,0),p=>{calls++;return p;}) && calls==2,
            "existing shallow bevel keeps its two-probe path");

        var a=new Vector3(-.55f,0,0);var b=-a;
        var deck=new Deck();
        Check(deck.Traverse(a,b) && deck.Traverse(b,a) && deck.Faces>0,"swept crossing in both directions");
        Check(!new Deck{Rail=true}.Traverse(a,b),"rail still stops the body sweep");
        Check(!new Deck{Edge=true}.Traverse(a,b),"missing lateral support still stops the sweep");
        Console.WriteLine("1049 · bridge joints, combined deck sweeps and edge guards passed");
    }

    private sealed class Deck:IWalkingCollision
    {
        internal bool Rail,Edge;
        internal int Faces;
        private Vector3? Tread(Vector3 p)=>MathF.Abs(p.X)<.07f || Edge && p.Z>.45f?null:p with{Y=0};
        public bool Ground(Vector3 p,out Vector3 floor)
        {
            if(Tread(p) is {} ground){floor=ground;return true;}
            floor=p with{Y=.11f};
            if(Edge && p.Z>.45f)return false;
            Faces++;
            return WalkingSupportSeam.SmallBevel(p,floor,new(1,.62f,0),Tread);
        }
        public bool Traverse(Vector3 from,Vector3 to)=>WalkingGroundTraversal.Check(this,from,to,
            (a,b)=>Rail && MathF.Min(a.X,b.X)<.1f && MathF.Max(a.X,b.X)>=.1f,out _);
    }
}
