using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;
using P=EquinoxCompanion.WorkshopBatchPolicy;
using A=EquinoxCompanion.WorkshopBatchAction;

internal static class WorkshopTopUp996Tests
{
    private sealed class Options { public bool NQOnly {get;set;} }
    private sealed class Recipe { public Options ListItemOptions {get;}=new(); }
    private sealed class ListCopy
    {
        public List<Recipe> Recipes {get;}=[new(),new()];
        public bool SkipIfEnough {get;set;}=true;
        public bool AddAsQuickSynth=false,RemoveCraftedItems=false,DeleteWhenEmpty=false;
    }
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label){
            if(!ok)throw new InvalidOperationException("Workshop top-up · "+label);
            checks++;
        }
        var recipes=new Dictionary<uint,RetrievalRecipe[]>{[201]=[new(101,201,2,[new(200,"Ore",3)],"BSM")]};
        var window=new WorkshopWindow([new(300,"Hull",1)],[WorkshopChapter.Originals]);
        WorkshopArtisanBatch Batch(WorkshopAmounts a)=>new(window,1,a,new(4,10,""));
        WorkshopArtisanBatch Plan(int nq,int hq,int ore,params WorkshopBulkStock[] stock)=>
            Batch(P.Prepare([new(201,"Ingot",5,3,1)],0,new(){{201,nq+hq},{200,ore}},new(){{201,hq}},stock,recipes,true));

        var stored=Plan(8,2,0,new WorkshopBulkStock(201,2,false,true));
        Check(P.NextAction(stored,false)==A.Withdraw && stored.Materials.Nq.Single().Quantity==2 &&
            stored.Materials.Plan.Steps.Length==0,"withdraw two NQ ingots from the FC chest instead of crafting");
        var high=Plan(8,2,0,new WorkshopBulkStock(201,3,true,false));
        Check(P.NextAction(high,false)==A.Withdraw && high.Materials.Hq.Single().Quantity==3 &&
            high.Materials.Plan.Steps.Length==0,"withdraw three HQ ingots to complete the other set");
        var shortRaw=Plan(8,2,0,new WorkshopBulkStock(200,1,false,false));
        Check(P.NextAction(shortRaw,true)==A.Blocked && shortRaw.Materials.Plan.Missing.Single().Quantity==2,
            "missing raw materials block withdrawal and crafting");
        var raw=Plan(8,2,0,new WorkshopBulkStock(200,3,false,false));
        Check(P.NextAction(raw,false)==A.Withdraw && raw.Materials.Plan.Withdraw.Single().ItemId==200 &&
            raw.Materials.Plan.Steps.Length==1,"withdraw ore before the outstanding craft");
        Check(P.NextAction(raw with{Space=new(4,3,"")},true)==A.Blocked,"space check precedes withdrawal");

        var top=Plan(8,2,3);
        var steps=top.Materials.Plan.Steps;
        Check(P.NextAction(top,false)==A.Craft && steps.Single().Crafts==1 && steps[0].Yield==2 &&
            top.Materials.Plan.Withdraw.Length==0,"replan after withdrawal and make only the missing pair");
        using var json=JsonDocument.Parse(RetainerRetrieval.ExportArtisan("Top-up",steps,skipIfEnough:false));
        Check(!json.RootElement.GetProperty("SkipIfEnough").GetBoolean() &&
            json.RootElement.GetProperty("Recipes")[0].GetProperty("Quantity").GetInt32()==1,
            "exact list avoids skipping on combined HQ and NQ stock");
        Check(Plan(7,3,6).Materials.Plan.Steps.Single().Crafts==2,"three missing NQ ingots round up to two crafts");
        Check(P.NextAction(Plan(10,2,0),false)==A.TurnIn && P.NextAction(Plan(5,5,0),false)==A.TurnIn,
            "two whole sets after a top-up or one set of each quality");
        var frame=Batch(P.Prepare([new(26508,"Frame",1,1)],0,[],[],[],recipes,true));
        var modified=frame with{Window=window with{Stages=[WorkshopChapter.Modified]}};
        Check(P.NextAction(frame,true)==A.Blocked && P.NextAction(modified,false)==A.Blocked &&
            P.NextAction(modified,true)==A.TurnIn,"only automatic modified parts can defer a missing frame");
        Check(!P.OutputsPresent(top.Materials.Plan,new Dictionary<uint,int>{{201,8}}) &&
            P.OutputsPresent(top.Materials.Plan,new Dictionary<uint,int>{{201,10}}),
            "verify actual output quantities before reconciling quality");
        var automatic=new ListCopy();
        var old=new ListCopy();
        WorkshopListOptions.Apply(automatic,true);
        Check(!automatic.SkipIfEnough && automatic.RemoveCraftedItems && automatic.DeleteWhenEmpty &&
            automatic.AddAsQuickSynth && automatic.Recipes.All(x=>x.ListItemOptions.NQOnly) &&
            old.SkipIfEnough && !old.DeleteWhenEmpty && old.Recipes.All(x=>!x.ListItemOptions.NQOnly),
            "quick synthesis and cleanup apply to this automatic list only");
        WorkshopListOptions.Apply(automatic,false);
        Check(!automatic.AddAsQuickSynth && automatic.Recipes.All(x=>!x.ListItemOptions.NQOnly),
            "quick synthesis off for every recipe");
        using var clipboard=JsonDocument.Parse(RetainerRetrieval.ExportArtisan("Manual",steps,quick:true));
        Check(clipboard.RootElement.GetProperty("Recipes")[0].GetProperty("ListItemOptions").GetProperty("NQOnly").GetBoolean()
            && !clipboard.RootElement.TryGetProperty("DeleteWhenEmpty",out _),"manual exports request quick synthesis without deleting user lists");
        // The first recipe is already gone from the list when a routine needs the character.
        var checkpoint=new ArtisanListMark(55,2,[101,101,102,102],[(102,2)]);
        var running=new ArtisanActivity(true,false,false,false);
        var paused=new ArtisanActivity(true,true,false,true);
        Check(running.Before(true,true,false)==ArtisanStep.Wait && running.Before(false,false,false)==ArtisanStep.Request,
            "finish active synthesis before requesting the pause");
        Check(paused.After(42,77,false,true,ArtisanTask.List,true,true)==ArtisanStep.Wait &&
            paused.After(42,42,true,true,ArtisanTask.List,true,true)==ArtisanStep.Wait &&
            paused.After(42,42,false,true,ArtisanTask.List,checkpoint.Matches(new(55,2,[101,101,102,102],[(102,2)])),true)==ArtisanStep.Resume,
            "return to the original character and resume with the remaining recipes");
        Check(paused.After(42,42,false,true,ArtisanTask.List,checkpoint.Matches(checkpoint with{Index=3}),true)==ArtisanStep.KeepPaused &&
            paused.After(42,42,false,true,ArtisanTask.List,checkpoint.Matches(checkpoint with{Recipes=[(102,1)]}),true)==ArtisanStep.KeepPaused,
            "leave a changed batch paused");
        Check(paused.After(42,77,false,true,ArtisanTask.List,true,true,true)==ArtisanStep.Wait &&
            paused.After(42,42,false,true,ArtisanTask.List,false,true,true)==ArtisanStep.KeepPaused &&
            paused.After(42,42,false,true,ArtisanTask.List,true,false,true)==ArtisanStep.ReleaseStoppedList &&
            new ArtisanActivity(false,false,false,true).After(42,42,false,true,ArtisanTask.List,true,true,true)==ArtisanStep.ReleaseStoppedList,
            "manual stop during a handoff releases the owned stop request without restarting the batch");
        Console.WriteLine($"PASS Companion 996 · {checks} workshop top-up checks");
    }
}
