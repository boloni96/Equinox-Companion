using EquinoxCompanion;
using System.Numerics;

internal static class VentureBellPolicyTests
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Run()
    {
        static void Check(bool ok,string reason)
        {
            if(!ok)throw new Exception("Bell and preparation · "+reason);
        }

        Check(VentureBellPolicy.Notice("You have not yet hired\r\na retainer.")==VentureBellResult.NoneHired &&
              VentureBellPolicy.Notice("You have not yet received approval to hire retainers.")==VentureBellResult.HiringLocked &&
              VentureBellPolicy.Notice("Localized notice.", "Localized notice.")==VentureBellResult.NoneHired,
              "recognize confirmed bell messages separately");
        foreach(var unrelated in new[]{"Your retainer did not respond.", "You cannot summon that retainer unless you resume payment for their services.",
                "You have not yet hired a retainer. Proceed?", "Timeout during Walk", ""})
            Check(VentureBellPolicy.Notice(unrelated)==VentureBellResult.Unknown,"ignore unrelated events");
        Check(VentureBellPolicy.MatchesVisit(11,11,133,133,8,true,false) &&
             !VentureBellPolicy.MatchesVisit(11,12,133,133,8,true,false) &&
             !VentureBellPolicy.MatchesVisit(11,11,133,128,8,true,false) &&
             !VentureBellPolicy.MatchesVisit(11,11,133,133,0,true,false) &&
             !VentureBellPolicy.MatchesVisit(11,11,133,133,8,false,false) &&
             !VentureBellPolicy.MatchesVisit(11,11,133,133,8,true,true),"ignore stale messages and real rosters");
        Check(VentureBellPolicy.ScanSummary(11,9,45,0,0,2)=="Scan · 9/11 characters checked · 45 retainers · 2 skipped" &&
              VentureBellPolicy.ScanSummary(11,10,45,1,1,0).Contains("1 without retainers · 1 hiring locked · 0 skipped · 1 remaining"),
              "scan counts differ from dispatch counts");

        var bell=new Vector3(160.235f,15.671f,-136.37f);
        var first=new Vector3(102.187f,8.537f,-108.59f);
        foreach(var start in new[]{first,new Vector3(102.218f,8.548f,-108.482f)})
        {
            var via=VentureBellPolicy.Approach(133,start,bell);
            Check(via.Length>2 && via.Any(p=>p.X<145 && p.Z>-98) && via.Any(p=>p.X>150 && p.Z>-98 && p.Y>15),
                "approach the ramp before walking onto the platform");
            var here=start;
            foreach(var point in via)
            {
                Check(Vector3.Distance(here,point)<20,"bounded local approach");
                here=point;
            }
            Check(Vector3.Distance(here,bell)<25,"handoff near bell");
        }
        Check(VentureBellPolicy.Approach(133,new(158,15.7f,-70),bell).All(p=>p.Y>15) &&
              VentureBellPolicy.Approach(133,bell,bell).Length==0 &&
              VentureBellPolicy.Approach(133,first,new(160,15,-70)).Length==0 &&
              VentureBellPolicy.Approach(653,first,bell).Length==0 &&
              !VentureBellPolicy.Reached(bell,bell-Vector3.UnitY*2),"isolate the public bell and height");

        var west=new Vector3(155.35205f,15.699997f,-70.26782f);
        var east=new Vector3(170.30591f,15.7f,-73.16705f);
        var stalls=VentureBellPolicy.VendorApproach(133,first,1000215,west);
        Check(stalls.Length>8 && stalls.Take(8).SequenceEqual(VentureBellPolicy.Approach(133,first,bell).Take(8)) &&
            Vector3.Distance(stalls[^1],west)<3.2f,"reuse the successful climb from the shard and reach the public side");
        var previous=first;
        foreach(var point in stalls)
        {
            Check(Vector3.Distance(previous,point)<12,"local vendor legs");
            Check(!(point.Z is >-94 and <-83) || point.X>164,"bend around the market divider");
            previous=point;
        }
        var fromBell=VentureBellPolicy.VendorApproach(133,bell,1000217,east);
        Check(fromBell.Length>3 && fromBell.All(p=>p.Y>=15) && Vector3.Distance(fromBell[^1],east)<9,
            "approach the east stalls from the bell without going downhill");
        var back=VentureBellPolicy.Approach(133,stalls[^1],bell);
        Check(back.Take(stalls.Length-8).SequenceEqual(stalls.Skip(8).Reverse()) &&
            back[^1]==fromBell[0],"return along the open aisle to the bell");
        Check(VentureBellPolicy.VendorApproach(133,stalls[4],1000215,west).SequenceEqual(stalls.Skip(4)) &&
            VentureBellPolicy.Approach(133,stalls[4],bell).First()==stalls[4],"resume partway up the ramp");
        Check(VentureBellPolicy.VendorApproach(133,stalls[^1],1000215,west).Length==0 &&
            VentureBellPolicy.VendorApproach(133,first,999999,west).Length==0 &&
            VentureBellPolicy.VendorApproach(133,first,1000215,bell).Length==0 &&
            VentureBellPolicy.VendorApproach(133,new(160,5,-96),1000215,west).Length==0 &&
            VentureBellPolicy.VendorApproach(653,first,1000215,west).Length==0,
            "nearby vendors, unrelated targets, other floors and territories keep normal interaction checks");
        Console.WriteLine("PASS Old Gridania vendor ramp, aisle, mid-route recovery and return to the bell");

        int[] levels=new int[64];levels[5]=levels[23]=100;
        var owner=new SupplyOwner(1,9,0,10000,levels);
        Check(!VentureSupplyPolicy.HasStarterMix(owner) && VentureSupplyPolicy.RecommendStarter(owner,10,[])==5 &&
              VentureSupplyPolicy.RecommendStarter(owner,10,[23,5])==5 &&
              VentureSupplyPolicy.RecommendStarter(owner,10,[23,5,5])==0 &&
              VentureSupplyPolicy.RecommendStarter(owner,2,[])==5 &&
              VentureSupplyPolicy.RecommendStarter(owner,2,[5])==0,"Archer and Bard share one combat quota");
        var supplies=new VentureSupplies();
        var rows=Enumerable.Range(1,10).Select(i=>new VentureRetainer(i.ToString(),"Member",0,0,0,0)).ToArray();
        foreach(var row in rows)supplies.Prepare["a/"+row.Id]=5;
        supplies.Prepare["b/1"]=5;
        rows[0]=rows[0] with{Job=5};
        VentureSupplyPolicy.HoldRepeatedStarters(supplies,"a",owner,rows);
        Check(supplies.HeldStarters.Count==9 && supplies.Prepare.Count==2 && supplies.Prepare["a/1"]==5 &&
              supplies.Prepare["b/1"]==5,"hold only repeated unassigned drafts on that character");
        supplies.BellResults["other"]=VentureBellResult.HiringLocked;
        var copy=supplies.Copy();copy.BellResults.Clear();copy.HeldStarters.Clear();
        Check(supplies.BellResults.Count==1 && supplies.HeldStarters.Count==9,"settings snapshot");
        var drafts=VentureSupplyPolicy.SuggestStarters(supplies,"a",owner,rows).ToArray();
        Check(drafts.Length==2 && drafts.All(x=>x.Job==5) && supplies.Prepare.Count==2,
            "one actual archer leaves two suggestions even with old defaults on hold");
        foreach(var (key,job) in drafts)supplies.Prepare[key]=job;
        Check(!VentureSupplyPolicy.SuggestStarters(supplies,"a",owner,rows).Any(),"repeated recommendation cannot fill the remaining seven with combat");
        Check(VentureSupplyPolicy.SuggestStarters(new(),"b",owner,rows[1..3]).Count()==1 &&
            VentureSupplyPolicy.SuggestStarters(new(),"c",owner,rows[1..4]).Count()==1 &&
            VentureSupplyPolicy.SuggestStarters(new(),"d",owner,rows[1..5]).Count()==2,"size the roster before skipping locked roles");
        levels[17]=10;
        Check(VentureSupplyPolicy.RecommendStarter(owner,2,[5])==17,"botanist can take the gathering slot on a pair");
        levels[17]=0;
        levels[16]=80;
        var chosen=new List<int>();
        for(int i=0;i<10;i++)
        {
            int next=VentureSupplyPolicy.RecommendStarter(owner,10,chosen);
            if(next==0)break;
            chosen.Add(next);
        }
        Check(chosen.Count(x=>x==5)==3 && chosen.Count(x=>x==16)==3 && chosen.Count==6,
            "no filling spare slots with the main class");
        levels[17]=90;levels[18]=75;
        Check(VentureSupplyPolicy.RecommendStarter(owner,10,[23,16])==17,"existing combat and mining count");
        var later=VentureSupplyPolicy.SuggestStarters(supplies,"a",owner,rows).ToArray();
        Check(later.Length==7 && later.Count(x=>x.Job==16)==3 && later.Count(x=>x.Job==17)==3 && later.Count(x=>x.Job==18)==1,
            "unlocking later fills only the seven missing gathering roles");
        Check(!VentureSupplyPolicy.SuggestStarters(new(),"e",owner with{Levels=new int[64]},rows).Any(),"unknown levels leave slots empty");
        Console.WriteLine("PASS starter quotas, existing choices, held defaults and later gathering unlocks");
        var pairs=new VentureSupplies();
        var pairRows=rows[1..3];
        var rosters=new Dictionary<string,VentureRoster>();
        foreach(string id in new[]{"one","two","three","four"})
        {
            pairs.Owners[id]=owner;
            rosters[id]=new(0,0,0,pairRows);
        }
        Dictionary<string,int> Balance(IEnumerable<string> ids)=>VentureSupplyPolicy.PairGatherers(pairs,ids,id=>rosters[id]);
        var jobs=Balance(rosters.Keys);
        var reverse=Balance(rosters.Keys.Reverse());
        Check(jobs.Values.Count(j=>j==16)==2 && jobs.Values.Count(j=>j==17)==2 &&
            jobs.All(pair=>reverse[pair.Key]==pair.Value),"pairs stay balanced in either display order");
        foreach(var (id,gatherer) in jobs)
            Check(VentureSupplyPolicy.SuggestStarters(pairs,id,owner,pairRows,gatherer).Select(x=>x.Job).SequenceEqual([5,gatherer]),
                "one combat, one planned gatherer");
        rosters["one"]=new(0,0,0,[pairRows[0] with{Job=16},pairRows[1]]);
        pairs.Prepare["two/"+pairRows[1].Id]=16;
        var minerLevels=(int[])levels.Clone();minerLevels[17]=0;
        pairs.Owners["three"]=owner with{Levels=minerLevels};
        jobs=Balance(rosters.Keys);
        Check(jobs.Count==2 && jobs["three"]==16 && jobs["four"]==17,"existing, pending and forced choices count before flexible pairs");
        Check(VentureSupplyPolicy.RecommendStarter(owner,2,[17],16)==5 &&
            VentureSupplyPolicy.RecommendStarter(owner with{Levels=[..minerLevels.Select((v,i)=>i==16?v:0)]},2,[17])==0,
            "preserve the combat slot when a gathering job already exists");
        Console.WriteLine("PASS two-retainer Miner and Botanist balancing, unlocks and manual choices");
        Console.WriteLine("PASS bell messages, character scan results, Shaded Bower approach and single-class preparation");
    }
}
