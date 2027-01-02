using EquinoxCompanion;
using System.Runtime.CompilerServices;

internal static class EmptyWithdrawal1090Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why){
            if(!ok)throw new Exception("Empty withdrawal · "+why);
            checks++;
        }
        var t=DateTimeOffset.UnixEpoch;
        static void Finish(RetrievalRun run,DateTimeOffset now){
            for(int i=0;i<100 && run.Running;i++)run.Tick(now.AddMilliseconds(i*250));
            if(run.Running)throw new Exception("Withdrawal stalled");
        }
        var ids=Enumerable.Range(1,10).Select(i=>(ulong)i).ToArray();
        var p=new Bell();
        var run=new RetrievalRun(p);
        var ore=new RetrievalEntry(100,"Ore",5);
        // Nine empty ordinary inventories. Listing slots, gil and ventures
        // are not part of the item read path. Cached stock may be stale.
        p.Count[1]=3;
        p.Available[1]=2;
        run.Start([2,3,1,4,5,6,7,8,9,10],[ore],false,t,2);
        Finish(run,t);
        Check(run.SkippedEmpty==9 && p.Selected.SequenceEqual(new ulong[]{1}) &&
            p.Opened.SequenceEqual(p.Selected),"ten retainers with two stale preferred holders");
        Check(p.Received==2 && p.Released==1 && run.Status.Contains("missing"),"partial stock and no false completion");
        p.Selected.Clear();p.Opened.Clear();p.Count.Clear();
        run.Start(ids,[ore],false,t,allAvailable:true);
        Finish(run,t);
        Check(p.Selected.Count==0 && p.Opened.Count==0 && run.SkippedEmpty==10 &&
            p.Released==2 && run.Status.StartsWith("Complete"),"empty all-available run leaves without opening inventory");
        p.Count[2]=null;p.Count[3]=1;p.Available[3]=5;p.WaitOnce=true;
        run.Start(ids,[ore],false,t);
        Finish(run,t);
        Check(p.Opened.SequenceEqual(new ulong[]{2,3}) && p.Received==7 && run.SkippedEmpty==1 &&
            p.Selected.SequenceEqual(new ulong[]{2,2,3}),"unknown count visited and in-progress selection never skipped");
        Check(p.Released==3 && run.Status.StartsWith("Complete"),"exact goal still ends early");

        var requested=new HashSet<uint>{2};
        var empty=new HashSet<uint>();
        var rows=Enumerable.Range(0,175).Select(i=>new ChestStack((uint)(10000+i/25),i%25,0,0,false,0))
            .Concat(Enumerable.Range(0,18).Select(i=>new ChestStack(12001,i,(uint)i+2,0,false,9999))).ToArray();
        foreach(int? used in new int?[]{null,-1,1,175,255})
            Check(StorageVisit.CheckWithdrawal(used,empty,null),"only an exact zero skips");
        Check(!StorageVisit.CheckWithdrawal(0,empty,null),"no crystal lookup needed");
        Check(StorageVisit.CheckWithdrawal(0,requested,null),"unknown crystal stock");
        Check(StorageVisit.CheckWithdrawal(0,requested,rows[..^1]),"partial crystal snapshot");
        Check(!StorageVisit.CheckWithdrawal(0,requested,rows),"complete empty snapshot");
        rows[175]=rows[175] with{Quantity=27};
        Check(StorageVisit.CheckWithdrawal(0,requested,rows),"crystal-only stock");
        Check(!StorageVisit.CheckWithdrawal(0,new HashSet<uint>{3},rows),"other crystal type");
        rows[175]=rows[175] with{Quantity=0,Item=7};
        Check(StorageVisit.CheckWithdrawal(0,requested,rows),"inconsistent crystal slot");
        var goals=new Dictionary<uint,int>{{2,20},{3,int.MaxValue},{19,30},{100,4}};
        int Held(uint item)=>item switch{2=>20,3=>9999,19=>4,_=>throw new Exception("unexpected lookup")};
        Check(StorageVisit.OutstandingCrystals(goals,Held,RetrievalQuality.Any).SetEquals(new uint[]{19}),
            "only unsatisfied crystals with capacity");
        Check(StorageVisit.OutstandingCrystals(goals,Held,RetrievalQuality.HqOnly).Count==0,"HQ never needs crystals");
        var rule=new StorageRoute(0,1,[],[100]);
        bool Crystal(StorageRoute route,IReadOnlySet<uint>? held=null)=>
            StorageVisit.NeedsCrystalInventory([route],_=>29,held);
        Check(!Crystal(rule) && Crystal(rule with{Items=[19]}) && Crystal(rule with{Categories=[29]}),
            "ordinary routing and explicit crystal items or categories");
        Check(!Crystal(rule with{AllItems=true},empty) && Crystal(rule with{AllItems=true},requested),
            "empty deposit hints are safe without crystals in bags");
        Check(!Crystal(rule with{AllItems=true,Quality=RetrievalQuality.HqOnly}) &&
            !Crystal(rule with{Items=[2],Amounts=new(){{2,0}}}),"respect quality and amount");
        Console.WriteLine($"PASS · {checks} empty withdrawal checks");
    }

    private sealed class Bell:IRetrievalPort
    {
        internal Dictionary<ulong,int?> Count=[];
        internal Dictionary<ulong,int> Available=[];
        internal List<ulong> Selected=[],Opened=[];
        internal int Received,Released;
        internal bool WaitOnce;
        public bool ContextMatches=>true;
        public bool Prepare()=>true;
        public bool CheckWithdrawal(ulong id,IReadOnlyDictionary<uint,int> targets)=>
            StorageVisit.CheckWithdrawal(Count.GetValueOrDefault(id,(int?)0),
                StorageVisit.OutstandingCrystals(targets,Held,RetrievalQuality.Any),null);
        public bool Select(ulong id){
            Selected.Add(id);
            if(!WaitOnce)return true;
            WaitOnce=false;Count[id]=0;return false;
        }
        public bool OpenInventory(ulong id){Opened.Add(id);return true;}
        public RetrievalSlot[] Read(ulong id)=>Available.GetValueOrDefault(id)>0?
            [new(100,Available[id],10000,0)]:[];
        public int Held(uint item)=>Received;
        public bool Withdraw(ulong id,RetrievalSlot slot,int amount){
            Available[id]-=amount;Received+=amount;return true;
        }
        public bool Close(ulong id)=>true;
        public void Release()=>Released++;
    }
}
