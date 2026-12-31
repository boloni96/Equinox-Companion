using System.Runtime.CompilerServices;
using EquinoxCompanion;
using D=EquinoxCompanion.SubmarineDelivery;
using F=EquinoxCompanion.SubmarineMilestones;

internal static class SubmarinePreview1043Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason){
            if(!ok)throw new InvalidOperationException("Forecast operator · "+reason);
            checks++;
        }
        static D.Contact Member(string id,string person,string fc="9",string content="1")=>
            new(new SharedCharacter(id,id,"World","","","MAIN",[],AccountId:"main",
                GameAccountKey:person,ContentId:content,FcId:fc),person+"/main",person){PersonId=person};
        var master=Member("master","partner");
        var viewer=Member("viewer","self","1","2");
        var operatorA=Member("first","self","9","3");
        var operatorB=Member("second","self","9","4");
        D.Contact[] options=[master,operatorA,operatorB];
        D.Contact? Pick(string? tour=null,string? saved=null,string? selected=null)=>
            F.ForecastOperator("9",options,viewer,tour,saved,selected);
        Check(Pick()==operatorA,"prefer same person's operator to another person's master");
        Check(Pick(saved:master.Id)==operatorA,"match delivery preference across people");
        Check(Pick(saved:operatorB.Id)==operatorB,"prefer saved delivery assignment on this person's accounts");
        Check(Pick(saved:"former")==operatorA,"ignore a stale recipient");
        Check(Pick(tour:operatorB.Id,saved:operatorA.Id)==operatorB,"use tour operator");
        Check(F.ForecastOperator("9",options,operatorA,operatorB.Id,master.Id,null)==operatorA,
            "current operator has priority in automatic mode");
        Check(Pick(operatorA.Id,operatorB.Id,master.Id)==master,"manual forecast overrides auto");
        Check(Pick(selected:"unknown")==operatorA,"removed manual operator falls back to automatic");
        Check(F.ForecastOperator("9",[viewer,Member("empty","self","9","0")],viewer,null,null,viewer.Id)==null,
            "do not use a different FC or unidentified operator");
        Check(F.ForecastOperator("9",[master],viewer,null,null,null)==master,"only available operator");
        const string kept="Keep equipped · no safe gain of at least 1% across the pair.";
        Check(F.ForecastNote(kept,false).Contains("uncertain"),"missing stock is inconclusive");
        Check(F.ForecastNote(kept,true)=="No swap projected","known stock keeps the gain threshold");
        Check(F.ForecastNote("No qualifying gil build",false)=="Check parts or route","preserve route failures");
        Console.WriteLine($"Submarine preview 1043 · {checks} checks passed");
    }
}
