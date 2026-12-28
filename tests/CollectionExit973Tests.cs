using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Area = EquinoxCompanion.CollectionExitArea;
using Step = EquinoxCompanion.CollectionExitAction;

internal static class CollectionExit973Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Collection exit · "+reason);
            checks++;
        }
        static bool Eligible(bool donor=true,bool accepted=true,string venue="estate",int lines=1,
            bool started=false,bool armed=false) =>
            CollectionExitPolicy.Eligible(donor,accepted,venue,lines,started,armed);
        Check(Eligible(),"a donor with an accepted FC handoff can leave");
        Check(!Eligible(donor:false),"the waiting carrier stays put");
        Check(!Eligible(accepted:false),"wait for acceptance");
        Check(!Eligible(venue:"current") && !Eligible(venue:"market") && !Eligible(venue:""),"other venues");
        Check(!Eligible(lines:0) && !Eligible(lines:-1),"empty or invalid handoff");
        Check(!Eligible(started:true) && !Eligible(armed:true),"never travel during an armed or active trade");

        const uint stairs=2005124,exit=2002738;
        const ulong stairObject=42101,exitObject=42102;
        const string workshop="Quitter l’atelier de compagnie ?",hall="Quitter la maison ?";
        var start=DateTimeOffset.UnixEpoch;
        DateTimeOffset At(int seconds)=>start.AddSeconds(seconds);
        var run=new CollectionExitPolicy(Area.Workshop);
        Check(run.Next(Area.Unknown,start)==Step.Wait,"wait for the interior to load");
        Check(run.Next(Area.Workshop,start)==Step.Approach && run.ExitId==stairs,"find the workshop stairs");
        Check(!run.CanConfirm(stairObject,stairs,workshop,workshop,start),"never accept a pre-existing prompt");
        Check(!run.Interacted(0,stairs,start) && !run.Interacted(stairObject,exit,start) &&
              !run.Interacted(stairObject,2004361,start),"reject a missing object, hall exit or private chamber");
        Check(run.Interacted(stairObject,stairs,start) && run.Next(Area.Workshop,At(1))==Step.Confirm,
            "the stair interaction owns its prompt");
        Check(!run.Interacted(exitObject,stairs,At(1)) && run.Door==stairObject,"do not replace an active door");
        Check(!run.CanConfirm(exitObject,stairs,workshop,workshop,At(1)) &&
              !run.CanConfirm(stairObject,exit,workshop,workshop,At(1)),"both object and base ID must match");
        Check(!run.CanConfirm(stairObject,stairs,workshop,hall,At(1)) &&
              !run.CanConfirm(stairObject,stairs,workshop,"Teleport?",At(1)) &&
              !run.CanConfirm(stairObject,stairs," ","",At(1)),"reject unrelated or missing localized prompts");
        Check(run.CanConfirm(stairObject,stairs,workshop,"Quitter l’atelier\nde compagnie ?",At(2)),
            "allow line wrapping in the exact localized prompt");
        run.Confirm(At(2));
        Check(!run.CanConfirm(stairObject,stairs,workshop,workshop,At(3)) &&
              run.Next(Area.Workshop,At(3))==Step.Wait,"do not repeat a confirmation");
        Check(run.Next(Area.Unknown,At(4))==Step.Wait && run.Door==stairObject,"loading preserves the original door");
        Check(run.Next(Area.Hall,At(8))==Step.NextDoor && run.Door==0 && !run.Confirmed && run.ExitId==exit,
            "clear workshop state on arrival in the hall");
        Check(run.Next(Area.Hall,At(9))==Step.Approach && !run.Interacted(exitObject,2004626,At(9)) &&
              !run.Interacted(exitObject,2002737,At(9)),"skip additional chambers and the inbound door");
        Check(run.Interacted(exitObject,exit,At(10)) &&
              !run.CanConfirm(stairObject,stairs,workshop,workshop,At(11)) &&
              run.CanConfirm(exitObject,exit,hall,hall,At(11)),"only the current hall exit may confirm");
        run.Confirm(At(11));
        Check(run.Next(Area.Hall,At(13))==Step.Wait && run.Next(Area.Yard,At(17))==Step.Arrived,
            "wait for verified outdoor arrival before trading");

        var direct=new CollectionExitPolicy(Area.Hall);
        Check(direct.Next(Area.Hall,start)==Step.Approach && direct.Interacted(exitObject,exit,start),
            "start directly in the main hall");
        Check(!direct.CanConfirm(exitObject,exit,hall,hall,At(-1)) && direct.Next(Area.Hall,At(-1))==Step.Stop,
            "a prompt cannot predate the interaction");
        Check(direct.CanConfirm(exitObject,exit,hall,hall,At(12)) &&
              !direct.CanConfirm(exitObject,exit,hall,hall,At(13)) && direct.Next(Area.Hall,At(13))==Step.Stop,
            "expire an unanswered prompt without clicking again");
        var stuck=new CollectionExitPolicy(Area.Hall);
        Check(stuck.Interacted(exitObject,exit,start),"begin a delayed hall transition");
        stuck.Confirm(At(1));
        Check(stuck.Next(Area.Hall,At(46))==Step.Wait && stuck.Next(Area.Hall,At(47))==Step.Stop,
            "a confirmed exit cannot loop on the same door");
        Check(stuck.Next(Area.Workshop,At(48))==Step.Stop && stuck.Next(Area.Other,At(48))==Step.Stop,
            "no reverse transition or travel in an unrelated estate");
        Check(new CollectionExitPolicy(Area.Yard).Next(Area.Hall,start)==Step.Stop,
            "no interior operation from an outdoor start");
        Console.WriteLine($"PASS 973 Collection exit · {checks} checks · workshop, hall, prompts and arrival");
    }
}
