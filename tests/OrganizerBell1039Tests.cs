using System.Runtime.CompilerServices;
using EquinoxCompanion;
using static EquinoxCompanion.CraftingWithdrawal;

internal static class OrganizerBell1039Tests
{
    private sealed class Bell(RetrievalEntry[] items) : IRetrievalPort
    {
        private readonly Dictionary<uint,int> held = new() { [5099] = 116 };
        public bool ContextMatches { get; set; } = true;
        public int Receipts, Releases;
        public bool Prepare() => true;
        public bool Select(ulong retainer) => retainer == 7;
        public bool OpenInventory(ulong retainer) => true;
        public RetrievalSlot[] Read(ulong retainer) =>
            items.Select((e,i) => new RetrievalSlot(e.ItemId, 200, 10000, i)).ToArray();
        public int Held(uint item) => held.GetValueOrDefault(item);
        public bool Withdraw(ulong retainer, RetrievalSlot slot, int quantity)
        {
            held[slot.ItemId] = Held(slot.ItemId) + quantity;
            return true;
        }
        public bool Close(ulong retainer) => true;
        public void Confirmed(ulong retainer, RetrievalSlot slot, int quantity) => Receipts++;
        public void Release() => Releases++;
    }

    [ModuleInitializer] internal static void Run()
    {
        int checks = 0;
        void Check(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException("Organizer bell · " + reason);
            checks++;
        }
        string? Block(ulong actor=1, uint world=410, uint home=410, bool fight=false,
            bool zoning=false, bool scene=false, string? other=null) =>
            BellBlocker(1, 410, actor, world, home, fight, zoning, scene, other);
        Check(Block()==null, "background withdrawal with the original character at home");
        Check(Block(actor:2)?.Contains("character")==true, "character switched");
        Check(Block(world:409)?.Contains("world changed")==true, "world switched");
        Check(Block(home:409)?.Contains("home world")==true, "visiting");
        Check(Block(fight:true)!=null && Block(zoning:true)!=null && Block(scene:true)!=null, "player unavailable");
        Check(Block(other:"Seller")=="Seller is active.", "identify actual conflict");

        RetrievalEntry[] items = [new(5121,"Darksteel Ore",18),new(8,"Fire Crystal",18),
            new(14,"Fire Cluster",3),new(5530,"Coke",27),new(5099,"Mythril Rivets",2)];
        var preview = items.ToArray();
        var plan = new BellPlan(preview, RetrievalQuality.NqOnly, false, false, 0);
        preview[0] = preview[0] with { Quantity=1 };
        Check(plan.Matches(items,RetrievalQuality.NqOnly,false,false,0), "pending request survives preview refresh");
        Check(!plan.Matches(preview,RetrievalQuality.NqOnly,false,false,0), "changed quantity");
        Check(!plan.Matches(items[1..],RetrievalQuality.NqOnly,false,false,0), "changed selection");
        Check(!plan.Matches(items,RetrievalQuality.HqOnly,false,false,0), "changed quality");
        Check(!plan.Matches(items,RetrievalQuality.NqOnly,true,false,0) &&
              !plan.Matches(items,RetrievalQuality.NqOnly,false,true,0) &&
              !plan.Matches(items,RetrievalQuality.NqOnly,false,false,1), "changed transfer options");

        var now = DateTimeOffset.UtcNow;
        var port = new Bell(items);
        var run = new RetrievalRun(port);
        run.Start([7],items,false,now);
        for (int i=0; i<40 && run.Running; i++) run.Tick(now.AddMilliseconds(i*200));
        Check(!run.Running && port.Receipts==5 && port.Releases==1, "all five receipts confirmed once");
        Check(items.All(e=>port.Held(e.ItemId)==e.Quantity+(e.ItemId==5099?116:0)), "additional quantities only");
        run.Start([7],items,false,now);
        run.Stop("Stopped by you.");
        run.Tick(now);
        Check(!run.Running && port.Receipts==5 && port.Releases==2, "explicit stop wins");
        run.Start([7],items,false,now);
        port.ContextMatches=false;
        run.Tick(now);
        Check(!run.Running && port.Receipts==5 && port.Releases==3, "lost bell stops the run");
        var queue = new WorkshopQueueSave { Character=1,World=410,House="FC",Completed=36,
            Items=[new(24358,"Finished parts",36),new(21796,"Unkiu-class Bow",3),new(21797,"Unkiu-class Bridge",2)] };
        Check(WorkshopResumePolicy.CanRecoverAll(queue) && WorkshopPolicy.Next(queue)?.ItemId==21796 &&
              queue.Items.Sum(i=>i.Quantity)-queue.Completed==5, "resume projects 37 to 41");
        Console.WriteLine($"Organizer bell 1039 · {checks} checks passed");
    }
}
