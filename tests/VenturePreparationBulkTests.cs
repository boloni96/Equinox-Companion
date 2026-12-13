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
        Console.WriteLine("PASS preparation review isolation, legacy receipts, summaries and verified retry");
    }
}
