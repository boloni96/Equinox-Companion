using System.Runtime.CompilerServices;
using EquinoxCompanion;
using A=EquinoxCompanion.SubmarineJobOptimizer;
using B=EquinoxCompanion.SubmarineBuildSearch;
using V=EquinoxCompanion.SubmarineVoyagePolicy;
using F=EquinoxCompanion.SubmarineMilestones;

internal static class FleetSector1100Tests
{
    [ModuleInitializer] internal static void Run()
    {
        static void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Fleet sector records · "+label);
        }
        static bool Has(SharedVoyage fleet,params int[] ids)=>
            (fleet.UnlockedSectors??[]).Order().SequenceEqual(ids.Order());

        const string fc="12345",other="12346";
        var at=DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var actor=new Actor("42","Test Pilot",1,1);
        var shark=new SubmarineDetails(0,"Submersible-1",74,at.ToUnixTimeSeconds()+3600,12,[3,4,1,2],[]);
        SyncEvent Local(int seconds,int[]? sectors,string company=fc)=>
            new($"{company}-{seconds}","submarines.observed",at.AddSeconds(seconds),actor,null,
                Voyage:new(company,[shark with{ReturnTime=shark.ReturnTime+seconds}],4,sectors));
        var paired=new SharedVoyage(fc,"Starlit Haven",at,[shark with{Rank=73}],2,[34,35,34,0]);
        var roster=new SharedRoster(1,at,[],[paired,paired with{FcId=other,UnlockedSectors=[9]}]);
        var partial=Local(1,[35,48,48,-1,256]);
        var empty=Local(2,[]);
        var latest=Local(3,null);

        Check(Has(SubmarineDisplayIndex.Build(null,[partial]).Direct[fc],35,48),
            "local history preserves its own unlocks and removes duplicate or invalid IDs");
        Check(Has(SubmarineDisplayIndex.Build(null,[latest]).Direct[fc]),"legacy record with no unlocks");
        Check(Has(SubmarineDisplayIndex.Build(roster,[]).Direct[fc],34,35),"paired record alone");
        var merged=SubmarineDisplayIndex.Build(roster,[partial,empty,latest,Local(4,[1,255,300],other)]);
        var fleet=merged.Direct[fc];
        Check(Has(fleet,34,35,48),"partial, empty and unknown reads retain earlier unlocks");
        Check(Has(merged.Direct[other],1,9,255),"identically named FCs keep separate unlocks and boundary IDs");
        Check(fleet.At==latest.At && fleet.Slots==4 && fleet.Submarines.Single().Rank==74 &&
            fleet.Submarines[0].ReturnTime==shark.ReturnTime+3,"latest local fleet and timer survive the merge");
        var reverse=SubmarineDisplayIndex.Build(roster,[latest,empty,partial]).Direct[fc];
        Check(Has(reverse,34,35,48) && reverse.At==latest.At,"out-of-order local records");
        var newest=paired with{At=at.AddSeconds(5)};
        var remote=SubmarineDisplayIndex.Build(roster with{Voyages=[newest]},[partial]).Direct[fc];
        Check(Has(remote,34,35,48) && remote.At==newest.At && remote.Slots==2 &&
            remote.Submarines.Single().Rank==73 && remote.Submarines[0].ReturnTime==shark.ReturnTime,
            "older local unlocks contribute without replacing a newer paired fleet");
        Check(paired.UnlockedSectors!.SequenceEqual(new[]{34,35,34,0}) &&
            partial.Voyage!.UnlockedSectors!.SequenceEqual(new[]{35,48,48,-1,256}),"inputs remain unchanged");

