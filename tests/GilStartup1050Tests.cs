using System.Runtime.CompilerServices;
using P=EquinoxCompanion.SubmarineProgression;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using B=EquinoxCompanion.SubmarineBuildSearch;
using F=EquinoxCompanion.SubmarineMilestones;

internal static class GilStartup1050Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Gil startup · "+why);
            checks++;
        }

        // Four mixed ranks, the EXP boat comes home first. One complete kit
        // in bags, one split between bags and a young boat. Synthetic stats
        // isolate contention for the stern and bow from changing sector data.
        const long now=1_800_000_000;
        var kit=P.GilKit();
        var parts=new B.Part[41];
        for(ushort i=1;i<=40;i++){
            bool premium=kit.Contains(i);
            parts[i]=new(i,i<=20?1:50,5,premium?15:0,0,0,premium?25:0,0,1);
        }
        var levels=Enumerable.Range(0,146).Select(i=>new B.Level(i,80,100,100,0,0,0)).ToArray();
        var chart=new A.Chart(parts,[new(0,1,default,0,0,0,0),new(1,1,default,10,600,1,100)],
            [new(new("OJ",1200,10000),[1],[0,0,0,100,0])]);
        static F.Entry Member(int slot,int rank,ushort[] fitted,long at)=>new(
            new(slot,(uint)(slot+1),rank,"Level up + unlock",false),fitted,at,[],0,[]);
        F.Entry[] entries=[Member(0,82,[7,8,5,6],now+3000),Member(1,78,[3,8,5,6],now+2000),
            Member(2,62,[3,4,1,6],now),Member(3,62,[15,24,25,2],now+4000)];
        var boats=entries.Select(e=>e.Boat).ToArray();
        var fleet=entries.Select(e=>new A.Vessel(e.Boat.Slot,levels[e.Boat.Rank],e.Parts)).ToArray();
        var choice=P.TwoPlusTwo(now) with{FirstPair=3};
        P.Shift Shift(bool priority)=>P.FittingShift(boats,choice,145,now,priority,
            i=>entries[i].Parts,i=>entries[i].Return)!;
        Check(!P.PlanFleet(boats,choice,145,now).Active,"targets are not launch permission");
        Check(Shift(false).Mask==0 && Shift(false).Pairs.All(p=>p.Receiver==p.Donor),"balanced mode unchanged");
        var shift=Shift(true);
        Check(shift.Mask==3 && shift.Pairs.Contains((1,2)) && shift.Pairs.Contains((0,3)),
            "the earlier farmer gets the loose kit, the other can borrow the split kit");
        Check(P.StartingFarmers(boats,choice,now+P.Week)==3,"no gil work for R62 next week");
        Check(P.StartingFarmers(boats,choice with{ShareParts=false},now)==0 &&
              P.StartingFarmers([boats[0],boats[1],boats[2],boats[3] with{Mode="Off"}],choice,now)==0 &&
              P.StartingFarmers([boats[0],boats[1] with{Rank=76},boats[2],boats[3]],choice,now)==0 &&
              P.StartingFarmers([boats[0],boats[1],boats[2],boats[2]],choice,now)==0,
            "disabled, incomplete and ineligible shifts cannot lend");
        var bags=new int[41];
        foreach(var id in new[]{31,31,34,34,24,25,15,1,2})bags[id]++;
        var chest=new int[41];
        foreach(int id in new[]{7,8,3,4,1})chest[id]++;
        var supply=new A.Stock(bags,chest,15,true);
        A.Request Request(int g,int l,int home)=>new(chart,fleet[g],fleet[l],supply,true,true){
            Home=home,GilPriority=shift.Mask,GilPairs=shift.Pairs,Fleet=fleet};
        var early=Request(1,2,4);
        var earlyResult=A.Live(early);
        Check(earlyResult.Pick is {Linked:false} earlyFit && earlyFit.Gil.Parts.SequenceEqual(kit) &&
              !earlyFit.Level.Parts.Any(kit.Contains),"EXP cannot take the reserved kit");
        Check(A.Shopping([early],4,supply).Length==0,"no speculative pickup by the leveler");
        Check(A.Departure(early with{Items=supply with{Chest=new int[41]}},supply).Pick==null,
            "no independent EXP gain from the protected copies");
        var borrow=Request(0,3,1);
        Check(A.Live(borrow).Pick is {Linked:true} transfer && transfer.Gil.Parts.SequenceEqual(kit),
            "a younger lender may supply a legal gil build");
        Check(A.Live(borrow with{Level=fleet[3] with{Fixed=true}}).Pick==null,
            "a fixed leveling set cannot be dismantled");
        var data=new F.Input(now,levels,Enumerable.Repeat(1000000L,146).ToArray(),chart,[1],0,
            choice,[0],entries,supply){PrioritizeGil=true};
        F.Row[] Forecast(F.Input snapshot)=>F.Project(snapshot,schedule:new(now+10000,new long[4],_=>{}));
        var rows=Forecast(data);
        Check(rows[2].FirstDeparture==now && !rows[2].FirstParts.Any(kit.Contains),
            "EXP can leave immediately without spending either kit");
        Check(rows[1].FirstDeparture==now+2000 && rows[1].First?.Label=="OJ" && rows[1].FirstParts.SequenceEqual(kit),
            "first complete kit launches for gil");
        Check(rows[0].FirstWaitFor==3 && rows[0].FirstDeparture==now+4000 && rows[0].First?.Label=="OJ" &&
              rows[0].FirstParts.SequenceEqual(kit) && !rows[3].FirstParts.Any(kit.Contains),
            "remaining farmer waits for the lender and fits before launch");
        Check(bags.Sum()==9 && chest.Sum()==5 && entries[3].Parts[1]==24,"projection never consumes observed stock");
        var two=bags.ToArray();two[24]++;two[25]++;
        var independent=Forecast(data with{Stock=supply with{Bags=two}});
        Check(independent[0].FirstWaitFor<0 && independent[0].FirstDeparture==now+3000 &&
              independent[0].First?.Label=="OJ","a real second loose kit eliminates the wait");
        var missing=Forecast(data with{Stock=new(new int[41],new int[41],15,true)});
        Check(missing.All(row=>row.FirstWaitFor<0 && row.First!=null && P.Leveling(row.First.Label)),
            "unavailable kits leave all saved voyages working");
        var young=fleet.Select(v=>v with{Rank=levels[62]}).ToArray();
        var solo=early with{Gil=young[2],Level=young[2],Fleet=young,GilPriority=0,
            SoloOrder="Level up",ProtectStarterKits=true};
        Check(A.Live(solo).Pick==null && A.Shopping([solo],4,supply).Length==0,
            "protect two kits even before rank 77");
        var extra=bags.ToArray();extra[31]++;
        Check(A.Live(solo with{Items=supply with{Bags=extra}}).Pick?.Level.Parts[0]==31,
            "a third hull is usable by EXP");
        Console.WriteLine($"Gil startup 1050 · {checks} checks passed");
    }
}
