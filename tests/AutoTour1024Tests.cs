using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class AutoTour1024Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool success,string reason)
        {
            if(!success)throw new InvalidOperationException("Auto tour · "+reason);
            checks++;
        }
        SharedCharacter Member(string id,string owner,string account="a")=>
            new(id,id,"World","DC","Region",account,[],AccountId:account,ContentId:owner);
        var home=Member("Leonis","1");
        var current=Member("Caelen","2","b");
        var third=Member("Solari","3","b");
        var person=new SharedPerson("one","One",[home,current,third]);
        Check(AutoVisitHistory.CanContinue(person,home,current,2),"same person across linked accounts");
        Check(!AutoVisitHistory.CanContinue(person,home,current,3),"wrong live character");
        Check(!AutoVisitHistory.CanContinue(person,home,current,0),"logged out");
        Check(!AutoVisitHistory.CanContinue(person,home with {World="Other"},current,2),"home world changed");
        Check(!AutoVisitHistory.CanContinue(person,home with {AccountId="c"},current,2),"home account changed");
        Check(!AutoVisitHistory.CanContinue(person,home with {ContentId="9"},current,2),"home identity changed");
        Check(!AutoVisitHistory.CanContinue(person with {Characters=[current,third]},home,current,2),"home missing");
        Check(!AutoVisitHistory.CanContinue(person with {Characters=[home,third]},home,current,2),"wrong person");
        bool Recover(string expected,bool active=false,bool failed=true)=>
            AutoVisitHistory.CanReturnAfterFailedStart(person,home,current,2,expected,active,failed);
        Check(Recover(current.Id),"failed handoff can return from the confirmed owner");
        Check(!Recover(current.Id,active:true),"no recovery during an active trip");
        Check(!Recover(current.Id,failed:false),"no early return during startup");
        Check(!Recover(third.Id),"no recovery on an unexpected login");
        var order=AutoVisitHistory.OrderStops([home,third,current,third],current.Id,home.Id);
        Check(order.SequenceEqual([current,third,home]),"use current first and visit home last");
        Check(AutoVisitHistory.OrderStops([home,third],current.Id,home.Id).SequenceEqual([third,home]),
            "no intermediate login at home");
        Check(AutoVisitHistory.OrderStops([],current.Id,home.Id).Length==0,"empty returns normally");

        var visits=new AutoVisitHistory();
        var old=new VentureRetainer("r1","One",1,10,1,100);
        var later=old with {Id="r2",Return=130};
        var roster=new VentureRoster(100,20,100,[old,later]);
        bool Ready(long now)=>visits.CanVisit(current.Id,roster,now,_=>true);
        Check(Ready(100),"initial stop");
        visits.LeftBell(current.Id,100,false);
        Check(!Ready(100) && !Ready(129),"same completed timer never reopens the bell");
        Check(!visits.CanVisit(current.Id,null,130,_=>true),"missing snapshot");
        Check(!visits.CanVisit(current.Id,roster,130,r=>r.Id=="r1"),"disabled new order");
        Check(!visits.CanVisit(current.Id,roster with {Rows=[later with {Task=0}]},130,_=>true),"idle stale timer");
        Check(!visits.CanVisit(current.Id,roster with {Rows=[later with {Job=0}]},130,_=>true),"no job");
        Check(Ready(130),"another retainer became due while away");
        visits.LeftBell(current.Id,130,true);
        Check(Ready(131),"unfinished bell after fleet priority");
        visits.LeftBell(current.Id,132,false);
        Check(!Ready(132),"completed after fleet priority");
        Check(visits.CanVisit(third.Id,roster,132,_=>true),"other owner independent");
        Check(!VenturePolicy.Ready([100,130],110) && VenturePolicy.Ready([100,130],130),"away grouping preserved");

        var now=DateTimeOffset.FromUnixTimeSeconds(130);
        var tried=new HashSet<(string Fc,string Vessel,long Return)>{("one","A",100)};
        var returns=new (string Fc,string Vessel,long Return)[]{
            ("one","A",100),("two","A",100),("two","B",130),("three","C",131),("four","D",120)
        };
        var due=returns.Where(r=>SubmarineVoyagePolicy.WatchReturnDue(r.Return,now,
            r.Fc=="four"?now.AddMinutes(10):default)).ToArray();
        Check(AutoVisitHistory.NewCompanies(due,tried).SetEquals(["two"]),"new FC, same vessel name, retry and future held");
        Check(AutoVisitHistory.NewCompanies(due,tried).Count==0,"no repeat through stale fleet data");
        Check(AutoVisitHistory.NewCompanies([("one","A",140),("two","C",141)],tried).SetEquals(["one","two"]),
            "new return on prior vessel and different vessel on prior FC");
        Console.WriteLine($"Auto tour 1024 · {checks} checks passed");
    }
}
