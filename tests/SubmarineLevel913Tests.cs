using System.Runtime.CompilerServices;
using EquinoxCompanion;
using P=EquinoxCompanion.SubmarineProgression;
using X=EquinoxCompanion.SubmarineExchange;
using L=EquinoxCompanion.SubmarineLevelKits;

internal static class SubmarineLevel913Tests
{
    private static void Check(bool ok,string reason){if(!ok)throw new Exception("2+2 leveling · "+reason);}

    [ModuleInitializer]
    internal static void Run()
    {
        ushort[] kit=L.Balanced(),gil=P.GilKit(),old=[3,8,1,6];
        ushort[] starter=[3,4,1,6],reuse=L.ReuseBridge();
        Check(L.IsStarter(starter) && P.Code(reuse)=="CSUU" && L.Kept(starter,reuse)=="Keep stern, bridge" &&
            P.Upgrades(starter,reuse).SequenceEqual(new ushort[]{15,5}) &&
            X.RefitMoves(2,starter,reuse,_=>true).Select(x=>x.Part).SequenceEqual(new[]{0,2}) &&
            L.Kept(old,reuse)=="Keep bridge","SSSU needs hull and bow only, SUSU keeps only the bridge");
        Check(P.Code(kit)=="CSUW" && L.Normal(kit) && !L.Normal(gil) &&
            L.Decode(L.Encode(kit))!.SequenceEqual(kit) && L.Decode(L.Encode([])) is {Length:0} &&
            L.Decode("Preset · Level 15/4/25/10")==null && L.Decode("Preset · Level 15/5/4/10")==null &&
            L.Decode("Off")==null && L.Key("1")!=L.Key("2"),"normal parts only, isolated FC settings");
        long week=1800000000;
        var settings=P.TwoPlusTwo(week);
        P.Boat[] fleet=[new(0,1,90,P.Best,true),new(1,2,89,P.Best,true),
            new(2,3,95,"Level up + unlock",false),new(3,4,94,P.Best,false)];
        var pin=L.Anchor(settings,fleet,145,kit,i=>i<2?gil:kit,week);
        var initial=P.PlanFleet(fleet,pin,145,week);
        Check(initial.Active && initial.Farmers.SetEquals(new[]{0,1}) && L.Training(initial,fleet[2],145) &&
            L.Training(initial,fleet[3],145) && !L.Training(initial,fleet[0],145) &&
            !L.Training(initial,fleet[2] with{Rank=145},145),"only active and uncapped levelers");
        Check(!L.Training(P.PlanFleet(fleet,P.ThreePlusOne,145,week),fleet[3],145) &&
            !L.Training(P.PlanFleet(fleet,settings with{ShareParts=false},145,week),fleet[2],145) &&
            !L.Training(P.PlanFleet(fleet[..3],pin,145,week),fleet[2],145),"disabled, 3+1 and incomplete crews stay unchanged");
        X.Grade Grade(int slot,ushort[] parts)=>new(true,parts.SequenceEqual(gil),100);
        var swap=L.Exchange(2,0,kit,gil,Grade,kit).Single();
        Check(swap.Receiver.SequenceEqual(gil) && swap.Donor.SequenceEqual(kit) &&
            !L.Exchange(2,0,gil,kit,Grade,kit).Any(),"both complete kits follow their jobs exactly once");
        Check(X.Moves(swap,2,0,kit,gil,id=>0,(_,_)=>true).Length==0 &&
            X.Moves(swap,2,0,kit,gil,id=>kit.Contains(id)?1:0,(_,_)=>true).Length==8 &&
            X.WaitUntil(12,85,32,true)==85,"no spare means no exchange, wait only for a feasible swap");
        X.Grade Good(int slot,ushort[] parts)=>new(true,true,95);
        Check(L.Exchange(2,0,kit,gil,Good,[]).Length==1 && L.Exchange(2,0,kit,old,Good,[]).Length==0 &&
            L.Exchange(2,0,gil,gil,Good,kit).Length==0 && L.Exchange(2,0,kit,gil,(s,p)=>new(s!=0,true,95),kit).Length==0,
            "two OJ-capable kits still rotate, identical or illegal sets do not");
        fleet[2]=fleet[2] with{Fit=true};fleet[3]=fleet[3] with{Fit=true};
        Check(L.Anchor(settings,fleet,145,kit,i=>i<2?gil:kit,week).FirstPair==3 &&
            L.Anchor(settings,fleet,145,null,i=>gil,week)==settings,"original sharing unchanged when off");
        var rotated=P.PlanFleet(fleet,pin,145,week+P.Week);
        Check(rotated.Farmers.SetEquals(new[]{2,3}) && L.Training(rotated,fleet[0],145) &&
            P.PlanFleet(fleet,pin,145,week+2*P.Week).Farmers.SetEquals(initial.Farmers),"two weekly boundaries");
        L.Part[][] choices=[
            [new(3,1,5,5,5,1),new(15,35,14,15,5,3),new(11,25,12,25,0,2),new(31,50,20,55,60,6)],
            [new(4,1,5,20,10,1)],[new(5,15,9,10,15,1)],[new(10,25,12,5,10,1)]];
        var candidates=L.Candidates(94,80,50,10,choices,kit);
        Check(candidates.Length==2 && candidates[0].Speed==110 && candidates[1].Parts.SequenceEqual(kit) &&
            L.Candidates(15,80,50,10,choices,kit).Length==0 && L.Candidates(80,12,50,10,choices,kit).Length==0,
            "rank, capacity, modified component and dominated build rejection");
        var stops=new (uint Id,long XP,int Fuel)[]{(0,0,0),(10,1000,1),(12,10000,2)};
        var legs=new (int Seconds,int Range)[3,3];
        legs[0,1]=(3600,20);legs[0,2]=(7200,49);legs[1,2]=legs[2,1]=(1200,40);
        var best=L.Best(candidates.Select(c=>new L.Trial(c,stops,legs)));
        var ranked=L.Compare(candidates.Select(c=>new L.Trial(c,stops,legs)));
        Check(ranked.Length==2 && ranked[0].Build.Parts.SequenceEqual(kit) && ranked[0].Daily>ranked[1].Daily,
            "compare reachable builds by XP per day");
        Check(best!=null && best.Build.Parts.SequenceEqual(kit) && best.Route.SequenceEqual(new uint[]{12}) &&
            best.Seconds==50400 && best.XP==10000 && L.Best([])==null,"more range beats raw speed, 12 hours counted once");
    }
}
