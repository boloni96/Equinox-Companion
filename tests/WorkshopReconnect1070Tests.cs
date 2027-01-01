using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class WorkshopReconnect1070Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string cause)
        {
            if(!ok)throw new Exception("Workshop reconnect · "+cause);
            checks++;
        }
        var parts=new[]{new RetrievalEntry(21794,"Hull",10){WorkshopGroup="Kits 1–10"},
            new RetrievalEntry(21795,"Stern",10){WorkshopGroup="Kits 11–20"}};
        var q=new WorkshopQueueSave{Character=22,Items=parts,Completed=3,SplitThroughGroup="Kits 11–20"};
        var before=new WorkshopReconnectPolicy(q,408,7);
        bool Same()=>before.Matches(q,22,408,7);
        Check(Same(),"unbound gathering queue");
        Check(!before.Matches(q,23,408,7) && !before.Matches(q,22,409,7) && !before.Matches(q,22,408,0) &&
            !before.Matches(q,22,408,8),"same crafter, home world and FC");
        Check(!before.Matches(new(){Character=22,Items=parts,Completed=3,SplitThroughGroup=q.SplitThroughGroup},22,408,7),
            "same display name does not prove queue ownership");
        q.SplitThroughGroup="";
        Check(!Same(),"do not widen range");
        q.SplitThroughGroup="Kits 11–20";
        q.Completed++;
        Check(!Same(),"stale collection count");
        q.Completed--;
        q.Items=parts.ToArray();
        Check(!Same(),"replaced schedule");
        q.Items=parts;
        q.QuickSynthesisAll=true;
        Check(!Same(),"changed Artisan mode");
        q.QuickSynthesisAll=false;q.World=408;q.House="A";
        Check(!Same(),"different workshop");
        var bound=new WorkshopReconnectPolicy(q,408,7);
        Check(bound.Matches(q,22,408,7),"confirmed workshop");
        for(int i=0;i<32;i++)
        {
            var resume=WorkshopReconnectPolicy.RestartGathering((i&1)!=0,(i&2)!=0,(i&4)!=0,(i&8)!=0,(i&16)!=0);
            Check(resume==(i==17),"GBR verification, active, busy, covered and interrupted "+i);
        }
        var normal=RetrievalQuality.NqOnly;
        var high=RetrievalQuality.HqOnly;
        WorkshopBulkBatch[] storage=[
            new(false,RetrievalQuality.Any,[]){RetainerParts=[
                new(false,normal,[new(500,"Ore",80)]),new(false,high,[new(500,"Ore",30)])]},
            new(true,normal,[new(500,"Ore",20)])];
        var nq=WorkshopReconnectPolicy.Targets(storage,normal,_=>10);
        var hq=WorkshopReconnectPolicy.Targets(storage,high,_=>2);
        Check(nq.Length==1 && nq[0].Quantity==110 && hq.Length==1 && hq[0].Quantity==32,
            "absolute targets include preexisting bags and keep NQ and HQ separate");
        Check(WorkshopReconnectPolicy.Outstanding(nq,_=>85).Single().Quantity==25,"withdraw only outstanding stock");
        Check(WorkshopReconnectPolicy.Outstanding(hq,_=>32).Length==0 &&
            WorkshopReconnectPolicy.Outstanding(nq,_=>130).Length==0,"settled moves are never repeated");
        var saved=WorkshopBatchCheckpoint.Capture(q,408,7,3,7,0,2,"TurnIn",parts);
        saved.SplitRun=true;saved.SplitStopAfter=true;
        Check(saved.Matches(q,22,408,7) && saved.Left==4 && saved.SplitThroughGroup=="Kits 11–20" &&
            saved.SplitStopAfter,"bounded turn-in and delivery pause survive");
        q.PendingDeposit=21794;q.DepositInFlight=1;
        Check(!WorkshopQueueBook.CanSwitch(q),"do not repeat a deposit with no receipt");
        Console.WriteLine($"PASS workshop reconnect 1070 · {checks} checks");
    }
}
