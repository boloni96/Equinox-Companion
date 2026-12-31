using System.Numerics;
using System.Runtime.CompilerServices;
using A=EquinoxCompanion.GatheringApproach;

internal static class GatheringApproachTests
{
    private sealed record Node(string NodeType);
    private sealed record Item(uint ItemId);
    private sealed record Window(int Start,int End)
    {
        public bool InRange(int now)=>Start<=now && now<End;
    }
    private sealed record Candidate(Node Node,Item Item,Window Time);
    private sealed class Active : List<Candidate>
    {
        public Dictionary<Node,Window> DebugVisitedTimedLocations=new();
        internal Candidate? _currentItem;
    }
    private sealed class Engine
    {
        public static int AdjustedServerTime=>50;
        public Active _activeItemList=new();
        public Vector3 CurrentDestination;
        public string AutoStatus="Idle...";
    }
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string test)
        {
            if(!ok)throw new InvalidOperationException("GatherBuddy approach · "+test);
            checks++;
        }
        var auto=new Engine();
        var idle=A.Read(auto);
        Check(!idle.Moving && idle.Timed=="","no idle hold");
        auto.AutoStatus="Moving to far node...";
        var moving=A.Read(auto);
        Check(moving.Moving,"ordinary far node");
        auto.AutoStatus="Player is busy...";
        auto.CurrentDestination=new Vector3(12,2,33);
        Check(A.Read(auto).Moving,"a real path survives a generic status");
        auto.AutoStatus="Waiting for GP to regenerate...";auto.CurrentDestination=default;
        Check(A.Read(auto).Moving,"dismounted and waiting at the node");
        var list=auto._activeItemList;
        var timed=new Candidate(new("Legendary"),new(321),new(40,60));
        list.Add(timed with{Time=new(51,65)});
        auto.AutoStatus="Idle...";
        Check(A.Read(auto)==idle,"future node cannot stall the route");
        list.Add(timed);
        var open=A.Read(auto);
        Check(open.Timed=="Legendary #321","open timed node before approach");
        list.DebugVisitedTimedLocations[timed.Node]=timed.Time;
        Check(A.Read(auto)==idle,"visited window is done even with an unfinished order");
        list.Clear();
        list.Add(timed with{Node=new("Unspoiled"),Time=new(1,50)});
        Check(A.Read(auto)==idle,"expired unspoiled target");
        list.Add(timed with{Node=new("Unspoiled")});
        Check(A.Read(auto).Timed=="Unspoiled #321","unspoiled still available");
        list.Clear();list.Add(timed with{Node=new("Ephemeral")});list._currentItem=list[0];
        Check(A.Read(auto) is {Moving:true,Timed:""},"one ephemeral trip");
        Check(A.Read(new{AutoStatus="Moving to node..."}).Moving,"public status fallback after a plugin change");

        var a=new A();
        var now=DateTimeOffset.UnixEpoch;
        bool Held(int t,A.Sample status,ulong id=7,int x=0)=>
            a.Wait(id,3,new Vector3(x,0,0),now.AddSeconds(t),status)!=null;
        Check(Held(0,moving) && Held(2,moving,7,9) && Held(3,idle),"approach, arrival gap");
        a.Interaction(7,now.AddSeconds(4));
        Check(!Held(6,moving),"hand off between nodes instead of following the entire list");
        Check(Held(7,open),"a due timed node gets priority even after a regular node");
        a.Engaged(7,now.AddSeconds(8));
        Check(!Held(10,idle),"pause after the visited timed node");
        a.Clear();
        Check(Held(11,moving) && !Held(12,idle,8),"another character cannot inherit an approach");
        Check(Held(13,moving,8) && Held(14,idle,8) && !Held(18,idle,8),"abandoned destination");
        a.Clear();
        for(int t=0;t<180;t+=10)Check(Held(t,moving),"ordinary approach kept alive");
        Check(!Held(180,moving),"unmoving stale destination releases");
        a.Clear();
        for(int t=0;t<425;t+=10)Check(Held(t,open,7,t),"real travel resets the stall clock");
        a.Interaction(7,now.AddSeconds(430));
        Check(!Held(432,moving),"regular handoff after long timed travel");
        Console.WriteLine($"PASS · {checks} GatherBuddy approach checks");
    }
}
