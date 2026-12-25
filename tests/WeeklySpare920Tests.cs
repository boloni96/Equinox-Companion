using System.Runtime.CompilerServices;
using EquinoxCompanion;
using K=EquinoxCompanion.SubmarineKits;
using L=EquinoxCompanion.SubmarineLevelKits;
using P=EquinoxCompanion.SubmarineProgression;
using W=EquinoxCompanion.WeeklySparePlan;

internal static class WeeklySpare920Tests
{
    private static void Check(bool ok,string detail)
    {
        if(!ok)throw new InvalidOperationException("Weekly spare review · "+detail);
    }

    [ModuleInitializer] internal static void Run()
    {
        // Three equipped farmers can rotate jobs even with a low fourth boat.
        // A single eligible pair can now share while the fourth levels.
        int[] ranks=[128,127,128,41];
        var fleet=ranks.Select((rank,i)=>new P.Boat(i,(uint)(i+1),rank,"Level up",i!=3)).ToArray();
        ushort[][] parts=[[23,24,37,34],[23,24,37,34],[23,24,37,34],[3,4,1,2]];
        var weekly=P.TwoPlusTwo(100);
        var current=P.PlanFleet(fleet,weekly,145,100);
        W.Preview? Preview(P.Boat[] ships,P.Rotation plan,bool pending=false)=>
            W.AtStart(ships,plan,145,pending,L.ByJob(),parts,_=>false,100);
        var later=Preview(fleet,current)!;
        Check(current.Active && current.Ready==3 && current.Settings.FirstPair==0 &&
            W.Hold(fleet,current,145,false)=="" && current.Work is {Single:true} shift &&
            !shift.InPair(3),"the active pair omits the R41 boat");
        Check(later.Waiting=="#4 R41" && later.Ships.Select(b=>b.Rank).SequenceEqual(new[]{128,127,128,77}) &&
            later.Plan.Settings.FirstPair==3 && later.Plan.Ready==3 && W.Hold(later.Ships,later.Plan,145,false)=="",
            "project both shifts with the same builds and higher ranks intact");
        Check(fleet[3].Rank==41 && !fleet[3].Fit && current.Settings==weekly && parts[3] is [3,4,1,2],
            "projection leaves the fleet and choices unchanged");
        Check(Preview(later.Ships,later.Plan)==null && Preview(fleet,current,true)==null &&
            Preview(fleet,current with{Settings=weekly with{ShareParts=false}})==null &&
            Preview(fleet,current with{Settings=P.ThreePlusOne})==null,"forecast scope");
        foreach(var invalid in new[]{fleet[3] with{Rank=0},fleet[3] with{Rank=145},fleet[3] with{Registration=0},
            fleet[3] with{Mode="Off"},fleet[3] with{Slot=2}})
            Check(Preview([..fleet[..3],invalid],current)==null,"cannot simulate missing data or disabled vessels");
        var locked=fleet.Select(b=>b with{Fit=false}).ToArray();
        var incomplete=Preview(locked,P.PlanFleet(locked,weekly,145,100))!;
        Check(!incomplete.Plan.Active && W.Hold(incomplete.Ships,incomplete.Plan,145,false).Length>0,
            "no invented gil-ready builds or unlocks");

        var now=DateTimeOffset.UtcNow;
        var pages=new W.Pages();
        var map=new Dictionary<uint,ushort>{{K.Hull,3},{K.Stern,4}};
        pages.Observe("fc:a:20002",now.AddDays(-10),[K.Hull],[new(K.Hull,1,false,"Hull")]);
        pages.Observe("fc:a:20004",now.AddDays(-7),[K.Stern],[new(K.Stern,1,false,"Stern")]);
        var all=pages.Read("a",true,20,map,now);
        var recent=pages.Read("a",true,20,map,now,true);
        Check(all.Count==2 && all.OldTabs==4 && all.Offers[3]==1 && recent.Offers[3]==0 &&
            recent.Offers[4]==1 && recent.OldTabs==4,"ignore only stale accessible tabs");
        Check(pages.Read("a",true,16,map,now,true).OldTabs==0 &&
            !W.Fresh(null,now) && !W.Fresh(now.AddHours(1),now),"no guesses about unreadable or future pages");

        Dictionary<string,string> chosen=new(){{"hidden","v1"},{"a","v1"}};
        W.Candidate[] shown=[new("a","v1",true),new("b","v2",false)];
        Check(W.Unchecked([],chosen).Length==0 && W.Unchecked(shown,chosen) is [{Fc:"b",Verified:false}],
            "shown estimates can be explicitly selected alongside checked shortages");
        foreach(var c in W.Unchecked(shown,chosen))chosen[c.Fc]=c.Stamp;
        Check(chosen.Count==3 && chosen["hidden"]=="v1" && W.Unchecked(shown,chosen).Length==0,
            "already selected is distinct from no selectable rows and hidden selection survives");
        Check(W.Unchecked([new("a","updated",true)],chosen).Length==1,"a changed forecast must be reviewed");
        Console.WriteLine("PASS weekly spare selection, R77 forecast isolation and stale chest tab controls");
    }
}
