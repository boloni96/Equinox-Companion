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

        int[] levels=new int[64];levels[5]=levels[23]=100;
        var owner=new SupplyOwner(1,9,0,10000,levels);
        Check(!VentureSupplyPolicy.HasStarterMix(owner) && VentureSupplyPolicy.RecommendStarter(owner,10,[])==0 &&
              VentureSupplyPolicy.RecommendStarter(owner,2,[5])==0,"Archer and Bard alone have no mix");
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
        Console.WriteLine("PASS bell messages, character scan results, Shaded Bower approach and single-class preparation");
    }
}
