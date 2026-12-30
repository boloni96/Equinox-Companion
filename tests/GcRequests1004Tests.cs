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
        Check(!old.Contains("GcRequests") && !old.Contains("GcAfterDelivery") &&
            JsonSerializer.Deserialize<VentureRoster>(old) is {GcRequests:null,GcAfterDelivery:null},
            "legacy roster stays unchanged");
        var copy=JsonSerializer.Deserialize<VentureRoster>(JsonSerializer.Serialize(roster with{GcRequests=refreshed}))!;
        Check(copy.GcRequests is {} gc && gc.Rows.SequenceEqual(refreshed.Rows) && gc.Reset==reset &&
            copy.Rows.SequenceEqual(roster.Rows) && copy.Tokens==17 && copy.Seen==roster.Seen,
            "paired roster round trip preserves bell data and each job");

        var other=tool with{Owned=5};
        var main=tool with{Quantity=4,Owned=4};
        var shield=tool with{Job=10,Item=202,Quantity=1,Owned=0};
        var live=tool with{Owned=6,Bonus=true,Seals=240,Exp=16400};
        int unlocked=(1<<tool.Job)|(1<<ore.Job);
        Check(Gc.CompleteTimers(unlocked,unlocked) && !Gc.CompleteTimers(0,0) &&
            !Gc.CompleteTimers(unlocked,0) && !Gc.CompleteTimers(unlocked,1<<tool.Job) &&
            !Gc.CompleteTimers(unlocked,unlocked|(1<<shield.Job)),
            "Timers must show exactly the unlocked jobs before accepting a scan");
        var synced=saved with{Captured=reset-1,Rows=[ore,live]};
        Check(Gc.ConfirmedScan(saved,synced,reset-1) && Gc.Need(synced.Rows).Count==0,
            "a reordered list with updated stock and rewards still matches the scan");
        Check(!Gc.ConfirmedScan(null,synced,reset-1) && !Gc.ConfirmedScan(saved,null,reset-1) &&
            !Gc.ConfirmedScan(saved,synced,reset) && !Gc.ConfirmedScan(saved,synced with{Captured=reset-86401},reset-1) &&
            !Gc.ConfirmedScan(saved,synced with{Captured=reset-90},reset-1),
            "neither a missing nor a stale snapshot can confirm copied requests");
        Check(!Gc.ConfirmedScan(saved,synced with{Rows=[ore]},reset-1) &&
            !Gc.ConfirmedScan(saved,synced with{Rows=[ore,live,shield]},reset-1) &&
            !Gc.ConfirmedScan(saved,synced with{Rows=[ore,live with{Job=10}]},reset-1) &&
            !Gc.ConfirmedScan(saved,synced with{Rows=[ore,live with{Item=202}]},reset-1) &&
            !Gc.ConfirmedScan(saved,synced with{Rows=[ore,live with{Quantity=5}]},reset-1),
            "a sync that adds, removes or changes a request invalidates the scan");
        Check(Gc.ConfirmedScan(saved,synced with{Rows=[ore,live with{Done=true}]},reset-1) &&
            !Gc.ConfirmedScan(saved,synced with{Rows=[timer,live]},reset-1),
            "sync may confirm another turn-in but cannot reopen a completed one");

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

        var offer=new GcDeliveryOffer("round","carrier",reset,true,"sir/alt",new(){
            ["101"]=GcDeliveryOffer.Selection([timer,tool]),
            ["102"]=GcDeliveryOffer.Selection([shield])});
        var paired=JsonSerializer.Deserialize<VentureRoster>(JsonSerializer.Serialize(copy with{GcAfterDelivery=offer}))!;
        var received=paired.GcAfterDelivery!;
        Check(received.Hq && received.Matches("round","carrier","sir/alt",reset-1) &&
            paired.GcRequests!.Rows.SequenceEqual(refreshed.Rows) && paired.Rows.SequenceEqual(roster.Rows),
            "the paired delivery selection and quality survive alongside the officer and retainer lists");
        Check(!received.Matches("other","carrier","sir/alt",reset-1) &&
            !received.Matches("round","partner","sir/alt",reset-1) &&
            !received.Matches("round","carrier","sir/main",reset-1),
            "reject another delivery, originating client or receiving account");
        var latest=Gc.Save(null,reset-2,true,[ore,shield,live]);
        Check(received.Resolve("101",latest,reset-1) is [var updated] && updated==live &&
            received.Resolve("102",latest,reset-1) is [var second] && second==shield &&
            received.Resolve("103",latest,reset-1)==null,
            "each character gets only selected jobs, with fresh stock and completed jobs removed");
        Check(received.Resolve("101",latest with{Rows=[ore,live with{Done=true}]},reset-1) is [],
            "the last handoff can leave no outstanding jobs");
        Check(received.Resolve("101",null,reset-1)==null &&
            received.Resolve("101",latest with{Rows=[ore,live,live]},reset-1)==null &&
            received.Resolve("101",latest with{Rows=[live]},reset-1)==null &&
            received.Resolve("101",latest with{Rows=[ore,live with{Item=202}]},reset-1)==null &&
            received.Resolve("101",latest with{Rows=[ore,live with{Quantity=5}]},reset-1)==null,
            "a missing, invalid or changed daily list cannot authorize a partial selection");
        Check(!received.Matches("round","carrier","sir/alt",reset) && received.Resolve("101",latest,reset)==null &&
            received.Resolve("101",Gc.Save(null,reset,true,[ore,live]),reset)==null,
            "a delivery cannot trigger tomorrow's turn-ins, even for identical requests");
        Check(GcDeliveryOffer.Finished("round","round","complete",3,3,false,false) &&
            !GcDeliveryOffer.Finished("round","round","complete",2,3,false,false) &&
            !GcDeliveryOffer.Finished("round","round","complete",0,0,false,false) &&
            !GcDeliveryOffer.Finished("round","other","complete",3,3,false,false),
            "only the matching round's final return stop can start turn-ins");
        Check(!GcDeliveryOffer.Finished("round","round","trading",3,3,false,false) &&
            !GcDeliveryOffer.Finished("round","round","complete",3,3,true,false) &&
            !GcDeliveryOffer.Finished("round","round","complete",3,3,false,true),
            "waiting for confirmation, stopped and paused deliveries cannot start turn-ins");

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
