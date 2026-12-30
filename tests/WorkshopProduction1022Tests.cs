using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class WorkshopProduction1022Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool result,string reason)
        {
            if(!result)throw new InvalidOperationException("Production scene · "+reason);
            checks++;
        }
        var now=DateTimeOffset.UnixEpoch;
        const string advance="Advance to the next phase of production. (Quality: 54/100)";
        const string finish="Complete the construction of the modified whale-class pressure hull. (Quality: 50/100)";
        var q=new WorkshopQueueSave{World=410,House="Workshop",Character=42,Completed=3,
            Items=[new(24358,"Modified Whale-class Pressure Hull",8)]};
        var phase=new WorkshopPhase(24358,0,3,[new(26518,"Whale-class Pressure Hull Frame",1,1,1),
            new(14935,"Galvanized Garlond Steel",3,9,9)]);
        WorkshopProductionScene? Arm(WorkshopPhase p,string action)=>WorkshopProductionScene.Arm(q,p,653,action,now);
        var scene=Arm(phase,advance)!;
        var id=scene.Identity(q,phase,653,now.AddSeconds(3));
        Check(id.Length>0,"recorded phase advance");
        Check(scene.Identity(q,phase,653,now.AddSeconds(6))==id,"same scene during retry");
        Check(Arm(phase with{Phase=2},finish)!=null,"recorded completion");
        Check(Arm(phase,"Advance to the next phase of production.")!=null,"plain advance");
        Check(Arm(phase,advance.Replace("54","0"))!=null,"zero quality");
        Check(Arm(phase,advance.Replace("54","100"))!=null,"full quality");
        Check(Arm(phase,advance.Replace("54","101"))==null,"invalid quality");
        Check(Arm(phase,advance+" Other action")==null,"extra text");
        Check(Arm(phase,"Contribute materials.")==null,"different menu entry");
        Check(Arm(phase,finish)==null,"cannot complete earlier phase");
        Check(Arm(phase with{Phase=2},advance)==null,"cannot advance final phase");
        Check(Arm(phase with{Phase=2},finish.Replace("whale","shark"))==null,"wrong project in option");
        Check(Arm(phase with{Rows=[phase.Rows[0] with{SetsDelivered=0}]},advance)==null,"missing frame");
        Check(Arm(phase with{ItemId=24359},advance)==null,"wrong queued item");
        Check(scene.Identity(q,phase,653,now.AddSeconds(11))=="","expired");
        Check(scene.Identity(q,phase,653,now.AddMilliseconds(-1))=="","clock changed");
        Check(scene.Identity(q,phase,654,now)=="","changed territory");
        Check(scene.Identity(q,phase with{Phase=1},653,now)=="","changed phase");
        Check(scene.Identity(null,phase,653,now)=="","no active queue");
        q.Completed++;
        Check(scene.Identity(q,phase,653,now)=="","another copy of same project");
        q.Completed--;q.World++;
        Check(scene.Identity(q,phase,653,now)=="","wrong world");
        q.World--;q.Character++;
        Check(scene.Identity(q,phase,653,now)=="","wrong character");
        q.Character--;q.House="Different estate";
        Check(scene.Identity(q,phase,653,now)=="","wrong workshop");
        q.House="Workshop";q.Items[0]=q.Items[0] with{ItemId=24359};
        Check(scene.Identity(q,phase,653,now)=="","changed queue");
        Console.WriteLine($"PASS Companion 1022 · {checks} production scene checks");
    }
}
