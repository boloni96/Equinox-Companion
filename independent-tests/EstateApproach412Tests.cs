using System.Numerics;
using System.Runtime.CompilerServices;
using EquinoxCompanion;
internal static class EstateApproach412Tests
{
    private sealed class Floor:IWalkingCollision
    {
        public bool Ground(Vector3 p,out Vector3 floor){floor=new(p.X,0,p.Z);return MathF.Abs(p.Y)<=.7f&&p.X<=5;}
        public bool Traverse(Vector3 a,Vector3 b)=>a.X<=5&&b.X<=5&&MathF.Abs(a.Y)<.01f&&MathF.Abs(b.Y)<.01f;
    }
    private sealed class Fountain:IWalkingCollision
    {
        public bool Ground(Vector3 p,out Vector3 floor){floor=new(p.X,0,p.Z);return true;}
        public bool Traverse(Vector3 a,Vector3 b)
        {
            for(int i=0;i<=100;i++){
                var p=Vector3.Lerp(a,b,i/100f);
                if(p.X is >=1 and <=5 && p.Z is >=-8 and <=1)return false;
            }
            return true;
        }
    }
    [ModuleInitializer] internal static void Run()
    {
        var c=new Floor();var start=Vector3.Zero;var marker=new Vector3(5,1.25f,0);
        var approach=EstateDoorApproach.Find(c,start,marker,_=>true);
        if(approach is not {} point||point.Y!=0||Vector3.Distance(point,marker)>3.2f)
            throw new Exception("Raised door needs an interaction-range standing point on the floor.");
        var search=new CollisionRouteSearch(c,start,point,.35f);
        for(var i=0;i<30&&!search.Finished;i++)search.Advance(100,100);
        if(search.Path==null)throw new Exception("Raised-door approach should have a short reachable route.");
        if(EstateDoorApproach.Find(c,start,marker,_=>false)!=null)
            throw new Exception("Occluded entrances must not get an interaction point.");
        var near=new Vector3(3,0,0);
        if(EstateDoorApproach.Find(c,near,marker,_=>true)!=near)
            throw new Exception("Already in interaction range should keep the current standing point.");
        var direct=VerifiedWalkingOpening.ShortDirect(c,Vector3.Zero,new(3,0,0));
        if(direct.Length<2||direct[^1]!=new Vector3(3,0,0)||direct.Any(p=>p.Z!=0))
            throw new Exception("Three-yalm entry must keep a checked straight path.");
        if(VerifiedWalkingOpening.ShortDirect(c,new(4,0,0),new(7,0,0)).Length!=0)
            throw new Exception("Short approach must reject unsupported ground.");
        var yard=new Fountain();
        var door=new Vector3(10,.5f,0);
        if(ShortTargetApproach.Find(yard,start,door,3,0,_=>true)!=null)
            throw new Exception("A fountain blocks the straight approach.");
        var detour=Enumerable.Range(1,ShortTargetApproach.CandidateCount-1)
            .Select(i=>ShortTargetApproach.Find(yard,start,door,3,i,_=>true)).FirstOrDefault(route=>route!=null);
        if(detour is not {} path||path.Bend.Z<=0||!yard.Traverse(start,path.Bend)||!yard.Traverse(path.Bend,path.End))
            throw new Exception("A yard door should be reachable via the open side of the fountain.");
        if(Enumerable.Range(0,ShortTargetApproach.CandidateCount)
            .Any(i=>ShortTargetApproach.Find(yard,start,new Vector3(2.8f,0,0),3,i,_=>false)!=null))
            throw new Exception("A nearby bed behind a furnishing still needs a visible interaction point.");
        Console.WriteLine("Estate door floor approach passed.");
    }
}
