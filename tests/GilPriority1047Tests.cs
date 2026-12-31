using System.Runtime.CompilerServices;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using B=EquinoxCompanion.SubmarineBuildSearch;
using F=EquinoxCompanion.SubmarineMilestones;
using P=EquinoxCompanion.SubmarineProgression;

internal static class GilPriority1047Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Gil priority · "+why);
            checks++;
        }

        // A faster hull shortens OJ and also unlocks a high-EXP destination.
        // This creates a real conflict between maximizing gil and gil × EXP.
        var levels=Enumerable.Range(0,146).Select(rank=>new B.Level(rank,80,100,100,0,0,0)).ToArray();
        var parts=new B.Part[41];
        foreach(ushort id in new ushort[]{1,2,3,4})parts[id]=new(id,1,5,0,0,0,0,0,1);
        parts[31]=new(31,50,20,100,80,0,0,0,6);
        var chart=new A.Chart(parts,[
            new(0,1,default,0,0,0,0),new(1,1,default,10,600,1,100),
            new(2,1,default,150,600,1,2000)],
            [new(new("OJ",1200,10000),[1],[0,0,0,0,0])]);
        A.Vessel Boat(int slot,ushort hull=3,int rank=100)=>new(slot,levels[rank],[hull,4,1,2]);
        static A.Stock Stock(int carried=0,int stored=0,int spares=1)
        {
            var bags=new int[41];
            var chest=new int[41];
            bags[3]=spares;bags[31]=carried;chest[31]=stored;
            return new(bags,chest,4,true);
        }
        var farmer=Boat(0);
        var partner=Boat(2);
        var loose=new A.Request(chart,farmer,partner,Stock(stored:1),true,false){
            GilPriority=3,GilPairs=[(0,2),(1,3)],Fleet=[farmer,Boat(1,31),partner,Boat(3)]};
        var balanced=A.Live(loose with{GilPriority=0}).Pick;
        Check(balanced!=null && balanced.Level.Parts[0]==31 && balanced.Gil.Parts[0]==3,
            "disabled retains the blended choice");
        var upgrade=A.Live(loose).Pick;
        Check(upgrade!=null && !upgrade.Linked && upgrade.Gil.Parts[0]==31 && upgrade.Level.Parts[0]==3 &&
            upgrade.Gil.Daily>upgrade.BeforeGil.Daily,"gil wins the contested hull");
        Check(A.Shopping([loose],1,loose.Items) is [31] && A.Shopping([loose],4,loose.Items).Length==0,
            "only collect the hull for the farmer");

        var donor=Boat(2,31);
        var swap=loose with{Level=donor,Home=1,Items=Stock(),Fleet=[farmer,Boat(1,31),donor,Boat(3)]};
        var wait=A.Live(swap).Pick;
        Check(wait is {Linked:true} && wait.Gil.Parts[0]==31 && wait.Level.Parts[0]==3 &&
            wait.Gil.Daily>wait.BeforeGil.Daily && wait.Level.Daily<wait.BeforeLevel.Daily,
            "wait for a profitable handoff even when it reduces the donor's EXP");
        Check(A.Live(swap with{Home=4}).Pick is {Linked:true},
            "leveler returning first keeps the same appointment");
        Check(A.Live(swap with{GilPriority=0}).Pick==null,"balanced mode keeps the donor's EXP");
        Check(A.Live(swap with{Items=Stock(spares:0)}).Pick==null,"no exchange without a temporary spare");
        Check(A.Live(swap with{Level=donor with{Fixed=true},Fleet=[farmer,Boat(1,31),donor with{Fixed=true},Boat(3)]}).Pick==null,
            "priority cannot override a fixed build");
        var duplicate=A.Live(swap with{Items=Stock(carried:1)}).Pick;
        Check(duplicate is {Linked:false} && duplicate.Gil.Parts[0]==31 && duplicate.Level.Parts[0]==31,
            "an identical loose hull avoids waiting");
        Check(A.Departure(swap with{Home=4},Stock(stored:1)).Pick==null,
            "a stored duplicate lets the leveler go without waiting for the farmer");
        var loan=Stock(spares:0) with{Spares=new int[41]};
        loan.Chest[3]=1;loan.Spares![3]=1;
        var empty=swap with{Items=Stock(spares:0)};
        Check(A.Departure(empty,loan).Pick is {Linked:true} &&
            A.Departure(empty with{Home=5},loan).Pick==null,
            "a saved loan can justify a wait but cannot authorize an actual swap");
        A.Vessel[] four=[farmer,Boat(1),partner,Boat(3)];
        var left=loose with{Fleet=four,Items=Stock(carried:1)};
        var right=left with{Gil=four[1],Level=four[3]};
        Check(A.Shopping([left,right],3,Stock(stored:2)) is [31,31] &&
            A.Shopping([right,left],3,Stock(stored:1)) is [31],
            "one survey collects both requested hulls without double-counting either allocation");
        Check(A.Departure(right,Stock(carried:1,stored:1)).Pick?.Gil.Parts[0]==31 &&
            A.Departure(right,Stock(carried:1)).Pick==null,
            "a hull still in the chest covers the other farmer before reserving a carried duplicate");
        Check(A.Departure(left with{Items=Stock()},Stock(stored:2)).Pick==null,
            "a survey cannot directly fit a chest part");
        var fitted=Boat(0,31);
        Check(A.Live(loose with{Gil=fitted,Items=Stock(),Fleet=[fitted,Boat(1,31),partner,Boat(3)]}).Pick==null,
            "do not slow a farmer to gain EXP");

        // Mixed ranks like Bayberry. The first return is a solo leveler,
        // outside the weekly exchange pair, with both farmers still at sea.
        var young=Boat(3,3,50);
        var early=new A.Request(chart,young,young,Stock(carried:1,stored:1),true,false){
            SoloOrder="Level up",Home=8,GilPriority=5,GilPairs=[(0,1),(2,2),(3,3)],Fleet=[farmer,Boat(1),partner,young]};
        Check(A.Live(early).Pick==null && A.Shopping([early],8,early.Items).Length==0,
            "reserve both farmers' hulls across bags and FC stock");
        Check(A.Live(early with{GilPriority=0}).Pick?.Level.Parts[0]==31,"unreserved baseline can fit the hull");
        var excess=early with{Items=Stock(stored:3)};
        Check(A.Live(excess).Pick?.Level.Parts[0]==31 && A.Shopping([excess],8,excess.Items) is [31],
            "a third copy is real surplus for EXP");
        Check(early.Items.Bags[31]==1 && early.Items.Chest[31]==1 && young.Parts[0]==3,
            "search and pickup planning leave the source snapshot intact");

        const long now=1_800_000_000;
        static F.Entry Entry(A.Vessel v,long back)=>new(
            new(v.Slot,(uint)(v.Slot+101),v.Rank.Rank,"Level up",true),v.Parts,back,[1],0,[]);
        F.Entry[] crew=[Entry(farmer,now),Entry(Boat(1,31),now+200),Entry(donor,now+1800),Entry(Boat(3),now+600)];
        var scenario=new F.Input(now,levels,Enumerable.Repeat(1000000L,146).ToArray(),chart,[1,2],0,
            P.TwoPlusTwo(now) with{FirstPair=3,OneUnlocker=false},[0],crew,Stock()){PrioritizeGil=true};
        F.Row[] Project(F.Input input)=>F.Project(input,schedule:new(now+2*P.Week,new long[4],_=>{}));
        var rows=Project(scenario);
        Check(rows[0].FirstWaitFor==2 && rows[0].FirstDeparture==now+1800 &&
            rows[0].FirstParts[0]==31 && rows[0].First?.Label=="OJ" && rows[2].FirstParts[0]==3,
            "forecast waits and predicts the same fitter and departing hull as live selection");
        Check(rows[1].FirstDeparture==now+200 && rows[1].FirstWaitFor<0,
            "the independent pair can launch while the first pair waits");
        Check(rows[2].Fits.Any(f=>f.Next && f.Gil && f.After[0]==31) &&
            rows[0].Fits.Any(f=>f.Next && !f.Gil && f.After[0]==3),
            "next week priority follows the new gil assignment");
        var free=Project(scenario with{Stock=Stock(stored:1)});
        Check(free[0].FirstDeparture==now && free[0].FirstWaitFor<0 && free[0].FirstParts[0]==31,
            "a spare farmer hull in the FC chest permits immediate launch");
        var prior=Project(scenario with{PrioritizeGil=false});
        Check(prior[0].FirstDeparture==now && prior[0].FirstParts[0]==3 && donor.Parts[0]==31,
            "the previous forecast is selectable and inputs are immutable");
        var mixed=Project(scenario with{
            Strategy=P.TwoPlusTwo(now) with{FirstPair=5},
            Crew=[Entry(farmer,now+1200),Entry(Boat(1),now+1800),Entry(partner,now+2400),Entry(young,now)],
            Stock=early.Items});
        Check(mixed[3].FirstDeparture==now && mixed[3].FirstParts[0]==3 &&
            mixed[0].FirstParts[0]==31 && mixed[2].FirstParts[0]==31 && mixed[1].FirstParts[0]==3,
            "Bayberry order of returns leaves both modified hulls for the two scheduled farmers");

        // The Sneaky Haven. Use the recorded builds, post-return ranks and 14
        // chest parts. The OJ/JOZ slice keeps this independent of later unlocks.
        var ranks=levels.ToArray();
        ranks[90]=new(90,80,40,60,55,70,50);
        ranks[92]=new(92,80,43,64,57,70,52);
        ranks[96]=new(96,80,46,72,61,82,55);
        ranks[97]=new(97,80,46,74,61,84,55);
        var gear=new B.Part[41];
        foreach(var part in new B.Part[]{
            new(1,1,5,10,-20,50,40,15,1),new(3,1,5,20,40,-10,30,20,1),
            new(4,1,5,60,30,-30,20,15,1),new(5,15,9,20,-15,60,20,10,2),
            new(6,15,9,25,30,25,5,30,2),new(8,15,9,30,40,15,0,25,2),
            new(15,35,14,25,40,40,-10,25,4),new(21,50,20,15,-15,55,50,25,6),
            new(24,50,20,70,35,-25,25,25,6),new(25,50,20,25,-10,65,25,20,6),
            new(26,50,20,30,35,30,10,40,6),new(31,50,20,40,20,-10,55,30,6),
            new(32,50,20,5,60,20,20,20,6),new(34,50,20,35,-10,60,20,55,6),
            new(39,50,20,30,-15,10,80,10,6)})gear[part.Id]=part;
        var map=new A.Chart(gear,[
            new(0,1,new(483,927,0),0,0,0,0),new(10,1,new(900,600,600),12,480,20,146210),
            new(15,1,new(630,490,500),14,660,30,231750),new(26,1,new(430,100,1000),17,1020,50,440990)],[
            new(P.Routes.Single(x=>x.Route=="OJ"),[15,10],[80,115,120,160,90]),
            new(P.Routes.Single(x=>x.Route=="JOZ"),[10,15,26],[135,140,150,195,110])]);
        F.Entry Member(int slot,int rank,long delay)=>new(
            new(slot,(uint)(51+slot),rank,"Level up",slot<2),slot<2?[39,32,21,26]:[3,8,1,6],
            now+delay,[],0,[]);
        int[] chest=new int[41];
        foreach(int id in new[]{31,24,25,34,15,4,5})chest[id]=2;
        var sneaky=scenario with{
            Strategy=P.TwoPlusTwo(now) with{FirstPair=12,OneUnlocker=false},Levels=ranks,
            Needed=Enumerable.Repeat(10000000L,146).ToArray(),Chart=map,Open=[10,15,26],
            Crew=[Member(0,92,52620),Member(1,90,21540),Member(2,97,0),Member(3,96,46740)],
            Stock=new(new int[41],chest,24,true)};
        var projected=F.Project(sneaky,schedule:new(now+86400,new long[4],_=>{}));
        Check(projected[2].FirstParts.SequenceEqual(P.GilKit()) && projected[3].FirstParts.SequenceEqual(P.GilKit()) &&
            projected[2].First?.Label=="JOZ" && projected[3].First?.Label=="JOZ",
            "Honesty and Truth can both use W+S+U+C+ on JOZ");
        Check(projected[2].FirstDeparture==now && projected[3].FirstDeparture==now+46740 && chest.Sum()==14,
            "separate chest kits avoid an unnecessary wait and preserve the source snapshot");
        Console.WriteLine($"Gil priority 1047 · {checks} checks passed");
    }
}
