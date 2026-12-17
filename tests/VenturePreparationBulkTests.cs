using EquinoxCompanion;

internal static class VenturePreparationBulkTests
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Run()
    {
        static void Check(bool condition,string message)
        {
            if(!condition)throw new Exception("Bulk preparation · "+message);
        }
        var characters=Enumerable.Range(1,13).Select(n=>new SharedCharacter(n.ToString(),"C"+n,
            "World","DC","Region",n<=10?"MAIN":"ALT",[])).ToArray();
        var person=new SharedPerson("one","Owner",characters);
        var partner=characters[0] with{Id="partner"};
        SharedCharacter[] visible=[..characters.Take(12),characters[0],partner];
        var members=characters.Take(11).Select(c=>c.Id).ToHashSet();
        members.Add("13");
        members.Add(partner.Id);
        SharedCharacter[] Group(PreparationScope scope)=>PreparationEdit.Targets(person,visible,members,scope);
        Check(Group(PreparationScope.Selected).SequenceEqual(characters.Take(11)),"11 checked and visible, across accounts");
        Check(Group(PreparationScope.Visible).SequenceEqual(characters.Take(12)),"filters, duplicate rows and partner isolation");
        Check(Group(PreparationScope.All).SequenceEqual(characters),"explicit all includes hidden characters of this person only");
        members.Clear();
        Check(Group(PreparationScope.Selected).Length==0,"no fallback to all on empty selection");
        var rules=new VentureGearRules(true,true,6200,1400,true);
        Check(new PreparationEdit().Apply(rules)==rules,"no change preserves custom settings");
        var changes=new PreparationEdit(Withdraw:false,Keep:0);
        Check(changes.Apply(rules)==rules with{Withdraw=false,Keep=0},"disable and explicit zero preserve other fields");
        Check(new PreparationEdit(Auto:true).Apply(new())==new VentureGearRules(Auto:true),"unscanned characters need no roster or gil permission");
        Check(new PreparationEdit(Daily:0).Apply(rules).Daily==0 && !new PreparationEdit(Daily:-1).Valid &&
            !new PreparationEdit(Keep:1000000000).Valid,"invalid input cannot silently remove a limit");
        Check(new PreparationEdit(Include:true,Recommend:true).Apply(rules)==rules,"retainer changes leave purchases alone");
        Console.WriteLine("PASS bulk Preparation scopes, hidden characters, partner isolation, limits and individual overrides");

        var supplies=new VentureSupplies();
        var route=characters.Take(11).ToArray();
        var ninth=route[8];
        supplies.Review.Add(ninth.Id); // A legacy receipt with no action details.
        var (ready,held)=supplies.SplitPreparation(route);
        Check(held.SequenceEqual(new[]{ninth}) && ready.SequenceEqual(route.Where(c=>c!=ninth)) &&
            ready[^1]==route[^1],"a legacy review on the ninth character leaves both later characters eligible");
        Check(supplies.SplitPreparation(held).Ready.Length==0,"no travel when only held characters selected");
        Check(supplies.SplitPreparation([partner]).Ready.Length==1,"same displayed name on a different character");
        var summary=VentureSupplyPolicy.PreparationSummary(11,10,1,0,0,2,[ninth.Name]);
        Check(summary.Contains("10/11") && summary.Contains("1 without retainers") &&
            summary.Contains("1 awaiting review · "+ninth.Name) && summary.Contains("2 retainers skipped") &&
            !summary.Contains("remaining"),"separate characters, legacy holds, no retainers and individual skips");
        Check(VentureSupplyPolicy.PreparationSummary(11,7,0,0,1,0,[ninth.Name]).Contains("2 remaining"),
            "an interrupted batch still reports unvisited characters");
        supplies.BeginReview(route[0].Id,"Buy 1 item");
        bool refused=false;
        try{supplies.BeginReview(route[0].Id,"Second action");}
        catch(InvalidOperationException){refused=true;}
        Check(refused && supplies.ReviewDetails[route[0].Id]=="Buy 1 item","unverified transactions cannot be overwritten");
        var snapshot=supplies.Copy();
        supplies.EndReview(route[0].Id);
        Check(!supplies.ReviewDetails.ContainsKey(route[0].Id) && supplies.SplitPreparation(route).Held.Single()==ninth,
            "confirmation releases only the verified character");
        Check(snapshot.Review.Count==2 && snapshot.ReviewDetails[route[0].Id]=="Buy 1 item" &&
            !snapshot.ReviewDetails.ContainsKey(ninth.Id),"review details persist separately from legacy holds");
        supplies.EndReview(ninth.Id);
        Check(supplies.SplitPreparation(route).Ready.SequenceEqual(route),"manual verification restores eligibility");
        var starterState=new VentureSupplies();
        var botanist=new VentureRetainer("12","Example-two",17,1,0,0);
        starterState.Prepare["cid/12"]=17;
        starterState.BeginReview("cid","Equip Weathered Hatchet on Example-two");
        bool MatchStarter(string owner="500",VentureRetainer? candidate=null)=>
            VentureStarterPolicy.Matches(starterState,"cid",owner,candidate??botanist,17,2545,"Weathered Hatchet");
        Check(MatchStarter() && !MatchStarter(candidate:botanist with{Name="Exampletwo"}) &&
            !MatchStarter(candidate:botanist with{Job=16}) && !MatchStarter(candidate:botanist with{Id="13"}),
            "recover a prior owned hatchet action by exact name, saved retainer and class");
        starterState.VendorReviews.Add("cid");
        Check(!MatchStarter(),"a purchase cannot be cleared by equipment");
        starterState.VendorReviews.Remove("cid");
        var hatchet=new VentureStarterMove("500","12",17,2545,3500,6,1,1,100);
        starterState.PendingStarters["cid"]=hatchet;
        Check(MatchStarter() && !MatchStarter("501") && !MatchStarter(candidate:botanist with{Id="13"}),
            "structured move is locked to one owner and retainer");
        StarterOutcome Read(uint hand=0,uint source=2545,int held=1,bool busy=false,bool eligible=true,
            bool reopened=true,long now=106,int attempts=1)=>VentureStarterPolicy.Observe(
            hatchet with{Attempts=attempts},hand,source,held,busy,eligible,reopened,now);
        Check(Read(reopened:false,now:101)==StarterOutcome.Wait && Read(busy:true)==StarterOutcome.Wait &&
            Read(reopened:false)==StarterOutcome.Reopen && Read()==StarterOutcome.Retry &&
            Read(eligible:false)==StarterOutcome.Hold && Read(attempts:2)==StarterOutcome.Hold &&
            Read(1601)==StarterOutcome.Hold && Read(2545,2545,1)==StarterOutcome.Hold &&
            Read(2545,0,1)==StarterOutcome.Hold && Read(0,0,0)==StarterOutcome.Hold &&
            Read(2545,0,0)==StarterOutcome.Verified && Read(2545,0,0,attempts:2)==StarterOutcome.Verified,
            "verify both slots and counts, retry once on an unchanged fresh menu, never overwrite an item");
        var starterCopy=starterState.Copy();
        starterState.EndReview("cid");
        Check(starterCopy.PendingStarters["cid"]==hatchet && starterState.PendingStarters.Count==0 && !MatchStarter(),
            "persist pending evidence independently and remove it with its own completed review");
        Console.WriteLine("PASS starter equipment verification, exact legacy match, protection, refresh and bounded retry");
        var resume=new VentureSupplies();
        var levels=new int[32];levels[16]=levels[17]=levels[18]=1;
        resume.Owners["c"]=new(1,8,0,0,levels);
        var fisher=new VentureRetainer("8","Example Fisher",18,1,0,0);
        var miner=new VentureRetainer("9","Example Miner",0,0,0,0);
        var plant=new VentureRetainer("10","Example Botanist",0,0,0,0);
        var spare=plant with{Id="11"};
        var rows=new[]{fisher,miner,plant,spare,plant with{Id="13"},plant with{Id="14",Task=1}};
        resume.Prepare["c/8"]=18;resume.Prepare["c/9"]=16;resume.Prepare["c/10"]=17;
        resume.Prepare["c/13"]=5;resume.Prepare["c/14"]=16;
        resume.BeginReview("c","Equip Weathered Fishing Rod on Example Fisher");
        var plan=VentureStarterPolicy.Review(resume,"c","42",rows,fisher);
        bool Next(VentureRetainer r,int job,bool verified=true,string owner="42",bool refresh=false)=>
            VentureStarterPolicy.MayContinue(resume,"c",owner,plan,r,job,verified,refresh);
        Check(plan.Key=="c/8" && plan.Job==18 && plan.Remaining.Select(x=>x.Key).SequenceEqual(new[]{"c/9","c/10"}) &&
            !Next(miner,16),"pending rod blocks all remaining work, preview includes only unlocked saved jobs");
        resume.EndReview("c");
        Check(!Next(miner,16,false) && Next(miner,16) && Next(plant,17) && !Next(fisher,18) &&
            !Next(plant,17,owner:"43") && !Next(miner with{Task=5},16) && !Next(miner with{Job=17},16) &&
            !Next(miner with{Job=16},16) && Next(miner with{Job=16},16,refresh:true),
            "after verification resume only those two idle rows on the same owner");
        resume.Prepare["c/11"]=16;resume.Prepare["c/9"]=17;resume.HeldStarters["c/10"]=17;
        Check(!Next(spare,16) && !Next(miner,16) && !Next(miner,17) && !Next(plant,17),
            "a new, edited or held choice cannot enter an approved recovery visit");
        Console.WriteLine("PASS verified Fisher starter continues only saved Miner and Botanist choices");
        var legacy=new VentureSupplies();
        var archer=new VentureRetainer("1","Example Archer",5,1,0,0);
        var existing=new VentureRetainer("2","Example Gatherer",16,1,0,0);
        levels[5]=10;
        legacy.Owners["old"]=new(1,8,0,0,levels);
        legacy.BeginReview("old","Equip Weathered Shortbow on Example Archer");
        bool LegacyMatch(VentureRetainer target)=>VentureStarterPolicy.Matches(legacy,"old","25",target,5,1889,"Weathered Shortbow");
        Check(LegacyMatch(archer) && !LegacyMatch(archer with{Task=5}) && !LegacyMatch(archer with{Level=2}) &&
            !LegacyMatch(archer with{Name="Example Archer II"}) && !LegacyMatch(archer with{Job=16}),
            "a completed starter choice can be absent, but only the original idle level-one class is eligible");
        var repairs=VentureStarterPolicy.Review(legacy,"old","25",[archer,existing,spare],archer,
            new Dictionary<string,int>{{"old/1",5},{"old/2",16}});
        Check(repairs.Job==5 && repairs.Remaining.Length==1 && repairs.Remaining[0].Key=="old/2" &&
            !VentureStarterPolicy.MayContinue(legacy,"old","25",repairs,existing,16,true,false,true),
            "unconfirmed prior move still blocks every later repair");
        legacy.EndReview("old");
        Check(VentureStarterPolicy.MayContinue(legacy,"old","25",repairs,existing,16,true,false,true) &&
            !VentureStarterPolicy.MayContinue(legacy,"old","25",repairs,existing with{Job=0},16,true,false,true) &&
            !VentureStarterPolicy.MayContinue(legacy,"old","25",repairs,existing with{Task=1},16,true,false,true),
            "repair a formerly verified starter without granting permission to change a class");
        Check(VentureStarterPolicy.Rebind(hatchet,true,0,1,1) &&
            !VentureStarterPolicy.Rebind(hatchet with{GearWindow=true},true,0,1,1) &&
            !VentureStarterPolicy.Rebind(hatchet,false,0,1,1) && !VentureStarterPolicy.Rebind(hatchet,true,0,1,0) &&
            !VentureStarterPolicy.Rebind(hatchet,true,0,2,2) && !VentureStarterPolicy.Rebind(hatchet,true,2545,1,1),
            "only one eligible legacy item can follow a rearranged Armoury Chest");
        Console.WriteLine("PASS legacy empty hands, previously verified classes and reordered Armoury Chest");
        Console.WriteLine("PASS preparation review isolation, legacy receipts, summaries and verified retry");
    }
}
