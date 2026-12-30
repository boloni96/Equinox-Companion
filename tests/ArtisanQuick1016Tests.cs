using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class ArtisanQuick1016Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string scenario)
        {
            if(!ok)throw new InvalidOperationException("Quick Synthesis · "+scenario);
            checks++;
        }

        var list=new ArtisanActivity(true,false,false,false);
        var stopped=list with{Paused=true,StopRequested=true};
        var repeat=new ArtisanActivity(false,false,true,false);
        Check(list.CanQuitQuick(true,false) && repeat.CanQuitQuick(true,false),"running Artisan lists and repeats");
        Check(!list.CanQuitQuick(false,false) && !default(ArtisanActivity).CanQuitQuick(true,false),
            "leave unrelated workflows and manual Quick Synthesis alone");
        Check(!(list with{Paused=true}).CanQuitQuick(true,false) &&
            !(list with{StopRequested=true}).CanQuitQuick(true,false),"respect local and external pauses");
        Check(!(list with{Repeat=true}).CanQuitQuick(true,false) &&
            !list.CanQuitQuick(true,true) && !stopped.CanQuitQuick(true,true),"no ambiguous or duplicate quits");
        Check(list.Before(true,true,false)==ArtisanStep.Wait,"finish normal crafts");
        Check(stopped.Before(false,true,true)==ArtisanStep.Wait &&
            stopped.Before(false,false,true)==ArtisanStep.Continue,"wait for crafting to clear before travel");

        const uint nugget=1001,next=1002;
        uint[] run=[..Enumerable.Repeat(nugget,84),next];
        var start=new ArtisanListMark(4,69,run,[(nugget,15),(next,1)]);
        var finish=start.AfterQuickCraft(nugget,true)!;
        Check(start.Matches(new(4,69,run,[(nugget,15),(next,1)])) && !finish.Matches(start),
            "Quit before another item completes leaves 15");
        Check(finish.Matches(new(4,70,run,[(nugget,14),(next,1)])) && !start.Matches(finish),
            "one in-flight item leaves 14 and the old checkpoint stays strict");
        Check(start.AfterQuickCraft(next,true)==null && start.AfterQuickCraft(0,true)==null &&
            (start with{Recipes=[(next,1)]}).AfterQuickCraft(nugget,true)==null,"verify the live recipe");
        Check(!finish.Matches(finish with{Id=5}) && !finish.Matches(finish with{Index=71}) &&
            !finish.Matches(finish with{Recipes=[(nugget,13),(next,1)]}) &&
            !finish.Matches(finish with{Sequence=[..run,nugget]}),"reject other lists, extra progress and edits");
        var fixedList=start with{Recipes=[(nugget,84),(next,1)]};
        Check(fixedList.AfterQuickCraft(nugget,false)!.Matches(fixedList with{Index=70}),
            "lists that keep quantities still advance");
        var split=new ArtisanListMark(4,0,[nugget,next,nugget],[(nugget,1),(next,1),(nugget,1)]);
        Check(split.AfterQuickCraft(nugget,true)!.Matches(new(4,1,split.Sequence,[(next,1),(nugget,1)])),
            "remove only the first matching recipe row");
        var last=new ArtisanListMark(4,84,run,[(next,1)]);
        var done=last.AfterQuickCraft(next,true)!;
        Check(done.Matches(new(4,85,run,[])) && done.AfterQuickCraft(next,true)==null,
            "let Artisan clean up the final item without rewinding");
        var returned=new ArtisanActivity(false,false,false,true);
        Check(returned.After(9,9,false,true,ArtisanTask.List,finish.Matches(new(4,70,run,[(nugget,14),(next,1)])),true)
            ==ArtisanStep.Resume,"resume at the settled position across a login");
        Check(returned.After(9,8,false,true,ArtisanTask.List,true,true)==ArtisanStep.Wait &&
            returned.After(9,9,false,true,ArtisanTask.List,finish.Matches(start),true)==ArtisanStep.KeepPaused &&
            stopped.After(9,9,false,true,ArtisanTask.List,true,false,true)==ArtisanStep.ReleaseStoppedList,
            "respect the owner, changed checkpoint and an explicit stop");
        Console.WriteLine($"PASS Companion 1016 · {checks} Quick Synthesis handoff checks");
    }
}
