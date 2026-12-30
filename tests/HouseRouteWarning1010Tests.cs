using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Newtonsoft.Json;

internal static class HouseRouteWarning1010Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("House route warning · "+label);
            checks++;
        }
        const long now=1_800_000_000;
        const string forward="Entrance forward step stopped: OutsideCorridor; position <1, 2, 3>. No circling or repeated push was started.";
        const string ground="No walkable ground beneath the character after 10s · no support · territory 979 · position <3, 2, 1>.";
        const string blocked="Saved house route blocked · check the furniture or record the route again.";
        foreach(string problem in new[]{forward,ground,blocked,"No connected walkable route found. Route retries used: 3/3."})
            Check(!string.IsNullOrWhiteSpace(HouseRouteBook.PathProblem(problem)),"recognize "+problem);
        foreach(string unrelated in new[]{"Navigation stopped by your movement.","Saved route stopped by your movement.",
            "The expected entrance prompt was not available.","The game did not confirm entry into the FC workshop.",
            "Estate teleport did not complete. Check the game's teleport message, then retry.",
            "Character or world changed; estate travel stopped.","Login failed","No Summoning Bell found",
            "Saved route stopped · pairing or estate changed."})
            Check(HouseRouteBook.PathProblem(unrelated)==null,"ignore "+unrelated);

        var privateHome=new SharedHouse("home","A1","Private house","Garden","Rafflesia","Empyreum",
            7,23,"Small","Willow Vale","","",DateTimeOffset.FromUnixTimeSeconds(now-10*86400),false);
        var fc=privateHome with{Id="fc",GameHouseId="A2",Type="Free Company house",Name="Orchard",Plot=42,FcId="123"};
        var owner=new SharedCharacter("a",privateHome.OwnerName,privateHome.World,"Dynamis","NA","Main",
            [fc,privateHome],"account",FcMember:true,FcId:"123",FcMaster:true,ContentId:"100");
        string Door(SharedHouse h)=>HouseRouteBook.Key(408,979,h.Ward,h.Plot,false);
        var outside=Door(fc);
        var inside=HouseRouteBook.Key(408,979,fc.Ward,fc.Plot,true);
        var home=Door(privateHome);
        HouseStep[] walk=[new(0,1,0,0),new(1,1,0,0)];
        var fcLog=new VentureLog(now-600,owner.Name,"inside the FC workshop · "+forward);
        var homeLog=new VentureLog(now-120,owner.Name,"inside the private house · "+ground);
        VentureLog[] log=[homeLog,fcLog];
        var imported=new HouseRouteBook();
        Check(imported.ImportWarnings([owner],log,now,Door) && imported.Warnings.Count==2,
            "import recent verified FC and private travel failures for the same owner");
        Check(imported.Warnings.TryGetValue(outside,out var yard) && yard.Historical && yard.At==fcLog.At &&
            yard.Reason.Length>0 && !imported.Warnings.ContainsKey(inside),
            "the FC forward step failed outside even though the destination was the workshop");
        Check(imported.Warnings.TryGetValue(home,out var personal) && personal.Historical && personal.At==homeLog.At,
            "private failures stay on the private plot");
        Check(!imported.ImportWarnings([owner],log,now,Door) && imported.Warnings[outside].Count==1,
            "an existing warning is not counted twice when the roster refreshes");
        imported.Warnings.Remove(outside);
        var saved=JsonConvert.DeserializeObject<HouseRouteBook>(JsonConvert.SerializeObject(imported))!;
        Check(!saved.ImportWarnings([owner],log,now+60,Door) && saved.Warnings.Count==1 &&
            saved.Warnings[home].Historical && saved.Warnings[home].At==homeLog.At,
            "dismissal, import state and the other leg persist after reloading");

        bool NoImport(SharedCharacter[] roster,params VentureLog[] records)
        {
            var book=new HouseRouteBook();
            book.ImportWarnings(roster,records,now,Door);
            return book.Warnings.Count==0;
        }
        Check(NoImport([owner],fcLog with{At=now-30*86400-1},homeLog with{At=now+60}),
            "reject stale and future observations");
        Check(NoImport([owner],fcLog with{Character="Unknown Name"},homeLog with{Message="Skipped · "+homeLog.Message},
            fcLog with{Message="inside the FC workshop · No Summoning Bell found"},
            homeLog with{Message="inside the private house · Saved route stopped by your movement."}),
            "only a matching character and a direct estate path failure qualify");
        Check(NoImport([owner],fcLog with{Message="inside the FC workshop · "+ground}),
            "the FC destination alone cannot identify the failed side of the door");
        Check(NoImport([owner,owner with{Id="b",ContentId="101",World="Kraken"}],fcLog,homeLog),
            "a name shared across worlds cannot identify a character");
        Check(NoImport([owner with{Houses=[fc,fc with{Id="second",GameHouseId="A3",Plot=43}]}],fcLog),
            "do not choose between two possible FC plots");
        Check(NoImport([owner with{FcMember=false,Houses=[fc,privateHome with{OwnerName="Other Owner"}]}],fcLog,homeLog),
            "skip former FC members and private tenants");
        Check(NoImport([owner with{Houses=[fc with{LastEntry=DateTimeOffset.FromUnixTimeSeconds(now-1)}]}],fcLog),
            "a later verified entry supersedes the older failure");
        var recorded=new HouseRouteBook();
        recorded.Edit(home,walk);
        recorded.Apply([new HouseTrail(outside,1,walk)],null,null);
        recorded.ImportWarnings([owner],log,now,Door);
        Check(recorded.Warnings.Count==0,"protect existing local and paired door recordings during migration");
        var deferred=new HouseRouteBook();
        deferred.Warn(outside,"Live issue",now);
        Check(!deferred.ImportWarnings([],log,now,Door) && deferred.ImportWarnings([owner],log,now,Door) &&
            deferred.Warnings.ContainsKey(home) && deferred.Warnings[outside] is {Reason:"Live issue",Historical:false,Count:1},
            "wait for the roster and preserve live reports when importing");

        var priorVisit=fcLog with{At=now-8*86400};
        var archived=new HouseRouteBook();
        archived.ImportWarnings([owner],[priorVisit,priorVisit],now,Door);
        Check(archived.Warnings[outside].Count==1,"deduplicate an older visit repeated across exports");
        var recentEntry=new HouseRouteBook();
        recentEntry.ImportWarnings([owner],log,now,Door,new Dictionary<(string,string),long>{{(owner.Name,outside),now}});
        Check(!recentEntry.Warnings.ContainsKey(outside) && recentEntry.Warnings.ContainsKey(home),
            "entry in an exported report clears only the matching house");
        var live=new HouseRouteBook();
        live.Warn(outside,forward,now);
        live.Warn(inside,blocked,now);
        live.Warn(outside,ground,now+300,fallback:true);
        Check(live.Warnings.Count==2 && live.Warnings[outside] is {Count:2,Fallback:true,Historical:false} &&
            live.Warnings[outside].At==now+300 && live.Warnings[inside].Count==1,
            "count repeat failures and keep fallback information on the affected leg");
        live.Edit(outside,walk);
        Check(!live.Warnings.ContainsKey(outside) && live.Warnings.ContainsKey(inside),
            "recording outside leaves the workshop warning intact");
        var sent=live.Queue[outside];
        var ack=sent with{Revision=1,Points=[..walk]};
        live.Warn(outside,blocked,now+600);
        live.Apply([ack],sent,ack);
        Check(live.Warnings.ContainsKey(outside) && live.Queue.Count==0,
            "a sync receipt for the same walk preserves a failure observed after recording");
        var changed=ack with{Revision=2,Points=[walk[0],walk[1] with{X=2}]};
        live.Apply([changed],null,null);
        Check(!live.Warnings.ContainsKey(outside) && live.Warnings.ContainsKey(inside) &&
            live.Read(outside).SequenceEqual(changed.Points),"a newer paired walk clears just its own leg");
        live.Warn(outside,blocked,now+900);
        live.Apply([ack],null,null);
        Check(live.Warnings.ContainsKey(outside),"a stale remote revision cannot dismiss a newer failure");
        live.Edit(inside,walk);
        Check(!live.Warnings.ContainsKey(inside) && live.Warnings.ContainsKey(outside),
            "an inside-only recording preserves the outside warning");
        var attempt=new HouseRouteAttempt(live,inside,true);
        Check(attempt.Report(live,"Changed approach",now,true) && !attempt.Confirm(live) &&
            live.Warnings[inside] is {Fallback:true,Count:1},
            "entering after a fallback retains the warning");
        Check(!attempt.Report(live,"Repeat fallback",now+1,true) &&
            attempt.Report(live,"Blocked",now+2,false) &&
            live.Warnings[inside] is {Fallback:false,Reason:"Blocked",Count:1},
            "a failed fallback is one visit and shows the final reason");
        var clean=new HouseRouteAttempt(live,inside,true);
        Check(clean.Confirm(live) && !live.Warnings.ContainsKey(inside) && live.Warnings.ContainsKey(outside),
            "a later clean workshop entry only clears the verified leg");
        var prior=new HouseRouteAttempt(live,outside,false);
        Check(!prior.Report(new HouseRouteBook(),"Wrong pairing",now+901,false) && !prior.Confirm(new HouseRouteBook()),
            "a pairing change invalidates a pending report or confirmation");
        live.Edit(outside,walk);
        live.Warn(outside,"New route",now+902);
        Check(!prior.Report(live,"Old route",now+903,false) && !prior.Confirm(live) &&
            live.Warnings[outside].Reason=="New route","an older trip cannot change a replacement route's warning");
        Console.WriteLine($"PASS Companion 1010 · {checks} house route warning checks");
    }
}
