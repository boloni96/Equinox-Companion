using System.Text.Json;
using EquinoxCompanion;

internal static class QuestLibraryTests
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Run()
    {
        static void Check(bool ok,string name){if(!ok)throw new Exception("Quest library · "+name);}
        const string arr="2.x - A Realm Reborn";
        var miner=QuestLibraryEntry.Create(new(192,"So You Want to Be a Miner",arr+"/Class Quests/MIN"));
        var botanist=QuestLibraryEntry.Create(new(3,"Way of the Botanist",arr+"/Class Quests/BTN"));
        var archer=QuestLibraryEntry.Create(new(21,"Way of the Archer",arr+"/Class Quests/BRD"));
        var story=QuestLibraryEntry.Create(new(109,"Close to Home (Arcanist)",arr+"/MSQ-1/Limsa"));
        Check(miner.Matches("192",QuestLibraryEntry.Guilds,"Miner (MIN)",arr) &&
            !botanist.Matches("",QuestLibraryEntry.Classes,miner.Job,arr) &&
            botanist.Matches("botanist",QuestLibraryEntry.Guilds,"",arr),"filter starters by job, expansion and ID");
        Check(archer.Matches("ARC",QuestLibraryEntry.Classes,"","") && archer.Matches("bard","","","") &&
            !archer.Matches("","","","3.x - Heavensward"),"class aliases and expansion");
        Check(story.Matches("arcanist","Main scenario","","") && !story.Matches("",QuestLibraryEntry.Classes,"",""),
            "a job in a title does not make a story quest a job quest");
        Check(QuestLibraryEntry.ProgressMatches("Incomplete","Accepted") &&
            QuestLibraryEntry.ProgressMatches("Incomplete","Not started") &&
            !QuestLibraryEntry.ProgressMatches("Incomplete",null) &&
            !QuestLibraryEntry.ProgressMatches("Incomplete","Completed") &&
            !QuestLibraryEntry.ProgressMatches("Accepted","Not started"),"unknown progress is never treated as incomplete");
        var later=QuestLibraryEntry.Create(new(100,"Further Studies",arr+"/Class Quests/BTN"));
        Check(!later.GuildStart && later.Matches("",QuestLibraryEntry.Classes,botanist.Job,arr),"class chain stays available after the unlock");
        using var document=JsonDocument.Parse("""
        {"QuestSequence":[
            {"Sequence":0,"Steps":[{"InteractionType":"None","TerritoryId":131},
                {"InteractionType":"AcceptQuest","TerritoryId":131,"Position":{"X":3.55,"Y":7.59,"Z":153.21}}]},
            {"Sequence":1,"Steps":[{"Disabled":true,"TerritoryId":5,"Position":{"X":1,"Y":2,"Z":3}},
                {"TerritoryId":0,"Position":{"X":1,"Y":2,"Z":3}},
                {"TerritoryId":12,"Position":{"X":1,"Y":2}},
                {"TerritoryId":13,"Position":{"X":11,"Y":22,"Z":33}},
                {"TerritoryId":14,"Position":{"X":44,"Y":55,"Z":66}}]},
            {"Sequence":255,"Steps":[{"TerritoryId":133,"InteractionType":"CompleteQuest","Position":{"X":4,"Y":5,"Z":-6}}]}]}
        """);
        var route=document.RootElement;
        var start=QuestPoint.Read(route,0,0,_=>false);
        Check(start is [{Index:1,Territory:131,Action:"AcceptQuest"}] && start[0].Position.Z==153.21f,
            "a travel-only shortcut must not hide the guild NPC");
        Check(start[0].MapX==3550 && start[0].MapY==153210 && QuestPoint.Read(route,255,0,_=>false)[0].MapY==-6000,
            "map links preserve fractional X and signed Z, ignoring elevation");
        Check(QuestPoint.Read(route,1,0,_=>false).Length==2 &&
            QuestPoint.Read(route,1,4,_=>false) is [{Index:4,Territory:14}] &&
            QuestPoint.Read(route,1,0,s=>s.GetProperty("TerritoryId").GetInt32()==13) is [{Territory:14}],
            "skip disabled, incomplete and finished points and respect a valid checkpoint");
        Check(QuestPoint.Read(route,2,0,_=>false).Length==0 && QuestPoint.Read(route,1,5,_=>false).Length==0 &&
            QuestPoint.Read(route,255,0,_=>false) is [{Territory:133,Position.Z:-6}],
            "do not mark the start when an accepted step has no destination");
        using var ambiguous=JsonDocument.Parse("""{"QuestSequence":[{"Sequence":0,"Steps":[]},{"Sequence":0,"Steps":[]}]}""");
        Check(QuestPoint.Read(ambiguous.RootElement,0,0,_=>false).Length==0,"do not pick an ambiguous sequence");
        Console.WriteLine("PASS quest library job aliases, guild starts, progress, map steps and navigation destinations");
    }
}
