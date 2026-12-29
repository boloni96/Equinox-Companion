using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Newtonsoft.Json;
using Book=EquinoxCompanion.WorkshopQueueBook;

internal static class WorkshopQueue983Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Workshop queues · "+why);
            checks++;
        }
        void Reject(Action action,string why)
        {
            try{action();}
            catch(InvalidOperationException){checks++;return;}
            throw new InvalidOperationException("Workshop queues allowed "+why);
        }

        // Existing single-queue saves have no name or inactive list.
        const ulong leonis=11,alt=22;
        var c=JsonConvert.DeserializeObject<Configuration>("""
            {"WorkshopQueues":[{"Character":11,"AutoFramesDisabled":true,"Items":[
            {"ItemId":21795,"Name":"Shark-class Stern","Quantity":4,"Purpose":1},
            {"ItemId":24358,"Name":"Modified Whale-class Pressure Hull","Quantity":62,"Purpose":3}]}]}
            """)!;
        var main=Book.Active(c,leonis);
        Check(main.Name=="Main" && Book.For(c,leonis).Single()==main && !main.AutoFrames &&
            main.Items.Sum(i=>i.Quantity)==66,"load the old queue in place");
        var fit=new WorkshopFitSelection("fc","Scorpion",1,99,[23,24,37,34],[31,24,25,34]);
        main.UpgradeBatches=[new(DateTimeOffset.UnixEpoch,[fit],[],[main.Items[0]],[main.Items[1]],[])];
        main.Completed=2;
        main.FrameBases=1;
        WorkshopPolicy.BindForRun(main,1,"Original");
        var sterns=Book.Create(c,main,"  Sterns  ");
        Check(sterns.Name=="Sterns" && sterns.Character==leonis && !sterns.AutoFrames &&
            sterns.Items.Length==0 && sterns.UpgradeBatches.Length==0 && sterns.Completed==0 &&
            sterns.FrameBases==0 && sterns.World==0 && sterns.House=="","start clean and inherit the frame preference");
        Check(c.WorkshopQueues.Single()==sterns && c.SavedWorkshopQueues.Single()==main &&
            Book.For(c,leonis).SequenceEqual([sterns,main]),"only the selected queue is exposed to existing runners");
        sterns.Items=[new(24347,"Syldra-class Stern",3)];
        WorkshopPolicy.BindForRun(sterns,2,"Second");
        Check(WorkshopPolicy.Next(Book.Active(c,leonis))?.ItemId==24347,"the second queue can run first");
        sterns.Completed=1;
        Reject(()=>Book.Delete(c,sterns),"deletion with projects");
        Reject(()=>Book.Create(c,sterns,"  mAiN  "),"duplicate queue name");
        Reject(()=>Book.Rename(c,sterns,"MAIN"),"rename over another queue");
        Reject(()=>Book.Create(c,sterns,"  "),"blank name");
        Reject(()=>Book.Rename(c,sterns," "),"blank rename");
        Reject(()=>Book.Create(c,main,"Stale"),"create using an old selection");
        Reject(()=>Book.Select(c,main,sterns),"switch from an old selection");
        Reject(()=>Book.Select(c,sterns,new(){Character=leonis,Name="Main"}),"switch to an unknown object");

        var other=Book.Active(c,alt);
        var otherSterns=Book.Create(c,other,"Sterns");
        Reject(()=>Book.Select(c,sterns,other),"activation across characters");
        Check(Book.For(c,leonis).Length==2 && Book.Active(c,alt)==otherSterns &&
            otherSterns.AutoFrames && Book.Active(c,leonis)==sterns,"separate names and selections by character");
        Book.Rename(c,sterns,"Bayberry · 3");
        var trial=Book.Create(c,sterns,"Trial");
        Book.Select(c,trial,main);
        Book.Select(c,main,sterns);
        Check(Book.For(c,leonis).Length==3 && Book.For(c,leonis).First()==sterns &&
            c.WorkshopQueues.Count==2 && c.SavedWorkshopQueues.Count==3,"switch among three queues without duplication");
        Book.Select(c,sterns,trial);
        var restored=Book.Delete(c,trial);
        if(restored!=sterns)Book.Select(c,restored,sterns);
        var snapshot=c.Snapshot();
        WorkshopPolicy.EditRemaining(sterns,0,1);
        main.Completed=3;
        c=JsonConvert.DeserializeObject<Configuration>(JsonConvert.SerializeObject(snapshot))!;
        sterns=Book.Active(c,leonis);
        main=Book.For(c,leonis).Single(q=>q.Name=="Main");
        Check(sterns.Name=="Bayberry · 3" && sterns.Items.Single().Quantity==3 &&
            sterns.Completed==1 && sterns.House=="Second" && !sterns.AutoFrames,"persist the active queue and isolate snapshots");
        Book.Select(c,sterns,main);
        Check(Book.Active(c,leonis)==main && main.Completed==2 && main.FrameBases==1 &&
            main.Items.Sum(i=>i.Quantity)==66 && main.House=="Original" && main.World==1 &&
            WorkshopPolicy.Next(main)?.ItemId==21795,"restore progress, order and workshop binding");
        var saved=main.UpgradeBatches.Single().Fits.Single();
        Check(saved.Fc==fit.Fc && saved.Registration==fit.Registration && saved.Target.SequenceEqual(fit.Target)
            && sterns.UpgradeBatches.Length==0,"restore only the original delivery assignments");
        Book.Select(c,main,sterns);
        WorkshopPolicy.Clear(sterns,0,"");
        Check(sterns.Name=="Bayberry · 3" && main.Items.Length==2 && main.UpgradeBatches.Length==1,
            "clear only the selected queue");

        foreach(Action<int> change in new Action<int>[] {
            n=>sterns.ReadyToCollect=(uint)n,n=>sterns.PendingCollection=(uint)n,
            n=>sterns.PendingDeposit=(uint)n,n=>sterns.DepositInFlight=n
        }){
            change(1);
            Check(!Book.CanSwitch(sterns),"lock unfinished transfers");
            Reject(()=>Book.Select(c,sterns,main),"switch during a pending operation");
            Reject(()=>Book.Create(c,sterns,"Another"),"create during a pending operation");
            Reject(()=>Book.Delete(c,sterns),"delete during a pending operation");
            Check(Book.For(c,leonis).SequenceEqual([sterns,main]),"failed operations preserve both queues");
            change(0);
        }
        Check(Book.CanSwitch(sterns) && Book.Delete(c,sterns)==main && Book.For(c,leonis).Single()==main &&
            Book.Active(c,alt).Name=="Sterns","delete an empty queue and restore the remaining selection");
        WorkshopPolicy.Clear(main,0,"");
        Reject(()=>Book.Delete(c,main),"deleting a character's last queue");
        // Separate the last three general projects from a saved upgrade queue.
        main.Items=[new(21795,"Shark-class Stern",4){Purpose=WorkshopPurpose.FrameOriginal},
            new(24358,"Modified Whale-class Pressure Hull",62){Purpose=WorkshopPurpose.Upgrade},
            new(24347,"Syldra-class Stern",3)];
        main.UpgradeBatches=[new(DateTimeOffset.UnixEpoch,[fit],[],[main.Items[0]],[main.Items[1]],[])];
        Check(Book.Movable(main).Single().Row==2,"only the manual stern row can move");
        Reject(()=>Book.Create(c,main,"Bad",1),"moving upgrades out of an assigned batch");
        Reject(()=>Book.Create(c,main,"Bad",0),"moving frame originals");
        Reject(()=>Book.Create(c,main,"Bad",9),"moving an unknown row");
        Reject(()=>Book.Create(c,main,"Main",2),"removing a row before validating the name");
        Check(main.Items.Sum(e=>e.Quantity)==69 && Book.Active(c,leonis)==main,"invalid moves preserve the source");
        var only=Book.Create(c,main,"Three sterns",2);
        Check(only.Items.Single().Quantity==3 && only.Items.Single().ItemId==24347 &&
            only.UpgradeBatches.Length==0 && main.Items.Sum(e=>e.Quantity)==66 && main.UpgradeBatches.Single().Fits[0]==fit,
            "move exactly the three remaining sterns without duplicating the 66 projects or the fit receipt");
        only.Completed=1;
        var remaining=Book.Create(c,only,"Remaining",0);
        Check(remaining.Items.Single().Quantity==2 && remaining.Completed==0 && only.Items.Single().Quantity==1 &&
            only.Completed==1 && !Book.Movable(only).Any(),"completed copies stay with their original queue");
        only.AutoFrames=true;
        remaining.AutoFrames=false;
        Book.Select(c,remaining,only);
        Check(!only.AutoFrames,"returning to a queue uses the latest character preference");
        only.AutoFrames=true;
        Book.Select(c,only,main);
        Check(main.AutoFrames,"preference follows character when re-enabled");
        var general=new RetrievalEntry(24347,"Syldra-class Stern",3);
        main.Items=[general];main.UpgradeBatches=[new(DateTimeOffset.UnixEpoch,[fit],[],[],[general],[])];
        Check(!Book.Movable(main).Any(),"legacy receipt rows cannot move as manual projects");
        Console.WriteLine($"PASS 983 · {checks} named workshop queue checks");
    }
}