        // Sea of Ash C, D and Q. An R74 Shark has 93 range and only 56 surveillance.
        var parts=new B.Part[41];
        parts[1]=new(1,1,5,10,-20,50,40,15,1);
        parts[2]=new(2,1,5,20,20,20,20,20,1);
        parts[3]=new(3,1,5,20,40,-10,30,20,1);
        parts[4]=new(4,1,5,60,30,-30,20,15,1);
        var vessel=new A.Vessel(0,new(74,80,20,23,26,35,19),shark.Parts);
        A.Site[] sea=[
            new(31,2,new(483,927,0),0,0,0,0),
            new(34,2,new(280,570,100),13,540,54,480270),
            new(35,2,new(430,660,300),13,540,54,480270),
            new(48,2,new(761,885,600),20,800,66,661730)];
        A.Chart Chart(SharedVoyage known)=>new(parts,
            sea.Where(s=>s.XP==0 || known.UnlockedSectors?.Contains((int)s.Id)==true).ToArray(),[]);
        const string order="Plan · Pelagic/Black Clay";
        uint[] stops=[34,35,48];
        Check(A.EstimateTrip(Chart(paired),vessel,order,stops)==null,"missing Q prevents a launch estimate");
        var trip=A.EstimateTrip(Chart(fleet),vessel,order,stops);
        Check(trip is {Seconds:>0} && trip.Points.SequenceEqual(stops),"low surveillance still permits C-D-Q");
        var shortRange=vessel with{Rank=vessel.Rank with{Range=15}};
        Check(A.EstimateTrip(Chart(fleet),shortRange,order,stops)==null,"85 range cannot cover 86 distance");

        // Black Clay is T3 in Ash C and D, Pelagic Clay starts at T2 in Q.
        A.LootStop[] clay=[
            new([140,160,175,210,145],[3]),
            new([145,165,180,220,145],[3]),
            new([165,180,185,235,165],[2])];
        var chart=Chart(fleet);
        Check(A.TargetWarning(chart,vessel,clay).Contains("56/160"),"all selected clay pools are inaccessible");
        var enoughForC=vessel with{Rank=vessel.Rank with{Surveillance=130}};
        Check(A.TargetWarning(chart,enoughForC,clay)=="","one available target at exactly 160 surveillance");
        Check(A.TargetWarning(chart,vessel,[clay[0] with{Tiers=[]}])=="","no selected loot");
        Check(A.TargetWarning(chart,vessel,[clay[0],clay[1] with{Tiers=[0]}])=="","unknown loot tier");
        Check(A.TargetWarning(chart,vessel,[clay[0],clay[1] with{Tiers=[1]}])=="","tier one remains available");

