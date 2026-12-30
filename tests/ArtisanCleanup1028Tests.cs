using System.Runtime.CompilerServices;
using EquinoxCompanion;
using static EquinoxCompanion.ArtisanRecipeExit;

internal static class ArtisanCleanup1028Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string title)
        {
            if(!ok)throw new InvalidOperationException("Gear cleanup · "+title);
            checks++;
        }
        var active=new ArtisanActivity(true,false,false,false);
        var local=active with{Paused=true};
        var stopped=active with{StopRequested=true};
        var ours=stopped with{Paused=true};
        Check(active.CanQuitQuick(true,false) && !active.CanFinishWorkshop(true,false),"normal Quick handoff");
        Check(stopped.CanFinishWorkshop(true,false) && !stopped.CanQuitQuick(true,false),"manual resume with stop");
        Check(local.CanFinishWorkshop(true,false) && ours.CanFinishOwnedQuick(true),"verified late Quick window");
        Check(!ours.CanFinishWorkshop(true,true) && !local.CanFinishWorkshop(false,false),"single owner");
        Check(!new ArtisanActivity(false,true,false,true).CanFinishWorkshop(true,false) &&
            !(ours with{Repeat=true}).CanFinishWorkshop(true,false),"ignore manual and ambiguous crafts");
        Check(ours.RecipeExit(true,false,"IdleBetween",true)==LeaveCraft,"leave after a verified pause");
        Check(local.RecipeExit(false,true,"IdleBetween",true)==LeaveCraft,"local workshop pause");
        Check(ours.RecipeExit(true,false,"IdleNormal",false)==CloseLog,"close the log when idle");
        Check(local.RecipeExit(false,true,"IdleNormal",true)==Wait,"wait for the crafting flag");
        foreach(var state in new string?[]{null,"QuickCraft","InProgress","WaitFinish"})
            Check(ours.RecipeExit(true,false,state,false)==Wait,"no close mid-craft");
        Check(ours.RecipeExit(false,false,"IdleNormal",false)==Ignore &&
            local.RecipeExit(true,false,"IdleNormal",false)==Ignore &&
            stopped.RecipeExit(false,true,"IdleBetween",true)==Ignore,"never close an unrelated or unpaused list");
        Check(ours.After(1,1,false,true,ArtisanTask.None,true,false)==ArtisanStep.KeepPaused,
            "external stop is never ours to release");
        Check(stopped.CanReleaseWorkshopStop(true,true,"Lists",false) &&
            ours.CanReleaseWorkshopStop(true,true,"Lists",false),"explicit resume of verified list only");
        Check(!stopped.CanReleaseWorkshopStop(false,true,"Lists",false) &&
            !stopped.CanReleaseWorkshopStop(true,false,"Lists",false) &&
            !stopped.CanReleaseWorkshopStop(true,true,"Lists",true),"no automatic, mismatched or queued release");
        foreach(var mode in new string?[]{null,"None","Endurance","Unknown"})
            Check(!stopped.CanReleaseWorkshopStop(true,true,mode,false),"never start a repeat or unknown task");
        Check(!(stopped with{Repeat=true}).CanReleaseWorkshopStop(true,true,"Lists",false) &&
            !(stopped with{List=false}).CanReleaseWorkshopStop(true,true,"Lists",false),"live unambiguous list required");
        uint[] rivets=[..Enumerable.Repeat(91u,89),..Enumerable.Repeat(98u,156),..Enumerable.Repeat(99u,1092)];
        Check(WorkshopResumePolicy.ValidProgress(rivets,0,160,[(98u,85),(99u,1092)]) &&
            !WorkshopResumePolicy.ValidProgress(rivets,0,160,[(98u,156),(99u,1092)]),"160/1337 after manual resume");
        Console.WriteLine($"Artisan cleanup 1028 · {checks} checks passed");
    }
}
