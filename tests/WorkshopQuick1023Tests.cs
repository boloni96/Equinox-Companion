using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class WorkshopQuick1023Tests
{
    private sealed record Recipe(uint RowId);
    // Mirror only the public Artisan members used to request Quit, including
    // a disabled button that becomes available after the pause.
    private static class QuickWindow
    {
        public static string CurState {get;set;}="QuickCraft";
        public static bool CanCancelQS=true;
        public static Recipe CurRecipe {get;set;}=new(101);
        public static bool Ready;
        public static int Clicks;
        public static bool CloseQuickSynthWindow()
        {
            if(!Ready || !CanCancelQS)return false;
            CanCancelQS=false;
            Clicks++;
            return true;
        }
    }

    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool result,string reason)
        {
            if(!result)throw new InvalidOperationException("Workshop Quick Synthesis · "+reason);
            checks++;
        }
        const uint ingot=101,next=102;
        var q=new WorkshopQueueSave{Character=21,World=410,Completed=16,QuickSynthesisAll=true,
            Items=[new(24358,"Hull",16),new(24359,"Bow",25)]};
        var saved=WorkshopBatchCheckpoint.Capture(q,410,48,16,24,0,2,"Crafting",q.Items);
        saved.ListId=9;saved.Lists=1;saved.ListPosition=27;
        saved.RecipeIds=[ingot,next];saved.Counts=[768,2308];
        q.BatchCheckpoint=saved;
        var paused=new ArtisanActivity(true,true,false,false);
        var owned=paused with{StopRequested=true};
        bool Verified()=>WorkshopResumePolicy.CanSettlePausedList(q,21,410,48);
        Check(WorkshopResumePolicy.Label(q.Name,16,24,0)=="Equinox · Main · 17–24","reported batch");
        Check(paused.PausedWorkshop && !paused.CanQuitQuick(true,false) && Verified(),"local reload pause");
        Check(owned.CanFinishOwnedQuick(true) && !owned.PausedWorkshop && !owned.CanFinishOwnedQuick(false),"owned late window");
        Check(!paused.CanFinishOwnedQuick(true) && !(paused with{Repeat=true}).PausedWorkshop &&
            !default(ArtisanActivity).PausedWorkshop,"manual and ambiguous states");
        Check(!WorkshopResumePolicy.CanSettlePausedList(q,22,410,48) &&
            !WorkshopResumePolicy.CanSettlePausedList(q,21,411,48) &&
            !WorkshopResumePolicy.CanSettlePausedList(q,21,410,49),"character, world, FC");
        q.Completed++;
        Check(!Verified(),"changed queue");
        q.Completed--;saved.Stage="TurnIn";
        Check(!Verified(),"different stage");
        saved.Stage="Crafting";saved.ListId=0;
        Check(!Verified(),"no stored list");
        saved.ListId=9;
        uint[] sequence=[..Enumerable.Repeat(ingot,768),..Enumerable.Repeat(next,2308)];
        var original=new ArtisanListMark(9,27,sequence,[(ingot,741),(next,2308)]);
        var live=original with{Index=54,Recipes=[(ingot,714),(next,2308)]};
        Check(WorkshopResumePolicy.SameRecipes(saved.RecipeIds,saved.Counts,live.Sequence) &&
            WorkshopResumePolicy.ValidProgress(sequence,27,54,live.Recipes),"54 of 99 after list pause at 27");
        Check(original.QuickProgressTo(live,ingot,true),"same recipe advanced while paused");
        Check(!original.QuickProgressTo(live with{Id=10},ingot,true),"another list");
        Check(!original.QuickProgressTo(live with{Index=26},ingot,true),"rewound");
        Check(!original.QuickProgressTo(live with{Recipes=[(ingot,713),(next,2308)]},ingot,true),"manual edit");
        Check(!original.QuickProgressTo(live,next,true),"different recipe");
        Check(!original.QuickProgressTo(original with{Index=126},ingot,false),"another set of 99");
        Check(original.QuickProgressTo(original with{Index=54},ingot,false),"unchanged recipe quantities");
        bool Press()=>ArtisanQuickButton.Press(typeof(QuickWindow),typeof(QuickWindow),
            id=>original.QuickProgressTo(live,id,true));
        Check(!Press() && QuickWindow.Clicks==0,"button not ready yet");
        QuickWindow.Ready=true;
        QuickWindow.CurRecipe=new(next);
        Check(!Press(),"live recipe differs");
        QuickWindow.CurRecipe=new(ingot);
        QuickWindow.CurState="InProgress";
        Check(!Press(),"normal craft");
        QuickWindow.CurState="QuickCraft";
        Check(Press() && !Press() && QuickWindow.Clicks==1,"one enabled Quit click");
        var final=live.AfterQuickCraft(ingot,true)!;
        Check(final.Index==55 && final.Recipes[0]==(ingot,713),"credit last item once");
        Check(owned.After(21,21,false,true,ArtisanTask.List,final.Matches(final),true)==ArtisanStep.Resume,
            "original owner resumes without rewinding");
        Check(paused.After(21,21,false,true,ArtisanTask.List,true,false)==ArtisanStep.KeepPaused,
            "local pause is not a global stop to release");
        Console.WriteLine($"PASS Companion 1023 · {checks} workshop Quick Synthesis checks");
    }
}