        // P and R are in Ash. Sailing R can unlock A in Jade, which leads to both B and C.
        static (uint Map,int Rank) Info(uint id)=>id switch{
            47=>(2,65),49=>(2,67),53 or 54 or 55=>(3,70),
            56 or 57=>(3,72),58=>(3,73),148=>(7,145),_=>(0,0)};
        uint[] saved=[55,54];
        var open=new HashSet<byte>{47};
        var first=V.NextDiscovery(saved,74,open.Contains,Info,id=>id==47);
        Check(first is {Stop:47,Child:49,Target:55,NeedRank:67},"start with P to discover R for Jade C");
        Check(V.NextDiscovery(saved,74,open.Contains,Info,_=>true)==first,
            "a return without a new discovery retries P, even after a fresh planning pass");
        Check(V.NextDiscovery(saved,66,open.Contains,Info,_=>true) is {Stop:47,Child:49,Target:55,NeedRank:67},
            "level for the next child before discovery");
        Check(V.NextDiscovery(saved,74,open.Contains,Info,_=>false)==null,"parent is out of range");
        Check(V.NextDiscovery(saved,74,_=>false,Info,_=>true)==null,"no recorded reachable ancestor");
        Check(V.NextDiscovery([148],145,open.Contains,Info,_=>true)==null,"no known discovery relationship");
        foreach(uint[] bad in new uint[][]{[],[55,55],[55,49],[55,0],[55,256],[55,52],[53,54,55,56,57,58]})
            Check(V.NextDiscovery(bad,74,open.Contains,Info,_=>true)==null,"invalid plan "+string.Join(",",bad));
        Check(open.SetEquals([47]) && saved.SequenceEqual(new uint[]{55,54}),"no simulated unlocks or changes to saved order");
        open.Add(49);
        Check(V.NextDiscovery(saved,74,open.Contains,Info,_=>true) is {Stop:49,Child:53,Target:55,NeedRank:70},
            "R leads to the first sector in Jade");
        open.Add(53);
        Check(V.NextDiscovery(saved,74,open.Contains,Info,_=>true) is {Stop:53,Child:55,Target:55},
            "A leads to the first missing target C");
        open.Add(55);
        Check(V.NextDiscovery(saved,74,open.Contains,Info,_=>true) is {Stop:53,Child:54,Target:54},
            "C already unlocked, sail A for B");
        open.Remove(55);
        open.Add(54);
        Check(V.NextDiscovery(saved,74,open.Contains,Info,_=>true) is {Stop:53,Child:55,Target:55},
            "B already unlocked, sail A for C");
        open.Add(55);
        Check(V.NextDiscovery(saved,74,open.Contains,Info,_=>true)==null && saved.SequenceEqual(new uint[]{55,54}),
            "all stops open, resume the unchanged plan");
        var fullChart=chart with{Sites=[..sea,
            new(47,2,new(584,195,100),20,720,65,645590),
            new(49,2,new(818,145,400),21,840,67,678274),
            new(52,3,new(64,591,0),0,0,0,0),
            new(53,3,new(199,455,100),22,880,70,730428),
            new(54,3,new(246,703,1000),22,880,70,730428),
            new(55,3,new(261,289,400),22,880,70,730428)]};
        var levels=Enumerable.Range(0,146).Select(i=>vessel.Rank with{Rank=i}).ToArray();
        var costs=Enumerable.Repeat(4100000L,146).ToArray();
        F.Row Forecast(int rank,int[] known,uint[] points,A.LootStop[]? loot=null){
            var sub=new F.Entry(new(0,700,rank,order,false),[3,4,1,2],0,[],0,points){Loot=loot};
            var input=new F.Input(1_800_000_000L,levels,costs,fullChart,known,0,null,null,[sub],null);
            return F.Project(input,previewUntil:input.Now+86400*10)[0];
        }
        var start=Forecast(74,[47],saved);
        Check(start.First?.Discovery is {Stop:47,Child:49} && start.First.Points.SequenceEqual(new uint[]{47}) &&
            start.FirstXP==645590 && start.FirstRewards.Length==0 && start.MissingSectors.SequenceEqual(saved),
            "preview credits only the real first unlock trip");
        Check(start.Discoveries==4 && start.Other>0,"simulated discovery advances through both Jade branches and resumes");
        Check(Forecast(145,[47],saved).First?.Discovery is {Stop:47},"capped subs can still unlock a plan");
        Check(Forecast(66,[47],saved).First is {Goal:0,Discovery.NeedRank:67,Label:"Level up"},
            "level toward an inaccessible child using known sectors");
        Check(Forecast(74,[47,49,53,54],saved).First?.Discovery is {Stop:53,Child:55},"last missing sector");
        var resumed=Forecast(74,[47,49,53,54,55],saved);
        Check(resumed.First is {Discovery:null} && resumed.First.Points.SequenceEqual(saved) &&
            resumed.MissingSectors.Length==0 && resumed.FirstXP==1460856,"resume C+B only after both");
        var noParent=Forecast(74,[34],saved);
        Check(noParent.First==null && noParent.Problem.Length>0,"no evidence for the discovery chain");
        var blockedLoot=Forecast(74,[34,35,48],stops,clay);
        Check(blockedLoot.First is {Discovery:null} && blockedLoot.LootWarning.Contains("56/160"),
            "low surveillance is not a discovery problem");
        Console.WriteLine("PASS 1100 · FC unlock history, fleet timers, clay thresholds and saved plan discovery");
    }
}
