using System.Runtime.CompilerServices;
using EquinoxCompanion;
using ActionType=EquinoxCompanion.Plugin.SupplyAction;

internal static class AutoVisit1031Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool value,string why)
        {
            if(!value)throw new InvalidOperationException("Shared visits · "+why);
            checks++;
        }
        foreach(bool? due in new bool?[]{true,null,false})
        {
            var priority=AutoVisitHistory.CanYieldToFleet(ActionType.Normal,false,false)?due:false;
            Check(VentureBellPolicy.NextCharacter(4,priority)==VentureContinuation.Continue,
                "new or pending submarine timers cannot split a venture round");
        }
        Check(!AutoVisitHistory.CanYieldToFleet(ActionType.Normal,false,true) &&
            !AutoVisitHistory.CanYieldToFleet(ActionType.Cleanup,false,false),"finish joint and cleanup visits");
        Check(AutoVisitHistory.CanYieldToFleet(ActionType.Prepare,false,false) &&
            AutoVisitHistory.CanYieldToFleet(ActionType.Scan,false,false) &&
            AutoVisitHistory.CanYieldToFleet(ActionType.GcRequests,false,false),"keep existing safe pauses for separate tasks");
        var home=new SharedCharacter("h","Home","World A","","","Main",[],ContentId:"1");
        var last=new SharedCharacter("a","Last","World B","","","Alt",[],ContentId:"2",FcId:"9");
        var next=last with {Id="b",Name="Next",ContentId="3",FcId="10"};
        var person=new SharedPerson("p","Owner",[home,last,next]);
        bool Transfer(bool returning=true,int left=0,string watcher="p",string expected="a",ulong owner=2)=>
            AutoVisitHistory.CanHandOffRound(person,home,last,owner,expected,watcher,returning,left);
        Check(!Transfer(returning:false),"a live visit keeps the login");
        Check(!Transfer(left:1),"do not abandon queued characters");
        Check(!Transfer(watcher:"") && !Transfer(watcher:"other"),"both watches must belong to this person");
        Check(!Transfer(expected:"b") && !Transfer(owner:3),"owner must still be on the last login");
        Check(!AutoVisitHistory.CanHandOffRound(person,home with {World="Old"},last,2,"a","p",true,0),
            "preserve the verified return character");
        Check(Transfer(),"a finished round frees the bell after the fleet takes over");
        Check(AutoVisitHistory.CanHandOffRound(person,home,last,2,"a","p",true,0,["b","a","h"]),
            "a full manual round also frees the bell with both watches enabled");
        Check(!AutoVisitHistory.CanHandOffRound(person,home,last,2,"a","p",true,0,["h","a"]),
            "a scoped manual selection cannot expand into a watched route");
        Check(AutoVisitHistory.CanShareBell(next,next,3),"use the operator already logged in");
        Check(!AutoVisitHistory.CanShareBell(next,last,2),"never start on a different operator");
        Check(!AutoVisitHistory.CanShareBell(next,next,0) && !AutoVisitHistory.CanShareBell(next,next,2),
            "wait for a confirmed content ID");
        Check(!AutoVisitHistory.CanShareBell(next,next with {FcId="9"},3) &&
            !AutoVisitHistory.CanShareBell(next,next with {FcMember=false},3),"membership changed");
        Check(!AutoVisitHistory.CanShareBell(next,next with {World="Other"},3),"world changed during sync");
        var visits=new AutoVisitHistory();
        var early=new VentureRetainer("1","Ready",1,10,1,95);
        var later=early with {Id="2",Return=110};
        var roster=new VentureRoster(100,20,100,[early,later]);
        visits.LeftBell(last.Id,100,false);
        Check(!visits.CanVisit(last.Id,roster,109,_=>true),"ignore stale timers after handoff");
        Check(visits.CanVisit(next.Id,roster,109,_=>true),"a different operator can visit immediately");
        Check(visits.CanVisit(last.Id,roster,110,_=>true),"a new return during a workshop visit is eligible");
        visits.LeftBell(last.Id,111,false);
        Check(!visits.CanVisit(last.Id,roster,112,_=>true),"no second login for that same return");
        Console.WriteLine($"Shared visits 1031 · {checks} checks passed");
    }
}
