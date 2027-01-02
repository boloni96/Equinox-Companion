namespace EquinoxCompanion;

// A stopped load is a request to replan on an explicit Resume. It never owns
// a native action, an external list, a slot or permission to log in.
public sealed class WorkshopSplitPause
{
    public ulong Character {get;set;}
    public ulong Company {get;set;}
    public uint World {get;set;}
    public string House {get;set;}="";
    public string Group {get;set;}="";
    public string Stage {get;set;}="";
    public string PendingList {get;set;}="";
    public Dictionary<uint,uint> OtherOrders {get;set;}=[];
    public Dictionary<uint,uint> LiveGoals {get;set;}=[];
    public Dictionary<uint,uint> FallbackGoals {get;set;}=[];
    public Dictionary<uint,bool> RetainerFlags {get;set;}=[];
    public bool Tracking {get;set;}
    public bool ReplanOnReturn {get;set;}
    public string Through {get;set;}="";
    public int Completed {get;set;}
    public RetrievalEntry[] Items {get;set;}=[];
    public bool Automatic {get;set;}
    public bool StopAfter {get;set;}
    public bool Ahead {get;set;}
    public bool CurrentGroupOnly {get;set;}
    public bool Gathering {get;set;}
    public bool Deferred {get;set;}
    public int Waves {get;set;}
    public int AheadLoads {get;set;}
    public int Quality {get;set;}
    public int Reserve {get;set;}
    public int WaveLimit {get;set;}=int.MaxValue;
    public int TurnLimit {get;set;}=int.MaxValue;
    public Dictionary<uint,int> Coverage {get;set;}=[];
    public Dictionary<uint,long> ExpectedStock {get;set;}=[];
    public WorkshopMaterialFloor[] AtStop {get;set;}=[];
    public WorkshopMaterialFloor[] Gains {get;set;}=[];

    internal int Load=>Ahead?Math.Max(1,AheadLoads):Waves+1;
    // An attached load must still verify its deposit. A fresh stock-based
    // replan must not wait for amounts from a list that was abandoned.
    internal Dictionary<uint,long> ExpectedAfterResume(bool attaching)=>
        Tracking && Gathering && !attaching?[]:new(ExpectedStock);

    internal static WorkshopSplitPause Capture(WorkshopQueueSave q,uint world,ulong company,
        string group,bool automatic,int quality,int reserve)=>new()
    {
        Character=q.Character,World=world,Company=company,House=q.House,
        Group=group,Through=q.SplitThroughGroup,Completed=q.Completed,Items=q.Items.ToArray(),
        Automatic=automatic,Quality=quality,Reserve=reserve
    };

    internal bool Matches(WorkshopQueueSave q,ulong owner,uint world,ulong company)=>
        Character!=0 && owner==Character && owner==q.Character && World!=0 && world==World &&
        (q.World==0 || q.World==world) && Company!=0 && company==Company && House==q.House &&
        Group.Length!=0 && WorkshopPolicy.Next(q)?.WorkshopGroup==Group && Through==q.SplitThroughGroup &&
        Completed==q.Completed && Items.SequenceEqual(q.Items) && WorkshopQueueBook.CanSwitch(q) &&
        Quality is >=0 and <=2 && Reserve is >=0 and <=30 && Waves is >=0 and <int.MaxValue &&
        AheadLoads is >=0 and <int.MaxValue && WaveLimit>0 && TurnLimit>0 &&
        (Automatic || !Ahead && !Deferred && !StopAfter) &&
        (Deferred ? q.BatchCheckpoint is {SplitRun:true,SplitReturning:false,VerifyFrames:false,
                Lists:0,ListId:0,Outputs.Length:0,FollowUp:WorkshopBatchFollowUp.Artisan} b &&
                b.Matches(q,owner,world,company) && b.SplitThroughGroup==Through && b.Quality==Quality
                && b.Stage is "Review" or "Travel" or "Storage"
            : q.BatchCheckpoint==null);

    // Keep only the original run's confirmed gains. A changed stack after
    // stopping can still be used in the live plan, never entrusted as a gain.
    internal void SaveGains(WorkshopSplitDeposit load)
    {
        AtStop=load.Start;
        Gains=load.Start.Select(s=>new WorkshopMaterialFloor(s.Item,load.Normal.GetValueOrDefault(s.Item),
            load.High.GetValueOrDefault(s.Item))).ToArray();
    }

    internal (WorkshopMaterialFloor[] Floors,Dictionary<uint,int> Limits) RestoreGains(
        ChestStack[] bags,IReadOnlyDictionary<uint,uint>? other)
    {
        var live=WorkshopMaterialReturn.Snapshot(AtStop,bags).ToDictionary(s=>s.Item);
        var amounts=Gains.ToDictionary(s=>s.Item);
        var floors=new List<WorkshopMaterialFloor>();
        var limits=new Dictionary<uint,int>();
        foreach(var row in AtStop)
        {
            if(!Automatic || !amounts.TryGetValue(row.Item,out var gain) ||
                live[row.Item]!=row || other?.GetValueOrDefault(row.Item)>0 ||
                gain.Nq<0 || gain.Hq<0 || gain.Nq>row.Nq || gain.Hq>row.Hq || gain.Nq+gain.Hq<=0)continue;
            floors.Add(new(row.Item,row.Nq-gain.Nq,row.Hq-gain.Hq));
            limits.Add(row.Item,checked(gain.Nq+gain.Hq));
        }
        return (floors.ToArray(),limits);
    }
}
