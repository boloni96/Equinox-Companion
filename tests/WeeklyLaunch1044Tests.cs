using System.Runtime.CompilerServices;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using B=EquinoxCompanion.SubmarineBuildSearch;
using F=EquinoxCompanion.SubmarineMilestones;
using P=EquinoxCompanion.SubmarineProgression;

internal static class WeeklyLaunch1044Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason){
            if(!ok)throw new InvalidOperationException("Weekly launch · "+reason);
            checks++;
        }

        // Four observed slots and builds. A simplified route isolates the
        // qualification change from live unlock and speed variations.
        const long now=1_800_000_000;
        var levels=Enumerable.Range(0,146).Select(r=>new B.Level(r,80,100,100,0,0,0)).ToArray();
        var parts=new B.Part[41];
        foreach(ushort id in new ushort[]{3,8,1,6,39,32,21,26,31})
            parts[id]=new(id,1,5,0,0,id is 31 or 39?60:0,0,0,1);
        var chart=new A.Chart(parts,[new(0,1,default,0,0,0,0),new(1,1,default,10,60,1,100)],
            [new(new("OJ",1200,10000),[1],[0,60,0,0,0])]);
        static F.Entry Boat(int slot,int rank,long back)=>new(
            new(slot,(uint)(100+slot),rank,"Level up",slot<2),
            slot<2?[39,32,21,26]:[3,8,1,6],back,[1],0,[]);
        F.Entry[] crew=[Boat(0,92,now+52620),Boat(1,90,now+21540),Boat(2,96,now-18000),Boat(3,96,now+46740)];
        var choice=P.TwoPlusTwo(now) with{FirstPair=12};
        var ships=crew.Select(e=>e.Boat).ToArray();
        var rotation=P.PlanFleet(ships,choice,145,now);
        Check(rotation.Farmers.SetEquals([0,1]),"before refitting only Hope and Trust qualify");
        Check(P.AfterSharing(ships,rotation).Farmers.SetEquals([2,3]),"Honesty and Truth are the weekly targets");
        Check(P.AfterSharing(ships,P.NextShift(ships,rotation,145,now)).Farmers.SetEquals([0,1]),"next week reversed");
        int[] chest=new int[41];chest[31]=2;
        var data=new F.Input(now,levels,Enumerable.Repeat(1000L,146).ToArray(),chart,[1],0,choice,[0],crew,
            new(new int[41],chest,2,true));
        var rows=F.Project(data);
        Check(rows[2].First?.Label=="OJ" && rows[2].FirstDeparture==now &&
            rows[2].FirstParts[0]==31,"returned farmer can leave with a chest hull before its partner");
        Check(rows[3].First?.Label=="OJ" && rows[3].FirstDeparture==crew[3].Return &&
            rows[3].FirstParts[0]==31,"second farmer uses the second copy");
        Check(rows[2].FirstWaitFor<0 && rows[2].Fits.First().Partner<0 && rows[2].Fits.First().Taken is [31],"independent chest fitting");
        Check(rows[0].First!=null && P.Leveling(rows[0].First!.Label),"previous farmer moves to EXP after refits");
        Check(rows[1].FirstDeparture==crew[1].Return && rows[1].First?.Label=="OJ",
            "an earlier return can still cover gil until the other kit qualifies");
        Check(chest[31]==2 && crew[2].Parts[0]==3,"snapshot remains unchanged");
        var capped=F.Project(data with{Crew=[Boat(0,145,now+60),Boat(1,145,now+60),crew[2],crew[3]],Stock=null});
        Check(capped[0].First?.Label=="OJ" && capped[0].FirstDeparture==now+60 && capped[0].ToCap==now,
            "cap keeps a next departure without extending the rank timer");
        var empty=F.Project(data with{Stock=null});
        Check(empty[2].First!=null && P.Leveling(empty[2].First!.Label) && empty[2].FirstParts[0]==3,
            "no loose kit means no imaginary refit");
        // The report uses the Details simulation, bounded to two weekly shifts.
        // The export must retain the same launch and fit even if it skips the
        // long projection to rank cap. A normal cutoff must not flag an error.
        var bounded=F.Project(data,previewUntil:now+2*P.Week);
        Check(rows.Zip(bounded).All(pair=>
            pair.First.FirstDeparture==pair.Second.FirstDeparture &&
            pair.First.First?.Label==pair.Second.First?.Label &&
            pair.First.FirstParts.SequenceEqual(pair.Second.FirstParts) &&
            pair.First.FirstWaitFor==pair.Second.FirstWaitFor &&
            pair.First.Fits.Select(f=>(f.When,f.Partner,f.Next,P.Code(f.After))).SequenceEqual(
                pair.Second.Fits.Select(f=>(f.When,f.Partner,f.Next,P.Code(f.After))))),
            "bounded report matches the first launch, partner and both shifts in Details");
        Check(bounded.All(r=>r.Problem=="" && r.ToCap==null && r.Fits.All(f=>f.When<now+2*P.Week)),
            "report cutoff stops rank calculations without a launch error");
        var cutoff=F.Project(data,previewUntil:crew[1].Return);
        Check(cutoff[2].First!=null && cutoff[1].First==null && cutoff[1].Problem=="",
            "a return on the exclusive cutoff is outside this forecast");
        Console.WriteLine($"Weekly launch 1044 · {checks} checks passed");
    }
}
