using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;
using Gc=EquinoxCompanion.GcRequestPolicy;

internal static class GcRequests1004Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("GC requests · "+label);
            checks++;
        }
        long reset=new DateTimeOffset(2026,12,30,20,0,0,TimeSpan.Zero).ToUnixTimeSeconds();
        Check(Gc.NextReset(reset-1)==reset && Gc.NextReset(reset)==reset+86400,"roll at 20:00 UTC");
        var ore=new GcRequest(16,200,10,true,true,12500,150,3);
        var tool=new GcRequest(9,201,6,false,false,8200,120,4);
        Check(!Gc.Valid([ore,ore]) && !Gc.Valid([tool with{Quantity=0}]),"reject duplicate jobs or missing quantities");
        var saved=Gc.Save(null,reset-80,true,[ore,tool]);
        Check(Gc.Today(saved,reset-1) && !Gc.Today(saved,reset),"expire precisely at reset");
        var timer=ore with{Done=false,Owned=0,Exp=0,Seals=0,Bonus=false};
        var refreshed=Gc.Save(saved,reset-20,false,[timer,tool]);
        Check(refreshed.Officer && refreshed.Rows.Single(r=>r.Job==16)==(ore with{Owned=0}) &&
            !Gc.Need(refreshed.Rows).ContainsKey(200),"Timers refreshes counts without losing officer rewards or reopening a hand-in");
        bool rejected=false;
        try{Gc.Save(saved,reset-10,false,[tool]);}catch(InvalidOperationException){rejected=true;}
        Check(rejected,"ignore an incomplete replacement on the same day");
        var tomorrow=Gc.Save(saved,reset,false,[timer]);
        Check(!tomorrow.Officer && Gc.Need(tomorrow.Rows)[200]==10,"same item can be requested again on the next day");

        var roster=new VentureRoster(17,42,reset-90,[new("11","Retainer",5,30,0,0)],1);
        string old=JsonSerializer.Serialize(roster);
        Check(!old.Contains("GcRequests") && JsonSerializer.Deserialize<VentureRoster>(old)?.GcRequests==null,
            "legacy roster stays unchanged");
        var copy=JsonSerializer.Deserialize<VentureRoster>(JsonSerializer.Serialize(roster with{GcRequests=refreshed}))!;
        Check(copy.GcRequests is {} gc && gc.Rows.SequenceEqual(refreshed.Rows) && gc.Reset==reset &&
            copy.Rows.SequenceEqual(roster.Rows) && copy.Tokens==17 && copy.Seen==roster.Seen,
            "paired roster round trip preserves bell data and each job");

        var other=tool with{Owned=5};
        var main=tool with{Quantity=4,Owned=4};
        var shield=tool with{Job=10,Item=202,Quantity=1,Owned=0};
        var live=tool with{Owned=6,Bonus=true,Seals=240,Exp=16400};
        Check(Gc.Pending([timer,tool],[shield,live,ore],reset,reset-1) is [var next] && next==live,
            "skip completed jobs, use current rewards and bag counts, leave unselected requests alone");
        Check(Gc.Pending([timer],[ore],reset,reset-1) is [] && Gc.Pending([ore],[timer],reset,reset-1) is [],
            "completed stops need no turn-ins and cannot reopen");
        Check(Gc.Pending([tool],[live],reset,reset)==null,"expire a route at the daily reset");
        Check(Gc.Pending([tool,tool],[live],reset,reset-1)==null && Gc.Pending([tool],[live,live],reset,reset-1)==null &&
            Gc.Pending([],[live],reset,reset-1)==null,"reject invalid or empty selections and duplicate live jobs");
        Check(Gc.Pending([tool,shield],[live],reset,reset-1)==null &&
            Gc.Pending([tool],[live with{Job=10}],reset,reset-1)==null &&
            Gc.Pending([tool],[live with{Quantity=5}],reset,reset-1)==null &&
            Gc.Pending([tool],[live with{Item=202}],reset,reset-1)==null,
            "reject the entire stop on missing or mismatched requests");
        Check(Gc.Need([tool])[201]==2 && Gc.Need([other])[201]==1,"distinct recipient shortages for the same item");
        Check(Gc.Need([tool,tool,tool with{Job=10}])[201]==8,"two jobs share one bag count and a repeated row counts once");
        var totals=Gc.Combine("main",[("main",[main]),("one",[tool,ore]),("two",[other,shield]),("one",[tool])]);
        Check(totals.Count==2 && totals[201]==7 && totals[202]==1,"include the main's full demand and only outstanding remote quantities");
        var recipes=new Dictionary<uint,RetrievalRecipe[]>{
            [201]=[new(101,201,1,[new(203,"Ingot",1)],"BSM")],
            [202]=[new(102,202,1,[new(203,"Ingot",1)],"ARM")],
            [203]=[new(103,203,2,[new(200,"Ore",3)],"BSM")]};
        var plan=CraftingPreparation.Build(totals.Select(p=>new RetrievalEntry(p.Key,p.Key.ToString(),p.Value)),
            recipes,new Dictionary<uint,int>{{201,4}},new Dictionary<uint,int>(),true);
        Check(plan.Steps.Single(s=>s.ItemId==201).Crafts==3,"apply the main's four copies exactly once");
        Check(plan.Steps.Single(s=>s.ItemId==203).Crafts==2 && plan.Missing.Single() is {ItemId:200,Quantity:6},
            "merge the two recipes' subcraft demand before rounding up to whole batches");
        Console.WriteLine($"PASS Companion 1004 · {checks} daily Grand Company request checks");
    }
}
