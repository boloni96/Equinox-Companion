using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;

internal static class WorkshopRecovery1027Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Workshop recovery · "+reason);
            checks++;
        }

        var q=new WorkshopQueueSave{Character=21,World=410,Completed=16,QuickSynthesisAll=true,
            Items=[new(1,"Collected",16),new(2,"Originals",8),new(3,"Modified",17)]};
        var first=Enumerable.Repeat(new RetrievalEntry(2,"Originals",1),8).ToArray();
        var later=Enumerable.Repeat(new RetrievalEntry(3,"Modified",1),17).ToArray();
        var window=new WorkshopWindow([..first,..later],
            [..Enumerable.Repeat(WorkshopChapter.Originals,8),..Enumerable.Repeat(WorkshopChapter.Modified,17)]);
        const string label="Equinox · Main · 17–24 · Top-up 1";
        WorkshopBatchCheckpoint Recover(string name=label,int id=37)=>
            WorkshopResumePolicy.RecoverActive(q,window,(id,name),410,48,0,2);
        bool Refused(string name=label,int id=37)
        {
            try{Recover(name,id);return false;}
            catch(InvalidOperationException){return true;}
        }
        Check(WorkshopResumePolicy.CanRecoverAll(q),"16 of 41, no checkpoint or ready sets needed");
        var saved=Recover();
        Check(saved.Matches(q,21,410,48) && saved.Stage=="Crafting" && saved.ListId==37 &&
            saved.Lists==2 && saved.Start==16 && saved.End==24 && saved.Quick,"adopt the active first top-up");
        Check(saved.FollowUp==WorkshopBatchFollowUp.Artisan && saved.Remaining.Length==25 &&
            saved.Remaining.Skip(saved.Left).SequenceEqual(later),"keep the rest of the queue");
        Check(q.Completed==16 && q.BatchCheckpoint==null,"candidate does not mutate queue");
        Check(Refused(id:0) && Refused("Equinox · Other · 17–24"),"identity and queue");
        Check(Refused("Equinox · Main · 1–16") && Refused("Equinox · Main · 18–24"),"no replay or gap");
        Check(Refused("Equinox · Main · 17–25") && Refused("Equinox · Main · 17–42"),"stage and queue bounds");
        Check(Refused("Equinox · Main · 17–24 · Top-up 3"),"preserve top-up limit");
        Check(Recover("Equinox · Main · 17–24").Lists==1,"original list");
        uint[] full=[..Enumerable.Repeat(91u,89),..Enumerable.Repeat(98u,1248)];
        RetainerRetrieval.CraftStep[] steps=[new(91,11,"Nugget",89,1),new(94,12,"Owned",4,1),new(98,13,"Part",1248,1)];
        Check(WorkshopResumePolicy.PossibleRecipes(steps,full) &&
            WorkshopResumePolicy.ValidProgress(full,0,17,[(91u,72),(98u,1248)]),"17 of 1337 in a running list");
        Check(!WorkshopResumePolicy.PossibleRecipes(steps,[98u,91u]) &&
            !WorkshopResumePolicy.PossibleRecipes(steps,[..full,98u]) &&
            !WorkshopResumePolicy.ValidProgress(full,0,17,[(91u,89),(98u,1248)]),"reject edits and excess crafts");
        saved.ListPosition=17;
        saved.RecipeIds=[91,98];saved.Counts=[89,1248];
        q.BatchCheckpoint=JsonSerializer.Deserialize<WorkshopBatchCheckpoint>(JsonSerializer.Serialize(saved))!;
        Check(WorkshopResumePolicy.CanSettlePausedList(q,21,410,48) &&
            WorkshopResumePolicy.ValidProgress(full,q.BatchCheckpoint.ListPosition,19,[(91u,70),(98u,1248)]),
            "saved craft survives reload and advances");
        Check(!WorkshopResumePolicy.CanRecoverAll(q) && Refused(),"prefer an existing checkpoint");
        q.BatchCheckpoint=null;
        foreach(var set in new Action<bool>[] {on=>q.ReadyToCollect=on?2u:0u,on=>q.PendingCollection=on?2u:0u,
            on=>q.PendingDeposit=on?1u:0u,on=>q.DepositInFlight=on?1:0})
        {
            set(true);
            Check(!WorkshopResumePolicy.CanRecoverAll(q) && Refused(),"no bypass of an outstanding receipt");
            set(false);
        }

        // If the live list has finished, re-evaluate bags and recorded stock.
        var supply=new WorkshopSupply(11,"Nugget",1,8);
        var recipes=new Dictionary<uint,RetrievalRecipe[]>{[11]=[new(91,11,1,[],"BSM")]};
        WorkshopAmounts Plan(int held,int stored)=>WorkshopBatchPolicy.Prepare([supply],0,
            new(){[11]=held},[],stored>0?[new WorkshopBulkStock(11,stored,false,false)]:[],recipes,true);
        var space=new WorkshopSpace(5,52,"");
        var batch=new WorkshopArtisanBatch(window,8,Plan(3,2),space);
        Check(WorkshopBatchPolicy.NextAction(batch,true)==WorkshopBatchAction.Withdraw &&
            batch.Materials.Plan.Withdraw.Single().Quantity==2,"withdraw only stored shortage");
        Check(Plan(5,0).Plan.Steps.Single().Crafts==3,"reuse existing crafts");
        Check(WorkshopBatchPolicy.NextAction(batch with{Materials=Plan(8,0)},true)==WorkshopBatchAction.TurnIn,
            "finished outputs go straight to turn-in");
        var advance=new WorkshopBatchAdvance(q,batch,410,0);
        var next=new WorkshopWindow(later,window.Stages.Skip(8).ToArray());
        Check(!advance.Matches(q,21,410,0,true,next),"do not advance before collecting");
        q.Completed=24;
        Check(advance.Matches(q,21,410,0,true,next),"advance from 24 to 25 through 41");
        q.Completed=41;
        Check(!WorkshopResumePolicy.CanRecoverAll(q),"queue complete");
        Console.WriteLine($"PASS Companion 1027 · {checks} workshop recovery checks");
    }
}
