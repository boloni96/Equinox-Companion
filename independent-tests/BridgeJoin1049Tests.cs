using System.Numerics;
using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class BridgeJoin1049Tests
{
    // A one-way bridge. Its only opening around the rail lies between grid
    // nodes. A projection on the surface below must never connect the decks.
    private sealed class Bridge(float opening, bool lower=false, bool closed=false, bool interrupt=false):IWalkingCollision
    {
        internal int Samples;
        internal bool Yielded;
        public bool Ground(Vector3 near,out Vector3 ground)
        {
            ground=near with {Y=0};
            if(near.X==7 && near.Z==opening)
            {
                Samples++;
                if(lower)ground.Y=-3;
                return true;
            }
            return near.Z==0 && near.X is >=0 and <=14 && near.X%2==0;
        }
        public bool Traverse(Vector3 from,Vector3 to)
        {
            if(from.X>=to.X || from.X<7 && to.X>7)return false;
            if(from.X==7)
            {
                if(interrupt && !Yielded)
                {
                    Yielded=true;
                    throw new NavigationSliceExpiredException();
                }
                if(closed)return false;
            }
            return true;
        }
    }

    [ModuleInitializer]
    internal static void Run()
    {
        static CollisionRouteSearch Find(Bridge bridge)
        {
            var search=new CollisionRouteSearch(bridge,Vector3.Zero,new(14,0,0),.3f);
            for(int i=0;i<1000 && !search.Finished;i++)search.Advance(milliseconds:5,edgeBudget:1);
            if(!search.Finished)throw new Exception("Bridge connection exceeded the search budget");
            return search;
        }
        foreach(var width in new[]{.375f,-.375f,.75f,-.75f})
        {
            var bridge=new Bridge(width,interrupt:true);
            var search=Find(bridge);
            if(search.DiagnosticSnapshot() is not {BendProbes:>0,CheckedBend:{X:7} trace} || trace.Z!=width)
                throw new Exception("Missing verified bridge bend in navigation report");
            if(!bridge.Yielded || search.BudgetYields!=1 || search.Path is not {} path ||
                !path.Contains(new Vector3(7,0,width)) || path[0]!=Vector3.Zero || path[^1]!=new Vector3(14,0,0) ||
                !path.Zip(path.Skip(1)).All(pair=>bridge.Traverse(pair.First,pair.Second)))
                throw new Exception("Bridge turn did not resume with both directed sweeps verified");
        }
        foreach(var denied in new[]{new Bridge(.375f,lower:true),new Bridge(.375f,closed:true)})
            if(Find(denied).Path!=null || denied.Samples==0)
                throw new Exception("A lower deck or blocked rejoin must not yield a path");
        Console.WriteLine("Bridge joins · 6 cases passed");
    }
}
