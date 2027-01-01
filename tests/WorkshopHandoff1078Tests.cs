using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class WorkshopHandoff1078Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Workshop handoff · "+why);
            checks++;
        }

        // 20:00:37 exact resume, then 20:04:56 an unverified position
        // after the next submarine tour. Only the latter needs a replan.
        var idle=new ArtisanActivity(false,false,false,true);
        Check(idle.After(22,22,false,true,ArtisanTask.List,true,true)==ArtisanStep.Resume,"exact position");
        Check(idle.After(22,22,false,true,ArtisanTask.List,false,true)==ArtisanStep.KeepPaused,"never force an index");
        bool Can(ArtisanActivity a,ArtisanTask mode=ArtisanTask.List,bool seen=true,bool away=true,
            bool stop=false,bool cycle=true,bool selection=true,bool queue=true)=>
            a.CanReplanWorkshop(mode,seen,away,stop,cycle,selection,queue);
        Check(Can(idle),"idle after confirmed workshop interruption");
        Check(!Can(idle,seen:false),"unconfirmed stop request");
        Check(!Can(idle,away:false),"manual same-character activity");
        Check(!Can(idle,stop:true),"explicit stop");
        Check(!Can(idle,cycle:false),"old controller");
        Check(!Can(idle,selection:false),"different selected list");
        Check(!Can(idle,queue:false),"changed queue");
        Check(!Can(idle,ArtisanTask.Repeat) && !Can(idle,ArtisanTask.None),"no repeat or unrelated tasks");
        for(int bits=0;bits<16;bits++)
        {
            var state=new ArtisanActivity((bits&1)!=0,(bits&2)!=0,(bits&4)!=0,(bits&8)!=0);
            Check(Can(state)==(bits==8),"only idle Lists stop "+bits);
        }
        Check(idle.CanReleaseIdleListStop(Can(idle),true,"Lists","IdleNormal",true,false,false),"verified idle");
        Check(!idle.CanReleaseIdleListStop(Can(idle),true,"Lists","QuickCraft",true,false,false),"in-flight craft");
        Check(!idle.CanReleaseIdleListStop(Can(idle),true,"Endurance","IdleNormal",true,false,false),"wrong IPC mode");
        Check(!idle.CanReleaseIdleListStop(Can(idle),true,"Lists","IdleNormal",true,false,true),"other operation");

        var parts=Enumerable.Range(0,220).Select(i=>new RetrievalEntry(21794,"Hull",1)
            {WorkshopGroup=i<40?"Kits 1–10":"Following"}).ToArray();
        var q=new WorkshopQueueSave{Character=22,Items=parts,SplitThroughGroup="Kits 1–10"};
        var guard=new WorkshopReconnectPolicy(q,408,7);
        Check(Can(idle,queue:guard.Matches(q,22,408,7)),"same crafter and FC");
        Check(!Can(idle,queue:guard.Matches(q,23,408,7)) && !Can(idle,queue:guard.Matches(q,22,408,8)) &&
            !Can(idle,queue:guard.Matches(q,22,409,7)),"another character, FC or world");
        q.SplitThroughGroup="";
        Check(!Can(idle,queue:guard.Matches(q,22,408,7)),"end group changed");
        q.SplitThroughGroup="Kits 1–10";
        var window=new WorkshopWindow(parts,Enumerable.Repeat(WorkshopChapter.Registration,220).ToArray());
        const uint bar=5057,ore=5111;
        Dictionary<uint,RetrievalRecipe[]> recipes=new(){
            [bar]=[new(91,bar,1,[new(ore,"Ore",2)],"Smith")]};
        foreach(int done in new[]{0,6,7,9,10})
        {
            // Quit may have completed one more ingot. Only ten were supplied
            // for this load. Later loads need thirty more from the same group.
            Dictionary<uint,int> bags=new(){[bar]=done,[ore]=(10-done)*2};
            bool complete=WorkshopBatchPolicy.OutputsPresent(new RetrievalEntry[]{new(bar,"Ingot",10)},bags);
            Check(complete==(done==10),"complete load goes straight to storage "+done);
            if(complete)continue;
            var all=WorkshopBatchPolicy.Prepare([new(bar,"Ingot",1,40)],0,bags,[],[],recipes,true);
            WorkshopArtisanBatch Fit(bool resume)=>WorkshopSplitPolicy.Fit(window,all,recipes,bags,
                _=>new(1,20,""),10,suppliedOnly:resume);
            var rest=Fit(true);
            Check(rest.Materials.Plan.Steps.Single().Crafts==10-done && rest.Materials.Plan.Missing.Length==0,
                "credit actual inventory, keep the supplied prefix "+done);
            Check(Fit(false).Materials.Plan.Steps.Single().Crafts==10,"later gathering still planned "+done);
        }
        Check(q.Completed==0 && q.Items.Length==220 && q.SplitThroughGroup=="Kits 1–10","unchanged queue");
        Console.WriteLine($"PASS Workshop handoff 1078 · {checks} checks");
    }
}
