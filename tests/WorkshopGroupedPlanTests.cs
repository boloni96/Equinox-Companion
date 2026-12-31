using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Grouped=EquinoxCompanion.WorkshopGroupedPlan;
using Use=EquinoxCompanion.WorkshopPurpose;

internal static class WorkshopGroupedPlanTests
{
    private static uint Item(ushort id)=>id switch{
        1=>21792,2=>21793,3=>21794,4=>21795,5=>21796,6=>21797,10=>22527,11=>22528,
        14=>23904,15=>23905,24=>24351,25=>24352,31=>24358,34=>24361,_=>0};

    // The 16:49 queue contained 116 registration parts, 27 originals and
    // 43 upgrades. The fits were interleaved in a different order than the FCs.
    private static WorkshopQueueSave Example()
    {
        static RetrievalEntry Part(ushort id,int n,Use purpose)=>new(Item(id),"Part "+id,n){Purpose=purpose};
        RetrievalEntry[] kits=[Part(3,29,Use.Registration),Part(4,29,Use.Registration),Part(1,29,Use.Registration),
            Part(6,20,Use.Registration),Part(2,9,Use.Registration)];
        RetrievalEntry[] bases=[Part(4,6,Use.FrameOriginal),Part(5,7,Use.FrameOriginal),
            Part(11,7,Use.FrameOriginal),Part(14,7,Use.FrameOriginal)];
        RetrievalEntry[] upgrades=[Part(31,7,Use.Upgrade),Part(24,7,Use.Upgrade),Part(25,7,Use.Upgrade),
            Part(34,7,Use.Upgrade),Part(15,5,Use.Upgrade),Part(5,6,Use.Upgrade),Part(11,2,Use.Upgrade),
            Part(6,1,Use.Upgrade),Part(10,1,Use.Upgrade)];
        ushort[] gil=[31,24,25,34],level=[15,4,5,6];
        const string a="Comfy",b="Peaceful",c="Rested",d="Sir";
        WorkshopFitSelection[] fits=[
            new(a,"Strength",0,1777269510,[3,8,1,6],gil),
            new(a,"Tough",1,1778872772,[3,4,1,2],gil),
            new(d,"Choice",0,1777245854,[3,8,1,6],gil),
            new(d,"Matter",1,1778788283,[7,8,5,6],gil),
            new(c,"Submersible-1",0,1780912194,[3,8,1,6],gil),
            new(a,"Resilience",2,1784006191,[3,4,1,2],level),
            new(d,"Future",2,1784007013,[3,8,1,6],level),
            new(a,"Submersible-4",3,1786765842,[3,4,1,2],level),
            new(b,"Submersible-1",0,1780911920,[3,4,1,6],gil),
            new(c,"Submersible-2",1,1787623381,[3,4,1,2],gil),
            new(d,"Submersible-4",3,1787623086,[3,4,1,2],level),
            new(c,"Submersible-3",2,1788931706,[3,4,1,2],[11,4,5,6]),
            new(c,"Submersible-4",3,1794384589,[3,4,1,2],[11,4,5,6]),
            new(b,"Submersible-2",1,1796865769,[3,4,1,6],gil),
            new(b,"Submersible-3",2,1798219059,[3,4,1,2],level),
            new(b,"Submersible-4",3,1798230282,[3,4,1,2],[15,4,5,10])];
        WorkshopSpareSelection[] companies=[new(a,"Comfy Haven","",[],false,true),
            new(b,"Peaceful Haven","",[],false,true),new(c,"Rested Haven","",[],false,true),
            new(d,"The Sir Haven","",[],false,true)];
        return new(){Items=[..kits,..bases,..upgrades],UpgradeBatches=[new(default,fits,companies,bases,upgrades,[])]};
    }

    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string message)
        {
            if(!ok)throw new InvalidOperationException("Grouped workshop · "+message);
            checks++;
        }
        void Reject(Action<WorkshopQueueSave> edit,string reason)
        {
            var test=Example();
            edit(test);
            try{Grouped.Build(test,Item);}
            catch(InvalidOperationException ex) when(ex.Message.Length>0){checks++;return;}
            throw new InvalidOperationException("Grouping accepted "+reason);
        }
        var q=Example();
        var original=q.Items.ToArray();
        var plan=Grouped.Build(q,Item);
        Check(q.Items.SequenceEqual(original) && plan.Items.Length==186 && plan.Items.All(e=>e.Quantity==1) &&
            original.All(e=>plan.Items.Count(p=>(p with{WorkshopGroup=""})==(e with{Quantity=1}))==e.Quantity),
            "all 186 copies and their exact purposes survive the preview");
        Check(plan.Groups.Select(g=>g.Kits).SequenceEqual(new[]{10,10,9,0,0,0,0}) &&
            plan.Groups.Select(g=>g.Fc).SequenceEqual(new[]{"","","","Comfy","Peaceful","Rested","Sir"}) &&
            plan.Groups.Select(g=>g.End-g.Start).SequenceEqual(new[]{40,40,36,21,21,20,8}),
            "split complete registrations first and respect FC receipt order");
        Check(plan.Groups[0].Start==0 && plan.Groups[^1].End==186 && plan.Groups.Select(g=>g.Label).Distinct().Count()==7 &&
            plan.Groups.All(g=>plan.Items[g.Start..g.End].All(p=>p.WorkshopGroup==g.Label)),
            "labels identify disjoint contiguous ranges");
        Check(plan.Items[..116].Chunk(4).Select((set,i)=>set.Select(e=>e.ItemId)
            .SequenceEqual(new uint[]{21794,21795,21792,i<20?21797u:21793u})).All(x=>x),
            "twenty SSSU followed by nine SSSS");
        Check(plan.Groups.Skip(3).All(g=>plan.Items[g.Start..g.End].Select(e=>e.ItemId>=24351?1:0)
            .SequenceEqual(plan.Items[g.Start..g.End].Select(e=>e.ItemId>=24351?1:0).Order())),
            "each FC gets its own normal stage before its modified stage");
        Check(plan.Groups.Skip(3).Select(g=>plan.Items[g.Start..g.End].Count(e=>e.Purpose==Use.FrameOriginal))
            .SequenceEqual(new[]{8,8,8,3}) && plan.Groups.Skip(3).Select(g=>plan.Items[g.Start..g.End]
            .Count(e=>e.Purpose==Use.Upgrade)).SequenceEqual(new[]{13,13,12,5}),
            "the last FC cannot claim a second copy of earlier originals or upgrades");
        Check(plan.Warnings.Any(s=>s.Contains("8 upgrade parts outside")) &&
            plan.Warnings.Any(s=>s.Contains("Rested Haven") && s.Contains("1 upgrade")) &&
            plan.Warnings.Any(s=>s.Contains("The Sir Haven") && s.Contains("7 upgrade")) &&
            plan.Warnings.Any(s=>s.Contains("existing frames")),"surface the eight outside upgrades and one frame");
        Check(Grouped.Build(q,Item,8).Groups.Take(4).Select(g=>g.Kits).SequenceEqual(new[]{8,8,8,5}),
            "custom kit limit preserves the final partial batch");
        var receipt=q.UpgradeBatches[0];
        receipt.Companies[0]=receipt.Companies[0] with{Company="Same###id"};
        receipt.Companies[1]=receipt.Companies[1] with{Company="Same###id"};
        var labels=Grouped.Build(q,Item).Groups.Select(g=>g.Label).ToArray();
        Check(labels.All(l=>!l.Contains('#')) && labels.Distinct().Count()==7,"stable distinct labels for duplicate company names");
        var incomplete=Example();
        incomplete.Items=incomplete.Items[..5];
        incomplete.UpgradeBatches=[];
        incomplete.Items[0]=incomplete.Items[0] with{Quantity=28,RecipeId=54,ReadyMaterial=true};
        var partial=Grouped.Build(incomplete,Item);
        Check(partial.Groups.Sum(g=>g.Kits)==28 && partial.Items.Length==115 && partial.Groups[^1].Kits==0 &&
            partial.Items.Count(e=>e.RecipeId==54 && e.ReadyMaterial)==28 && partial.Warnings.Length>0,
            "leave partial registration stock visible and preserve recipe metadata");
        Reject(x=>x.Completed=1,"a completed prefix");
        Reject(x=>x.PendingDeposit=21794,"a pending chest transfer");
        Reject(x=>x.BatchCheckpoint=new(),"a saved batch");
        Reject(x=>x.FrameBases=1,"an active frame replan");
        Reject(x=>x.Items[^1]=x.Items[^1] with{Quantity=2},"an edited receipt");
        Reject(x=>x.Items[0]=x.Items[0] with{Purpose=Use.General},"an unassigned manual project");
        Reject(x=>x.UpgradeBatches[0].Fits[0]=x.UpgradeBatches[0].Fits[1],"a duplicated slot");
        Reject(x=>x.UpgradeBatches[0].Companies[0]=x.UpgradeBatches[0].Companies[1],"ambiguous FC assignments");
        uint normal=Item(4);
        var keep=new FrameReserve([normal],[]){Home=new(){{normal,2}}};
        var frame=new FrameRecipe(normal,26511,Item(24));
        FrameStock[] two=[new(0,normal,1,true),new(1,normal,1,true)];
        var blocked=WorkshopFrames.Allocate([new(frame,1)],two,true,true,keep);
        Check(blocked.Trades.Length==0 && blocked.Missing.Length==1 && two.All(s=>s.Quantity==1),
            "two home bound components cannot be converted");
        var three=WorkshopFrames.Allocate([new(frame,1)],[new(0,normal,3,true)],true,true,keep);
        Check(three.Trades is [{Quantity:1,KeepBound:2}] && three.Missing.Length==0,
            "the default bound hold and local flag count toward the same home requirement");
        var mixed=WorkshopFrames.Spendable([new(0,normal,1,true),new(1,normal,1),new(2,normal,2)],
            keep with{Outbound=new(){{normal,1}}});
        Check(mixed[0].Quantity==0 && mixed[1].Quantity==0 && mixed[2].Quantity==1,
            "home uses bound bags and chest before the separate tradable order");
        var fallback=WorkshopFrames.Spendable([new(2,normal,2,true)],keep);
        Check(fallback.Single().Quantity==0,"home stock stored on a retainer remains protected");
        Console.WriteLine($"PASS · {checks} grouped workshop checks");
    }
}
