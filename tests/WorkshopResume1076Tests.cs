using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class WorkshopResume1076Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new Exception("Workshop resume · "+why);
            checks++;
        }
        // Main, projects 1–40. Processing cleared across login while the IPC
        // stop stayed set. The same gate is used with and without a saved list.
        var stopped=new ArtisanActivity(false,false,false,true);
        bool Can(ArtisanActivity state,bool clicked=true,bool verified=true,string? mode="Lists",
            string? craft="IdleNormal",bool inactive=true,bool busy=false,bool blocked=false)=>
            state.CanReleaseIdleListStop(clicked,verified,mode,craft,inactive,busy,blocked);
        Check(Can(stopped),"explicit start with a stranded list stop");
        Check(!Can(stopped,clicked:false),"no timer release");
        Check(!Can(stopped,verified:false),"no release on another queue");
        Check(!Can(stopped,blocked:true),"no release during a handoff or duty queue");
        Check(!Can(stopped,busy:true),"no pending tasks");
        Check(!Can(stopped,inactive:false),"no processing or stopping after craft");
        foreach(var mode in new string?[]{null,"","Endurance","None","Other"})
            Check(!Can(stopped,mode:mode),"wrong mode "+mode);
        foreach(var craft in new string?[]{null,"InvalidState","IdleBetween","QuickCraft","InProgress"})
            Check(!Can(stopped,craft:craft),"not idle "+craft);
        foreach(var state in new[]{stopped with{List=true},stopped with{Paused=true},stopped with{Repeat=true},
            stopped with{List=true,Paused=true},stopped with{List=true,Repeat=true}})
        {
            Check(!Can(state),"active or ambiguous before release");
            Check(!(state with{StopRequested=false}).IdleAfterRelease,"new work after release");
        }
        var clear=stopped with{StopRequested=false};
        Check(!Can(clear) && !stopped.IdleAfterRelease && clear.IdleAfterRelease,"one release and explicit confirmation");

        // Artisan has removed successful rows. StartList resets its local
        // index and expands only the remaining recipes. Test positions 1 and 2.
        uint[] ids=[91,98,91,100];int[] counts=[3,4,2,1];
        uint[] full=[91,91,91,98,98,98,98,91,91,100];
        uint[] live=full[3..];
        int? From(int p,uint[] sequence)=>WorkshopResumePolicy.RestartPosition(ids,counts,p,sequence);
        Check(WorkshopResumePolicy.SameRecipes(ids,counts,full) && From(3,full)==null,"original sequence keeps its position");
        Check(From(3,live)==0 && From(4,live)==1,"checkpoint offsets after restart");
        var minimum=From(5,live);
        Check(minimum==2 && WorkshopResumePolicy.ValidProgress(live,minimum.Value,2,[(98u,2),(91u,2),(100u,1)]),
            "after two current crafts");
        Check(!WorkshopResumePolicy.ValidProgress(live,2,1,[(98u,3),(91u,2),(100u,1)]),"cannot rewind");
        Check(!WorkshopResumePolicy.ValidProgress(live,2,2,[(98u,3),(91u,2),(100u,1)]),"stale remaining rows");
        Check(From(2,live)==null && From(0,live)==null,"do not assume unobserved progress");
        Check(From(2,full[2..])==0,"mid-row prefix");
        Check(From(10,full[9..])==1 && From(11,live)==null,"end boundary");
        Check(From(5,[])==null && From(-1,live)==null,"invalid position or empty replacement");
        Check(From(3,[98,98,98,91,98,91,100])==null,"reordered");
        Check(From(3,[98,98,98,98,91,91,88])==null,"edited final recipe");
        Check(From(5,full[..^2])==null && From(5,[..full,91])==null,"wrong tail or extra");
        Check(WorkshopResumePolicy.RestartPosition([91,0],[3,1],3,[91])==null &&
            WorkshopResumePolicy.RestartPosition([91,98],[3,-1],3,[91])==null &&
            WorkshopResumePolicy.RestartPosition(ids,[3],3,live)==null,"malformed runs");
        var runs=WorkshopResumePolicy.RecipeRuns(full);
        Check(runs.Ids.SequenceEqual(ids) && runs.Counts.SequenceEqual(counts),"nonadjacent repeated recipes stay separate");
        var next=WorkshopResumePolicy.RecipeRuns(live);
        Check(WorkshopResumePolicy.SameRecipes(next.Ids,next.Counts,live) &&
            WorkshopResumePolicy.RestartPosition(next.Ids,next.Counts,2,live[2..])==0,"second stop and resume");
        Console.WriteLine($"PASS Workshop resume 1076 · {checks} checks");
    }
}
