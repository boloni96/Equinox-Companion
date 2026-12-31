using System.Runtime.CompilerServices;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using B=EquinoxCompanion.SubmarineBuildSearch;
using F=EquinoxCompanion.SubmarineMilestones;

internal static class RewardRates1053Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Saved reward rates · "+reason);
            checks++;
        }

        // Sirensong Sea A, B, G. Start with three kits, then add a fourth.
        // All legal combinations of the available parts are contenders.
        const uint pelagic=29590,basaltic=37083;
        ushort[] fitted=[23,20,37,34],fast=[31,32,21,34],high=[39,32,37,38],sprint=[35,24,25,34];
        var parts=new B.Part[41];
        parts[20]=new(20,45,17,35,-15,20,60,5,5);
        parts[21]=new(21,50,20,15,-15,55,50,25,6);
        parts[23]=new(23,50,20,25,45,-5,40,35,6);
        parts[24]=new(24,50,20,70,35,-25,25,25,6);
        parts[25]=new(25,50,20,25,-10,65,25,20,6);
        parts[31]=new(31,50,20,40,20,-10,55,30,6);
        parts[32]=new(32,50,20,5,60,20,20,20,6);
        parts[34]=new(34,50,20,35,-10,60,20,55,6);
        parts[35]=new(35,50,20,30,40,40,-5,30,6);
        parts[37]=new(37,50,20,-10,40,45,30,40,6);
        parts[38]=new(38,50,20,-5,30,60,20,60,6);
        parts[39]=new(39,50,20,30,-15,10,80,10,6);
        var chart=new A.Chart(parts,[
            new(73,4,new(177,927,0),0,0,0,0),
            new(74,4,new(201,748,200),37,1180,90,1751567),
            new(75,4,new(427,704,700),37,1180,90,1751567),
            new(80,4,new(66,383,900),41,1250,95,2820919)],[]);
        int[] ab=[205,220,260,305,210],g=[210,225,265,310,215];
        A.LootStop[] Goals(bool first,bool last)=>[
            A.RewardGoals(74,ab,first ? [pelagic] : []),
            A.RewardGoals(75,ab,first ? [pelagic] : []),
            A.RewardGoals(80,g,last ? [basaltic] : [])];
        var both=Goals(true,true);
        var targets=new Dictionary<uint,uint>();
        Check(A.RewardItems([80,74,75],targets).Order().SequenceEqual(new[]{pelagic,basaltic}) &&
            A.RewardItems([74,75],targets).Length==0 && targets.Count==0,
            "only untagged ABG infers both clays, regardless of order");
        targets[pelagic]=74;
        Check(A.RewardItems([74,75,80],targets) is [pelagic] && targets.Count==1,
            "a saved Pelagic-only target overrides the default");
        double Units(A.RewardRate[] rates,uint id)=>rates.Single(r=>r.Item==id).PerDay;
        static bool Near(double actual,double expected)=>Math.Abs(actual-expected)<0.0001;

        // Pinned community sample. Only primary rolls are counted. Each
        // denominator is the population capable of that surveillance tier.
        const double extraA=1+7491d/9080,extraB=1+6164d/7501,extraG=1+6803d/8290;
        double midPelagic=6*(extraA*200/2040+extraB*94/1143);
        double highPelagic=6*(extraA*1442/13708+extraB*1021/10396);
        double midBasaltic=extraG*6*467/1996;
        double highBasaltic=extraG*(6*1747+9.5*2221)/9699;
        var mid=A.DailyRewards(both,218,267,217,86400);
        var top=A.DailyRewards(both,228,272,217,86400);
        Check(mid.Length==2 && Near(Units(mid,pelagic),midPelagic) &&
            Near(Units(mid,basaltic),midBasaltic),"combine A and B once, with T2-only samples");
        Check(top.Length==2 && Near(Units(top,pelagic),highPelagic) &&
            Near(Units(top,basaltic),highBasaltic),"sum both G reward pools for T3-capable boats");
        var noFavor=A.DailyRewards(both,225,265,214,86400);
        Check(Near(Units(noFavor,pelagic),highPelagic) && Near(Units(noFavor,basaltic),highBasaltic/extraG),
            "Favor applies independently to each sector");
        var poor=A.DailyRewards(both,225,264,215,86400);
        Check(Near(Units(poor,basaltic),extraG*(4*1747+7.5*2221)/9699),
            "below normal G retrieval, use the poor midpoint of each pool");
        Check(A.DailyRewards(both,225,265,215,0).Length==0,"no estimate without a duration");

        // A target with missing rates disables quantity scoring for the whole
        // voyage. Its eligibility must still count in the fallback comparison.
        A.LootStop[] incomplete=[both[0],both[1],new(g,[2])];
        Check(A.DailyRewards(incomplete,228,272,217,86400).Length==0,
            "do not publish partial daily quantities");
        foreach(var rank in new B.Level[]{new(128,80,83,113,93,122,87),new(129,80,83,114,93,124,88)})
        {
            var boat=new A.Vessel(0,rank,fitted);
            var stock=new A.Stock(new int[41],new int[41],8,true);
            foreach(var id in fast.Concat(high))stock.Chest[id]++;
            A.Request Job(A.LootStop[] goals)=>new(chart,boat,boat,stock,false,false){
                SoloOrder="Plan · ABG",Custom=goals};
            void Winner(A.LootStop[] goals,ushort[] expected,int seconds,string reason)
            {
                var job=Job(goals);
                var search=A.Find(job);
                var departure=A.SavedDeparture(job,[],1);
                Check(search.Level.Seconds==152584 && search.Pick is {Linked:false} pick &&
                    pick.Level.Parts.SequenceEqual(expected) && pick.Level.Seconds==seconds,reason);
                Check(departure.WaitSlot<0 && departure.Result.PartnerSlot<0 &&
                    departure.Result.Pick is {Linked:false} independent &&
                    independent.Level.Parts.SequenceEqual(expected) &&
                    independent.Moves.All(m=>m.Slot==0),"departure agrees without a donor · "+reason);
                Check(A.Shopping([job],1,stock).Order().SequenceEqual(expected.Except(fitted).Order()),
                    "take only the required chest parts · "+reason);
            }
            Winner(Goals(true,false),fast,146436,"faster W+W+S+C+ wins for Pelagic");
            Winner(Goals(false,true),high,221611,"slower Y+W+Y+Y+ returns more Basaltic per day");
            Winner(both,high,221611,"combined daily quantity outweighs faster Pelagic trips");
            Winner(incomplete,fast,146436,"incomplete data retains the eligibility and speed fallback");

            var forecast=A.LaunchRewards(chart,boat with{Parts=high},both,221611);
            Check(Near(Units(forecast,pelagic),highPelagic*86400/221611) &&
                Near(Units(forecast,basaltic),highBasaltic*86400/221611),
                "launch quantities reflect the selected fit and actual voyage duration");
            var noStock=Job(both) with{Items=new(new int[41],new int[41],8,true)};
            Check(A.Find(noStock).Pick==null && A.SavedDeparture(noStock,[],1).Result.Pick==null,
                "a high theoretical rate cannot create a missing kit");
            var exact=Job([A.RewardGoals(74,ab,[33848]),both[1],both[2]]);
            var selected=A.Find(exact).Pick;
            Check(selected!=null && rank.Surveillance+selected.Level.Parts.Sum(id=>parts[id].Surveillance)>=220,
                "the selected T3-only orchestrion roll must stay reachable");
            // S+W+S+C+ has 223 surveillance and poor retrieval. W+W+S+C+
            // harvests more clay but loses the selected A-only T3 reward.
            var protectedBoat=boat with{Parts=[23,32,21,34]};
            var spare=new A.Stock(new int[41],new int[41],8,true);
            spare.Bags[31]=1;
            var pinned=Job([A.RewardGoals(74,ab,[pelagic,33848]),both[1],both[2]]) with{
                Gil=protectedBoat,Level=protectedBoat,Items=spare};
            Check(A.Find(pinned).Pick==null && A.SavedDeparture(pinned,[],1).Result.Pick==null,
                "a higher combined quantity cannot erase an eligible explicit target");

            // C+S+U+C+ reaches T3 and Favor at all three stops. Its shorter
            // trips outweigh poor retrieval for Basaltic and the combined goal.
            foreach(var id in sprint.Except(fitted))stock.Chest[id]++;
            Winner(both,sprint,118821,"C+S+U+C+ wins both clays with the extra stock");
            Winner(Goals(false,true),sprint,118821,"C+S+U+C+ also wins Basaltic alone");
            Winner(Goals(true,false),fast,146436,"W+W+S+C+ still wins Pelagic alone");
            var expanded=A.LaunchRewards(chart,boat with{Parts=sprint},both,118821);
            Check(Near(Units(expanded,pelagic),1.078778) && Near(Units(expanded,basaltic),3.227477) &&
                Near(expanded.Sum(rate=>rate.PerDay),4.306255),"estimate both clays on the faster T3 build");
        }
        const long now=1_800_000_000;
        var levels=Enumerable.Range(0,146).Select(r=>new B.Level(r,80,83,113,93,122,87)).ToArray();
        var crew=Enumerable.Range(0,3).Select(i=>new F.Entry(new(i,(uint)i+1,128,"Plan · ABG",false),
            fitted.ToArray(),0,[],0,[74,75,80]){Loot=both}).ToArray();
        var supply=new A.Stock(new int[41],new int[41],8,true);
        foreach(var part in sprint.Except(fitted)){
            supply.Bags[part]=1;
            supply.Chest[part]=2;
        }
        var input=new F.Input(now,levels,Enumerable.Repeat(100_000_000L,146).ToArray(),
            chart,[74,75,80],0,null,null,crew,supply);
        var rows=F.Project(input,previewUntil:now+100);
        var totals=F.FleetRewards(rows);
        Check(rows.All(r=>r.FirstParts.SequenceEqual(sprint) && r.FirstRewards.Length==2) &&
            rows.Sum(r=>r.Fits.Sum(f=>f.Taken.Length))==6,"three clay refits use bags then six chest parts");
        Check(totals.Length==2 && Near(Units(totals,pelagic),3*1.078778) &&
            Near(Units(totals,basaltic),3*3.227477),"FC forecast sums each target across the three launches");
        Console.WriteLine($"PASS 1053 · {checks} saved reward rate checks");
    }
}
