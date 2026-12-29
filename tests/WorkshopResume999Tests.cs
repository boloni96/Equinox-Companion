using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;
using P=EquinoxCompanion.WorkshopResumePolicy;

internal static class WorkshopResume999Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label){
            if(!ok)throw new InvalidOperationException("Workshop resume · "+label);
            checks++;
        }

        const string first="Equinox · Main · 1–10";
        Check(P.Label("Main",0,10,0)==first && P.TryRead(first,"Main",0,66,out int end,out int topUp) &&
            end==10 && topUp==0,"recognize the original Artisan list name on the first upgrade");
        Check(P.TryRead("Equinox · Main · 1–16","Main",0,66,out end,out topUp) && end==16 && topUp==0,
            "identify the 16-project Main batch in a 66-project queue");
        const string queueName="Balmung · Clay";
        foreach(int n in new[]{1,2})
        {
            string name=P.Label(queueName,10,13,n);
            Check(name==$"Equinox · Balmung · Clay · 11–13 · Top-up {n}" &&
                P.TryRead(name,queueName,10,13,out end,out topUp) && end==13 && topUp==n,
                "parse the exact queue name and top-up number");
        }
        Check(!P.TryRead(first,"Other",0,66,out _,out _) && !P.TryRead(first,"Main",1,66,out _,out _) &&
            !P.TryRead(first,"Main",0,9,out _,out _),"reject another queue, changed progress or shorter schedule");
        foreach(string invalid in new[]{"Workshop 1–10 · 2 · Normal parts and spares","Equinox · Main · 1–0",
            "Equinox · Main · 1–2147483648",first+" copy",first+" · Top-up 0",first+" · Top-up 3"})
            Check(!P.TryRead(invalid,"Main",0,66,out _,out _),"reject unrelated or malformed titles");

        uint[] ids=[101,102,103];
        int[] counts=[2,1,2];
        Check(P.SameRecipes(ids,counts,[101,101,102,103,103]),"match the original expanded list after a quick synthesis run");
        Check(!P.SameRecipes(ids,counts,[102,103,103]) && !P.SameRecipes(ids,counts,[101,102,101,103,103]) &&
            !P.SameRecipes(ids,counts,[101,101,102,103,103,103]),"reject a truncated, reordered or extended list");
        Check(!P.SameRecipes(ids,[2,1],[101,101,102]) && !P.SameRecipes(ids,[2,0,2],[101,101,103,103]),
            "reject mismatched or invalid saved quantities");
        RetainerRetrieval.CraftStep[] full=[new(101,201,"Ingot",20,1),new(102,202,"Rivets",5,1),new(103,203,"Plate",2,1)];
        Check(P.PossibleRecipes(full,[101,101,103]) && !P.PossibleRecipes(full,[]) &&
            !P.PossibleRecipes(full,[103,101]) && !P.PossibleRecipes(full,[103,103,103]) &&
            !P.PossibleRecipes(full,[104]),"pre-update list can omit stocked materials but cannot change the recipe order or exceed demand");
        uint[] quick=[..Enumerable.Repeat(101u,100),102,102,103];
        Check(P.ValidProgress(quick,1,100,[(102,2),(103,1)]) &&
            P.ValidProgress(quick,100,103,[]),"99 quick crafts during reload and a paused final craft");
        Check(!P.ValidProgress(quick,101,100,[(102,2),(103,1)]) &&
            !P.ValidProgress(quick,100,101,[(102,2),(103,1)]) && !P.ValidProgress(quick,100,103,[(103,1)]) &&
            !P.ValidProgress(quick,100,101,[(103,1),(102,1)]) && !P.ValidProgress(quick,100,104,[]),
            "never resume rewound, skipped, edited or out-of-range recipes");

        var q=new WorkshopQueueSave{Character=42,World=410,Name=queueName,QuickSynthesisAll=true,
            Items=[new(300,"Stern",3),new(301,"Bow",1)]};
        RetrievalEntry[] remaining=[new(300,"Stern",1),new(300,"Stern",1),new(300,"Stern",1),new(301,"Bow",1)];
        q.BatchCheckpoint=WorkshopBatchCheckpoint.Capture(q,410,88,0,3,1,4,"Review",remaining);
        var restored=JsonSerializer.Deserialize<WorkshopQueueSave>(JsonSerializer.Serialize(q))!;
        var saved=restored.BatchCheckpoint!;
        bool Matches()=>saved.Matches(restored,42,410,88);
        Check(Matches() && saved.Start==0 && saved.End==3 && saved.Quality==1 && saved.Reserve==4 &&
            saved.Stage=="Review" && saved.Remaining.SequenceEqual(remaining),"restore the original batch and settings after reload");
        Check(!saved.Matches(restored,43,410,88) && !saved.Matches(restored,42,411,88) &&
            !saved.Matches(restored,42,410,89),"stay on the original character, home world and FC");
        restored.QuickSynthesisAll=false;
        Check(!Matches(),"quick synthesis setting changed");
        restored.QuickSynthesisAll=true;
        restored.AutoFrames=false;
        Check(!Matches(),"automatic frames setting changed");
        restored.AutoFrames=true;
        restored.FrameBases=1;
        Check(!Matches(),"frame reservations changed");
        restored.FrameBases=0;
        restored.Name="Other";
        Check(!Matches(),"selected queue name changed");
        restored.Name=queueName;
        restored.Items[1]=new(302,"Bridge",1);
        Check(!Matches(),"future projects changed even though the first batch still matches");
        restored.Items[1]=q.Items[1];
        restored.Completed=1;
        Check(!Matches(),"collection progress changed since reload");
        restored.Completed=0;
        Check(Matches(),"original queue still valid after failed checks");

        q.Completed=2;
        q.PendingDeposit=300;
        var partial=WorkshopBatchCheckpoint.Capture(q,410,88,0,3,1,4,"TurnIn",remaining);
        Check(partial.Matches(q,42,410,88) && partial.End-q.Completed==1,"preserve the absolute end after two collections");
        q.Completed=3;
        var deposit=WorkshopBatchCheckpoint.Capture(q,410,88,0,3,1,4,"TurnIn",remaining);
        Check(deposit.Matches(q,42,410,88) && deposit.End==q.Completed && q.PendingDeposit==300,
            "allow verification of the last deposit without extending the batch");
        var advance=new WorkshopBatchAdvance(q,deposit.End,deposit.Remaining[3..],410,1);
        var future=new WorkshopWindow(remaining[3..],[WorkshopChapter.Originals]);
        Check(!advance.Matches(q,42,410,1,true,future),"restored batch waits on its original deposit");
        q.PendingDeposit=0;
        Check(advance.Matches(q,42,410,1,true,future),"continue the exact next projects after receipt");
        q.Completed=0;
        var live=WorkshopBatchCheckpoint.Capture(q,410,88,0,3,1,4,"Crafting",remaining);
        live.Lists=1;live.ListId=13772;live.ListPosition=1;live.RecipeIds=[101,102,103];live.Counts=[100,2,1];
        q.BatchCheckpoint=live;
        var checkpoint=Newtonsoft.Json.JsonConvert.DeserializeObject<WorkshopQueueSave>(
            Newtonsoft.Json.JsonConvert.SerializeObject(q))!.BatchCheckpoint!;
        Check(checkpoint.Matches(q,42,410,88) && checkpoint.ListId==13772 &&
            P.SameRecipes(checkpoint.RecipeIds,checkpoint.Counts,quick) &&
            P.ValidProgress(quick,checkpoint.ListPosition,101,[(102,1),(103,1)]),
            "retain the Artisan ID and sequence in the Dalamud config serializer");
        Console.WriteLine($"PASS Companion 999 · {checks} workshop resume checks");
    }
}
