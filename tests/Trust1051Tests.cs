using System.Runtime.CompilerServices;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using B=EquinoxCompanion.SubmarineBuildSearch;
using F=EquinoxCompanion.SubmarineMilestones;
using P=EquinoxCompanion.SubmarineProgression;
using S=EquinoxCompanion.SubmarineJobSpares;

internal static class Trust1051Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Weekly stock replay · "+reason);
            checks++;
        }

        // Only the parts, ranks, ports and competing sectors used by these two fleets.
        var parts=new B.Part[41];
        foreach(var p in new B.Part[]{
            new(1,1,5,10,-20,50,40,15,1),new(2,1,5,20,20,20,20,20,1),
            new(3,1,5,20,40,-10,30,20,1),new(4,1,5,60,30,-30,20,15,1),
            new(5,15,9,20,-15,60,20,10,2),new(6,15,9,25,30,25,5,30,2),
            new(7,15,9,0,60,15,10,15,2),new(8,15,9,30,40,15,0,25,2),
            new(15,35,14,25,40,40,-10,25,4),new(21,50,20,15,-15,55,50,25,6),
            new(24,50,20,70,35,-25,25,25,6),new(25,50,20,25,-10,65,25,20,6),
            new(26,50,20,30,35,30,10,40,6),new(31,50,20,40,20,-10,55,30,6),
            new(32,50,20,5,60,20,20,20,6),new(34,50,20,35,-10,60,20,55,6),
            new(39,50,20,30,-15,10,80,10,6)})parts[p.Id]=p;
        var ranks=new B.Level[146];
        var costs=new long[146];
        void Rank(int n,int xp,int speed,int range,int survey,int retrieval,int favor)
        {
            ranks[n]=new(n,80,speed,range,survey,retrieval,favor);
            costs[n]=xp;
        }
        Rank(62,759114,8,12,7,10,7);
        Rank(63,795877,8,12,8,11,9);
        Rank(64,2509232,10,14,8,12,9);
        Rank(78,1875089,23,29,36,45,27);
        Rank(79,5625266,25,33,38,45,28);
        Rank(82,2492899,32,40,42,50,34);
        Rank(83,2741330,32,44,43,53,35);
        Rank(90,4620540,40,60,55,70,50);
        Rank(92,5738860,43,64,57,70,52);
        Rank(96,8020557,46,72,61,82,55);
        Rank(97,8963972,46,74,61,84,55);
        A.Site[] sites=[
            new(0,1,new(483,927,0),0,0,0,0),
            new(10,1,new(900,600,600),12,480,20,146210),
            new(13,1,new(90,630,100),13,600,27,200430),
            new(15,1,new(630,490,500),14,660,30,231750),
            new(18,1,new(150,540,600),15,780,37,292170),
            new(26,1,new(430,100,1000),17,1020,50,440990),
            new(31,2,new(483,927,0),0,0,0,0),
            new(32,2,new(290,750,100),12,480,50,440990),
            new(34,2,new(280,570,100),13,540,54,480270),
            new(35,2,new(430,660,300),13,540,54,480270),
            new(37,2,new(180,440,300),14,600,57,522300),
            new(38,2,new(350,480,300),15,660,60,548410),
            new(48,2,new(761,885,600),20,800,66,661730),
            new(52,3,new(64,591,0),0,0,0,0),
            new(53,3,new(199,455,100),22,880,70,730428),
            new(65,3,new(659,637,300),30,980,80,935015),
            new(66,3,new(626,805,500),31,1000,81,958391),
            new(70,3,new(736,764,600),35,1140,88,1139230),
            new(72,3,new(832,888,1000),37,1180,90,1751567)];
        static A.Route Route(string code,int[] limits)=>new(
            P.Routes.Single(x=>x.Route==code),code.Select(c=>(uint)(c-'A'+1)).ToArray(),limits);
        int[] oj=[80,115,120,160,90],z=[135,140,150,195,110];
        var chart=new A.Chart(parts,sites,[
            Route("OJ",oj),Route("MOJ",oj),Route("JOZ",z),Route("MROJ",[85,120,135,175,95]),
            Route("MOJZ",z),Route("MROJZ",z),Route("JORZ",z)]);
        static int[] Count(params int[] ids)
        {
            var counts=new int[41];
            foreach(var id in ids)counts[id]++;
            return counts;
        }
        const long now=1_800_000_000;
        F.Entry Entry(int slot,int rank,ushort[] fitted,int delay,uint[] points,long xp,bool ready=false)=>
            new(new(slot,(uint)(slot+1),rank,"Level up",ready),fitted,now+delay,points,xp,[]);
        var kit=P.GilKit();
        F.Entry[] crew=[Entry(0,92,[39,32,21,26],31101,[15,10],706122,true),
            Entry(1,90,[39,32,21,26],0,[15,10],3540546,true),
            Entry(2,97,kit,92817,[10,15,26],2205083,true),
            Entry(3,96,[3,8,1,6],25226,[66,70,72],884834)];
        var fleet=crew.Select(e=>new A.Vessel(e.Boat.Slot,ranks[e.Boat.Rank],e.Parts)).ToArray();
        var choice=P.TwoPlusTwo(now) with{FirstPair=12};
        var shift=P.FittingShift(crew.Select(e=>e.Boat).ToArray(),choice,145,now,true,
            i=>crew[i].Parts,i=>crew[i].Return)!;
        Check(shift.Mask==12 && shift.Pairs.Contains((3,1)),"R90 levels while R96 is the scheduled farmer");
        var stock=new A.Stock(new int[41],Count(1,3,6,8,4,4,5,5,15,15,31,24,25,34),66,true)
            {LocalSpares=S.Flag(1)|S.Flag(3)|S.Flag(4)};
        var early=new A.Request(chart,fleet[3],fleet[1],stock,true,false)
            {Home=2,Fleet=fleet,GilPriority=shift.Mask,GilPairs=shift.Pairs,ProtectStarterKits=true};
        var result=A.Live(early);
        Check(result.Pick is {Linked:false} fit && fit.Gil.Parts.SequenceEqual(kit) &&
            fit.Gil.Route=="JOZ" && fit.Gil.Daily==139964,"reserve the complete R96 gil build");
        Check(result.Pick?.Level.Parts is [15,4,5,26] && result.Pick.Level.Route=="66,70,72" &&
            result.Pick.Level.Seconds==141564 && Math.Round(result.Pick.Level.Daily)==2349254 &&
            Math.Round(result.Level.Daily)==1651109,"R90 can use the duplicate stern and retain its modified bridge");
        Check(A.Shopping([early],2,stock) is [4,5,15],"collect only the three independent EXP upgrades");
        Check(A.EstimateTrip(chart,fleet[2],P.Best,[]) is {Label:"JOZ",Seconds:104856},
            "the other R97 farmer retains its best route");

        // The actual fitting uses the three items in bags. The other ordinary stern
        // is a verified spare in the chest, never a fourth item in those bags.
        var carried=stock with{Bags=Count(4,5,15),Chest=new int[41],ConfirmedSpareStock=Count(1,3,4)};
        var remaining=stock with{Bags=carried.Bags,Chest=Count(1,3,6,8,4,5,15,31,24,25,34)};
        var departure=A.Departure(early with{Items=carried},remaining);
        Check(departure.Pick is {Linked:false,Withdraw.Length:0} live &&
            live.Level.Parts is [15,4,5,26] && live.Moves.Length==3 && live.Moves.All(m=>m.Slot==1),
            "only the home boat can fit the three confirmed pickups");
        Check(A.Departure(early with{Items=carried with{ConfirmedSpareStock=null}},remaining).Pick==null,
            "a saved chest page cannot prove that a second spare remains");

        // Remove one ordinary stern. The old modified stern cannot replace a local swap spare.
        var single=stock with{Chest=stock.Chest.ToArray()};
        single.Chest[4]--;
        var scarce=early with{Items=single};
        Check(!A.Shopping([scarce],2,single).Contains((ushort)4),"never take the only protected ordinary stern");
        var solo=early with{Gil=fleet[1],SoloOrder="Level up"};
        var unrestricted=A.Live(solo with{GilPriority=0,ProtectStarterKits=false}).Pick;
        Check(unrestricted!=null && unrestricted.Level.Parts.Any(kit.Contains) && unrestricted.Level.Daily>2349255,
            "the EXP search would consume a farmer component without the reservation");
        Check(A.Live(solo).Pick?.Level.Parts is [15,4,5,26],"a solo EXP search also respects both gil assignments");

        var scenario=new F.Input(now,ranks,costs,chart,sites.Select(s=>(int)s.Id).ToArray(),0,choice,[0],crew,stock)
            {PrioritizeGil=true};
        var preview=F.Project(scenario,schedule:new(now+25227,new long[4],_=>{}));
        Check(preview[1].FirstDeparture==now && preview[1].FirstWaitFor<0 &&
            preview[1].FirstParts is [15,4,5,26] && preview[1].First?.Points is [66,70,72],
            "the forecast spends only the R90 upgrades at the first return");
        Check(preview[3].FirstDeparture==now+25226 && preview[3].FirstParts.SequenceEqual(kit) &&
            preview[3].First?.Label=="JOZ","the second return still has an entire gil kit");
        Check(stock.Chest.Sum()==14 && stock.Chest[4]==2 && stock.Bags.Sum()==0 &&
            crew[1].Parts is [39,32,21,26],"the forecast leaves the source snapshot untouched");

        // Mixed ranks. One kit is loose, the other needs a stern and bow from the last return.
        F.Entry[] mixed=[Entry(0,82,[7,8,5,6],48623,[32,34,37,38,35],1788889),
            Entry(1,78,[3,8,5,6],40351,[32,34,37,38,35],1138499),
            Entry(2,62,[3,4,1,6],0,[32,34,38,37],85923),
            Entry(3,62,[15,24,25,2],77028,[32,34,38,37],558599)];
        var split=new A.Stock(Count(1,2,15,24,25,31,31,34,34),Count(7,8,3,4,1),18,true)
            {Spares=Count(7,8,3,4,1)};
        var start=scenario with{Crew=mixed,Stock=split,Strategy=choice with{FirstPair=3},
            Open=sites.Where(s=>s.Map<=2).Select(s=>(int)s.Id).ToArray()};
        var forecast=F.Project(start,schedule:new(now+77029,new long[4],_=>{}));
        Check(forecast[2].FirstDeparture==now && !forecast[2].FirstParts.Any(kit.Contains),
            "the early R62 return leaves both starter kits untouched");
        Check(forecast[1].FirstDeparture==now+40351 && forecast[1].FirstParts.SequenceEqual(kit) &&
            forecast[1].First is {Label:"OJ",Seconds:79886},"the first farmer uses its new R79 stats");
        Check(forecast[0].FirstWaitFor==3 && forecast[0].FirstDeparture==now+77028 &&
            forecast[0].FirstParts.SequenceEqual(kit) && forecast[0].First is {Label:"OJ",Seconds:78614} &&
            !forecast[3].FirstParts.Any(kit.Contains),"the R83 farmer takes both modified parts only after the lender returns");
        Console.WriteLine($"Weekly stock replay 1051 · {checks} checks passed");
    }
}
