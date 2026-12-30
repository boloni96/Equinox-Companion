using System.Runtime.CompilerServices;
using EquinoxCompanion;
using B=EquinoxCompanion.WorkshopBatchPolicy;
using F=EquinoxCompanion.WorkshopFrames;
using Use=EquinoxCompanion.WorkshopPurpose;

internal static class WorkshopFrameReplan1018Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Workshop frame replan · "+label);
            checks++;
        }

        // Nine finished originals, a 16-part modified batch and later upgrades.
        const uint bow=21796,modified=24352,frame=26512,hull=22528,modifiedHull=24358;
        uint Item(ushort index)=>index switch {5=>bow,25=>modified,11=>hull,31=>modifiedHull,_=>0};
        RetrievalEntry Upgrade(uint id,int count)=>new(id,"Upgrade "+id,count){Purpose=Use.Upgrade};
        var q=new WorkshopQueueSave{Character=42,World=73,Completed=9,Items=[
            new(hull,"Hull",3){Purpose=Use.FrameOriginal},new(23904,"Bridge",6){Purpose=Use.FrameOriginal},
            Upgrade(modifiedHull,8),Upgrade(modified,8),Upgrade(23905,6),Upgrade(21795,2),
            Upgrade(24351,6),Upgrade(24361,6),Upgrade(bow,3),Upgrade(21797,2)]};
        var before=B.Window(q,Item,null);
        Check(before.Length==16 && before.Remaining.Length==41,"start at project 10 of 50");
        bool Eligible(WorkshopBatchFollowUp follow)=>B.CanReplanFrames(q,follow,9,25,before.Remaining,before);
        Check(Eligible(WorkshopBatchFollowUp.Artisan) && !Eligible(WorkshopBatchFollowUp.Stop) &&
            !Eligible(WorkshopBatchFollowUp.Withdraw),"only automatic Artisan batches may start extra crafts");
        q.PendingDeposit=23904;
        Check(!Eligible(WorkshopBatchFollowUp.Artisan),"require the previous part receipt first");
        q.PendingDeposit=0;
        Check(!B.CanReplanFrames(q,WorkshopBatchFollowUp.Artisan,9,25,before.Remaining.Reverse().ToArray(),before),
            "reject a changed queue even if its length is identical");
        var parts=WorkshopPartPlan.Read(q,Item);
        Check(parts.UpgradeStockToProtect(bow,3)==0 && parts.UpgradeStockToProtect(bow,5)==2,
            "pending normal upgrades cover only their own portion of demand");
        var partial=new WorkshopQueueSave{Items=[Upgrade(bow,3)],Completed=1};
        Check(WorkshopPartPlan.Read(partial,Item).UpgradeStockToProtect(bow,1)==1,
            "a completed upgrade stays protected even after demand decreases");

        var recipe=new FrameRecipe(bow,frame,modified);
        var recipes=new Dictionary<uint,FrameRecipe>{{modifiedHull,new(hull,26518,modifiedHull)},{modified,recipe}};
        var demand=F.Batch(q,recipes,before.Length);
        FrameStock[] stock=[new(F.Bags,26518,8),new(F.Bags,frame,1),new(F.Chest,bow,4),new(F.Chest,bow,1,true)];
        var reserve=new FrameReserve([],new(){{bow,parts.UpgradeStockToProtect(bow,3)}});
        Check(F.Allocate(demand,[..stock,new(F.Chest,bow,3)],false,false,reserve).Missing.Length==0,
            "seven loose bows plus one frame suffice when all three normal upgrades are still queued");
        var survey=F.Allocate(demand,stock,false,false,reserve);
        Check(survey.Missing is [{Recipe.Normal:bow,Quantity:3}] && survey.Trades is [{Quantity:4,Bound:false}],
            "one frame and four spendable bows leave three missing while preserving the bound spare");
        var covered=B.FrameCoverage(new Dictionary<uint,int>(),demand,survey.Missing);
        Check(covered[modified]==8,"record coverage for the modified projects");
        bool refused=false;
        try{B.FrameCoverage(covered,demand,survey.Missing);}
        catch(InvalidOperationException){refused=true;}
        Check(refused,"stop repeated production for the same unresolved gap");
        Check(B.FrameCoverage(covered,[new(recipe,9)],[new(recipe,1,false)])[modified]==9,
            "a larger batch may need an additional original");
        var prior=WorkshopBatchCheckpoint.Capture(q,73,12,9,25,0,2,"TurnIn",before.Remaining);
        prior.FrameCoverage=new(covered);
        var restored=System.Text.Json.JsonSerializer.Deserialize<WorkshopBatchCheckpoint>(
            System.Text.Json.JsonSerializer.Serialize(prior))!;
        B.FrameProjectCollected(restored.FrameCoverage,bow);
        Check(restored.FrameCoverage[modified]==8,"making an original cannot clear a saved loop guard");
        B.FrameProjectCollected(restored.FrameCoverage,modified);
        Check(restored.FrameCoverage[modified]==7 && covered[modified]==8,"retire only a confirmed modified project");
        for(int i=0;i<7;i++)B.FrameProjectCollected(restored.FrameCoverage,modified);
        Check(restored.FrameCoverage.Count==0,"later independent projects may need the same recipe");

        RetrievalEntry[] bases=[new(bow,"Unkiu-class Bow",survey.Missing.Single().Quantity)];
        F.InsertBases(q,bases);
        var window=B.Window(q,Item,null);
        Check(!prior.Matches(q,42,73,12),"inserting bases invalidates the old modified batch checkpoint");
        Check(q.Completed==9 && q.FrameBases==3 && q.Items.Sum(i=>i.Quantity)==53 &&
            window.Current==WorkshopChapter.Originals && window.Length==3 &&
            window.Remaining.Skip(3).SequenceEqual(before.Remaining),
            "insert only three originals ahead of the intact queue including the three upgrade bows");
        var moved=new WorkshopQueueSave{Items=[Upgrade(modified,3),new(bow,"Bow",3)]};
        F.InsertBases(moved,bases);
        Check(moved.Items.Sum(i=>i.Quantity)==6 && moved.FrameBases==3 &&
            moved.Items[0].Purpose==Use.FrameOriginal && moved.Items[1].ItemId==modified,
            "advance general bows without duplicating them");

        // Each original takes a four-ingot set. Two complete sets are already
        // crafted, and a single craft can finish the last set after withdrawal.
        const uint ingot=201,ore=200;
        var crafts=new Dictionary<uint,RetrievalRecipe[]>{{ingot,[new(101,ingot,2,[new(ore,"Ore",3)],"BSM")]}};
        WorkshopArtisanBatch Review(int held,int raw,WorkshopBulkStock[] stored)=>new(window,3,
            B.Prepare([new(ingot,"Ingot",4,3)],0,new(){{ingot,held},{ore,raw}},new(){{ingot,4}},
                stored,crafts,true),new(6,88,""));
        var first=Review(8,1,[new(ingot,2,false,false),new(ore,20,false,false)]);
        var material=first.Materials;
        Check(B.NextAction(first,true)==WorkshopBatchAction.Withdraw &&
            material.Nq is [{ItemId:ingot,Quantity:2}] && material.Hq.Length==0 &&
            CraftingPreparation.IngredientWithdrawals(material.Plan,material.Nq) is [{ItemId:ore,Quantity:2}],
            "withdraw only the two extra NQ ingots and two ore");
        var received=Review(10,3,[]);
        Check(B.NextAction(received,true)==WorkshopBatchAction.Craft &&
            received.Materials.Plan.Steps is [{ItemId:ingot,Crafts:1}],
            "craft just the missing two ingots after the withdrawal receipt");
        var ready=Review(12,0,[]);
        Check(B.NextAction(ready,true)==WorkshopBatchAction.TurnIn && ready.Materials.Plan.Steps.Length==0,
            "turn in complete sets without repeating crafts");
        Check(B.NextAction(first with{Space=new(6,5,"")},true)==WorkshopBatchAction.Blocked &&
            B.NextAction(Review(8,0,[]),true)==WorkshopBatchAction.Blocked,
            "do not act on missing raw materials or insufficient bag space");
        var smaller=B.Fit(window,3,n=>ready.Materials,(_,n)=>new(n,2,""));
        Check(smaller.Count==2 && smaller.Space.Fits,"fit a smaller originals batch in the current free space");
        var next=new WorkshopBatchAdvance(q,ready,q.World,0);
        for(int i=0;i<3;i++)
        {
            q.PendingCollection=bow;
            Check(!WorkshopPolicy.Collect(q,true) && q.PendingDeposit==0,"keep each frame original in bags");
        }
        var resumed=B.Window(q,Item,null);
        Check(q.Completed==12 && q.FrameBases==0 && next.Matches(q,q.Character,q.World,0,true,resumed) &&
            resumed.Current==WorkshopChapter.Modified && resumed.Remaining.SequenceEqual(before.Remaining),
            "resume the original modified batch from the new boundary");
        var final=F.Allocate(F.Batch(q,recipes,resumed.Length),[..stock,new(F.Bags,bow,3)],false,false,reserve);
        Check(final.Missing.Length==0 && final.Trades is [{Quantity:7,Bound:false}],
            "exchange seven bows alongside the existing frame without another insertion");
        Console.WriteLine($"PASS Companion 1018 · {checks} workshop frame replan checks");
    }
}
