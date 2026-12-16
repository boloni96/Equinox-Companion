using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class GuildDialogueTests
{
    [ModuleInitializer]
    internal static void Run()
    {
        const uint receptionist=1000859, intro=1134, join=1107;
        bool Page(uint evt=0,uint source=0,bool target=true,bool named=true,bool speaker=true,
            bool line=false,bool blocked=false,double age=1)=>
            IndependentDialoguePolicy.GuildPage(join,intro,join,receptionist,evt,source,target,named,speaker,line,blocked,age);
        if(!Page() || !Page(65536+intro,receptionist) || !Page(65536+join,receptionist,target:false) ||
            !Page(named:false,speaker:false,line:true) || Page(named:false) || Page(speaker:false,line:true) ||
            Page(blocked:true) || Page(target:false) || Page(source:1000294) || Page(65536+193,receptionist) ||
            Page(age:.3) || Page(age:63) ||
            IndependentDialoguePolicy.GuildPage(1432,intro,join,receptionist,0,0,true,true,true,true,false,1))
            throw new Exception("Only a recent interaction with the expected guild speaker or matching localized text can advance.");
        if(IndependentDialoguePolicy.OwnedScene(join,65536+intro,receptionist,receptionist,false,true))
            throw new Exception("The previous guild quest cannot authorize choices or cutscene skipping.");
        Console.WriteLine("PASS guild dialogue · same receptionist, no event, localized page, blockers and unrelated quest");
    }
}
