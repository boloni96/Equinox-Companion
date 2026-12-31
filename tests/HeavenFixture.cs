using System.Runtime.CompilerServices;
using EquinoxCompanion;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using B=EquinoxCompanion.SubmarineBuildSearch;
using P=EquinoxCompanion.SubmarineProgression;
using X=EquinoxCompanion.SubmarineExchange;

internal static class HeavenFixture
{
    // Dec 31, 16:49 UTC. BeginMixedKits projects both R69 levelers to R77.
    // This is a workshop estimate. It does not treat pending returns as loose stock.
    [ModuleInitializer] internal static void Run()
    {
        static void Check(bool ok,string message)
        {
            if(!ok)throw new InvalidOperationException("R77 mixed workshop · "+message);
        }
        // Game part rows, indexed by component ID. Index zero is unused.
        B.Part[] parts=[
            default,
            new(1,1,5,10,-20,50,40,15,1),
            new(2,1,5,20,20,20,20,20,1),
            new(3,1,5,20,40,-10,30,20,1),
            new(4,1,5,60,30,-30,20,15,1),
            new(5,15,9,20,-15,60,20,10,2),
            new(6,15,9,25,30,25,5,30,2),
            new(7,15,9,0,60,15,10,15,2),
            new(8,15,9,30,40,15,0,25,2),
            new(9,25,12,-15,20,25,60,15,3),
            new(10,25,12,20,45,0,25,40,3),
            new(11,25,12,35,15,-15,55,20,3),
            new(12,25,12,0,55,15,20,15,3),
            new(13,35,14,-10,30,65,10,0,4),
            new(14,35,14,35,-15,55,20,50,4),
            new(15,35,14,25,40,40,-10,25,4),
            new(16,35,14,35,25,10,25,25,4),
            new(17,45,17,-15,40,45,30,40,5),
            new(18,45,17,-5,30,55,20,60,5),
            new(19,45,17,30,-15,10,75,5,5),
            new(20,45,17,35,-15,20,60,5,5),
            new(21,50,20,15,-15,55,50,25,6),
            new(22,50,20,30,25,25,25,35,6),
            new(23,50,20,25,45,-5,40,35,6),
            new(24,50,20,70,35,-25,25,25,6),
            new(25,50,20,25,-10,65,25,20,6),
            new(26,50,20,30,35,30,10,40,6),
            new(27,50,20,5,65,20,15,25,6),
            new(28,50,20,35,45,20,5,35,6),
            new(29,50,20,-10,25,25,65,25,6),
            new(30,50,20,25,50,0,30,45,6),
            new(31,50,20,40,20,-10,55,30,6),
            new(32,50,20,5,60,20,20,20,6),
            new(33,50,20,-10,30,70,15,5,6),
            new(34,50,20,35,-10,60,20,55,6),
            new(35,50,20,30,40,40,-5,30,6),
            new(36,50,20,40,30,10,25,30,6),
            new(37,50,20,-10,40,45,30,40,6),
            new(38,50,20,-5,30,60,20,60,6),
            new(39,50,20,30,-15,10,80,10,6),
            new(40,50,20,35,-10,20,60,10,6),
        ];
        // Recorded sectors plus the map ports. Open discovery parents at R77
        // are 39, 40 and 45. Coldtoe Isle (45) has the highest base EXP.
        A.Site[] sites=[
            new(0,1,new(483,927,0),0,0,0,0),
            new(1,1,new(640,880,100),10,180,1,10610),
            new(2,1,new(570,750,300),10,180,1,10610),
            new(3,1,new(740,700,300),10,240,4,27840),
            new(4,1,new(400,850,500),10,240,4,27840),
            new(5,1,new(650,610,200),11,300,7,46660),
            new(6,1,new(850,850,600),11,300,7,46660),
            new(7,1,new(260,760,100),11,360,10,75920),
            new(8,1,new(120,840,100),12,420,14,102600),
            new(9,1,new(380,660,100),12,420,17,118350),
            new(10,1,new(900,600,600),12,480,20,146210),
            new(11,1,new(520,550,300),12,480,20,146210),
            new(12,1,new(260,570,600),13,540,24,174980),
            new(13,1,new(90,630,100),13,600,27,200430),
            new(14,1,new(800,550,400),13,600,27,200430),
            new(15,1,new(630,490,500),14,660,30,231750),
            new(16,1,new(290,365,100),14,660,30,231750),
            new(17,1,new(115,350,0),14,720,34,263530),
            new(18,1,new(150,540,600),15,780,37,292170),
            new(19,1,new(320,230,200),15,780,37,292170),
            new(20,1,new(130,180,100),15,840,40,338330),
            new(21,1,new(465,330,100),15,840,40,338330),
            new(22,1,new(555,225,600),16,900,44,374020),
            new(23,1,new(710,370,300),16,900,44,374020),
            new(24,1,new(900,355,800),16,960,47,406590),
            new(25,1,new(210,90,100),16,960,47,406590),
            new(26,1,new(430,100,1000),17,1020,50,440990),
            new(27,1,new(830,210,800),17,1020,50,440990),
            new(28,1,new(750,90,1000),17,1020,50,440990),
            new(29,1,new(895,100,1000),17,1020,50,440990),
            new(30,1,new(595,100,800),17,1020,50,440990),
            new(31,2,new(483,927,0),0,0,0,0),
            new(32,2,new(290,750,100),12,480,50,440990),
            new(33,2,new(150,840,100),12,480,50,440990),
            new(34,2,new(280,570,100),13,540,54,480270),
            new(35,2,new(430,660,300),13,540,54,480270),
            new(36,2,new(590,750,600),14,600,57,522300),
            new(37,2,new(180,440,300),14,600,57,522300),
            new(38,2,new(350,480,300),15,660,60,548410),
            new(39,2,new(340,330,600),15,660,60,548410,1),
            new(40,2,new(500,580,600),15,660,60,548410,1),
            new(41,2,new(460,420,600),15,660,60,548410),
            new(45,2,new(870,400,100),17,780,65,645590,1),
            new(48,2,new(761,885,600),20,800,66,661730),
            new(52,3,new(64,591,0),0,0,0,0),
            new(73,4,new(177,927,0),0,0,0,0),
            new(94,5,new(49,928,0),0,0,0,0),
            new(115,6,new(934,60,0),0,0,0,0),
            new(136,7,new(933,940,0),0,0,0,0),
        ];
        A.Route[] routes=[
            new(new("OJ",1161,147416),[15,10],[80,115,120,160,90]),
            new(new("MOJ",1392,145573),[13,15,10],[80,115,120,160,90]),
            new(new("JOZ",1543,158523),[10,15,26],[135,140,150,195,110]),
            new(new("MROJ",1641,159186),[13,18,15,10],[85,120,135,175,95]),
            new(new("MOJZ",1774,155631),[13,15,10,26],[135,140,150,195,110]),
            new(new("MROJZ",2023,165436),[13,18,15,10,26],[135,140,150,195,110]),
            new(new("JORZ",1816,166954),[10,15,18,26],[135,140,150,195,110]),
        ];
        A.Vessel[] fleet=[
            new(0,new(84,80,32,49,44,53,38),[7,8,5,6]),
            new(1,new(79,80,25,33,38,45,28),[3,8,5,6]),
            new(2,new(77,80,21,26,34,45,25),[15,4,1,2]),
            new(3,new(77,80,21,26,34,45,25),[3,4,1,2]),
        ];
        var pairs=X.Pairs(3).ToArray();
        // With one unlocker, the lower slot wins a tie on projected rank.
        var jobs=pairs.Select(p=>new A.Request(
            new(parts,p.Donor==2?sites:sites.Select(s=>s with{Goal=0}).ToArray(),routes),
            fleet[p.Receiver],fleet[p.Donor],new(new int[41],new int[41],0,false),true,p.Donor==2)
            {Fleet=fleet,GilPriority=3,GilPairs=pairs,ProtectStarterKits=true}).ToArray();
        var baseline=jobs.Select(A.Workshop).ToArray();
        Check(baseline[0].Leveler is {Parts:[15,4,5,10],Goal:45} fast &&
            Math.Round(fast.Daily)==1469175,"CSUW reaches Coldtoe Isle with five stops");
        Check(baseline[1].Leveler is {Parts:[15,4,5,6],Goal:0} exp &&
            Math.Round(exp.Daily)==1537531,"CSUU wins the unrestricted EXP comparison");

        // Two gil kits, one normal C hull in bags and a Shark hull in the chest.
        // The Shark bow and Unkiu hull are reserved spares. Farmers release two
        // normal Unkiu bows and two normal Unkiu bridges when their gil kits fit.
        var stock=new int[41];
        foreach(var id in P.GilKit())stock[id]=2;
        stock[15]=stock[3]=1;
        var covered=A.WorkshopFleet(jobs,stock);
        Check(covered[0].Leveler is {Parts:[15,4,5,6],Goal:45} owned &&
            Math.Round(owned.Daily)==1389851,"reuse a bridge without losing the unlock objective");
        Check(covered[1].Leveler is {Parts:[15,4,5,6],Goal:0},"the other leveler keeps its best build");

        WorkshopUpgradeSupply.Result Supply(int[] held,A.WorkshopPair[] selected)
        {
            var fits=jobs.SelectMany((q,i)=>new WorkshopFitSelection[]{
                new("Fixture","Gil",q.Gil.Slot,(uint)q.Gil.Slot+1,q.Gil.Parts,P.GilKit()),
                new("Fixture","EXP",q.Level.Slot,(uint)q.Level.Slot+1,q.Level.Parts,selected[i].Leveler!.Parts)}).ToArray();
            return WorkshopUpgradeSupply.Evaluate(fits,true,held,new int[41]);
        }
        Check(Supply(stock,covered) is {Covered:true,Needed.Length:9} && stock.Sum()==10,
            "fitted hull and both released bridges count once without mutating loose quantities");
        var shortGil=stock.ToArray();shortGil[31]--;
        Check(Supply(shortGil,A.WorkshopFleet(jobs,shortGil)).Missing.Contains((ushort)31),"a missing gil hull still needs a project");
        var shortHull=stock.ToArray();shortHull[15]--;
        Check(Supply(shortHull,A.WorkshopFleet(jobs,shortHull)).Missing.Contains((ushort)15),"a starter hull cannot hide a missing C hull");
        // If a spare Whale bridge is actually present, prefer the stronger option.
        stock[10]=1;
        var supplied=A.WorkshopFleet(jobs,stock);
        Check(supplied[0].Leveler is {Parts:[15,4,5,10],Goal:45} &&
            supplied[1].Leveler is {Parts:[15,4,5,6],Goal:0},"use the available Whale bridge once");
        Console.WriteLine("PASS · R77 mixed workshop · 8 checks");
    }
}
