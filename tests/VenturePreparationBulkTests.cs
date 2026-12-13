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
    }
}
