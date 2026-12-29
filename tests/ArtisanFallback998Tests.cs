using System.Numerics;
using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Step=EquinoxCompanion.ArtisanReturnStep;

internal static class ArtisanFallback998Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool condition,string name)
        {
            if(!condition)throw new InvalidOperationException("Artisan fallback · "+name);
            checks++;
        }
        var now=DateTimeOffset.UnixEpoch;
        var door=new ArtisanOrigin(73,341,Vector3.Zero,null,16);
        var workshop=new ArtisanOrigin(73,423,new(10,0,0),new("FC",73,341,16,17,1023,false,true));
        var route=new ArtisanReturnPlan(workshop);
        Check(route.Next(door,now)==Step.Travel,"prefer returning inside");
        route.Attempted=true;
        Check(route.Next(workshop with{Position=Vector3.Zero},now)==Step.Walk &&
            route.Next(workshop,now)==Step.Arrived,"still walk to the original position after entry");
        Check(route.Next(door,now)==Step.Blocked,"a failed entry cannot trigger another teleport");
        route.ResumeInPlace();
        Check(route.Origin==null && route.Next(door,now.AddMinutes(1))!=Step.Travel,
            "discard the destination after failure, even if the game is busy for a while");

        var arrival=new ArtisanReturnPlan(workshop);
        Check(arrival.Next(null,now)==Step.Wait && arrival.Next(door,now.AddSeconds(8))==Step.Travel &&
            arrival.Next(null,now.AddSeconds(13))==Step.Wait,"allow temporary delays in housing data");
        Check(arrival.Next(null,now.AddSeconds(25))==Step.Blocked && new ArtisanReturnPlan(null).Origin==null,
            "unavailable position does not block the handoff forever");
        var timed=new ArtisanReturnPlan(workshop){Deadline=now.AddMinutes(2)};
        Check(!timed.Expired(now) && timed.Expired(now.AddMinutes(2)) &&
            timed.Next(door,now.AddMinutes(2))==Step.Blocked,"bound the walk");
        timed.ResumeInPlace();
        Check(!timed.Expired(now.AddMinutes(3)) && timed.Origin==null,"do not keep firing the timeout during fallback");
        var warp=new ArtisanReturnPlan(workshop){Attempted=true,TeleportUntil=now.AddSeconds(45)};
        Check(warp.Next(door,now)==Step.Wait && warp.Next(door,now.AddSeconds(45))==Step.Blocked,
            "let a pending teleport finish before giving up");

        var paused=new ArtisanActivity(true,true,false,true);
        var loggedOut=new ArtisanActivity(false,false,false,true);
        Check(paused.After(42,42,false,true,ArtisanTask.List,true,false)==ArtisanStep.Resume &&
            loggedOut.After(42,42,false,true,ArtisanTask.List,true,true)==ArtisanStep.Resume,
            "resume the owned list on the original character with or without a login");
        Check(paused.After(42,43,false,true,ArtisanTask.List,true,true)==ArtisanStep.Wait &&
            paused.After(42,42,true,true,ArtisanTask.List,true,true)==ArtisanStep.Wait &&
            paused.After(42,42,false,false,ArtisanTask.List,true,true)==ArtisanStep.Wait,
            "no early resume during other work or movement");
        Check(paused.After(42,42,false,true,ArtisanTask.List,false,true)==ArtisanStep.KeepPaused &&
            paused.After(42,42,false,true,ArtisanTask.List,true,true,true)==ArtisanStep.ReleaseStoppedList,
            "a changed list or an explicit stop wins over fallback");
        Console.WriteLine($"PASS Companion 998 · {checks} Artisan return fallback checks");
    }
}
