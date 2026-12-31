using EquinoxCompanion;
using System.Runtime.CompilerServices;
internal static class RetainerMenuTests
{
    [ModuleInitializer] internal static void Run(){
        void Check(string name,bool ok){if(!ok)throw new Exception(name);Console.WriteLine("PASS retainer menu "+name);}
        Check("trailing punctuation",RetainerMenuPolicy.Matches("Entrust or withdraw items", "Entrust or withdraw items."));
        Check("spacing",RetainerMenuPolicy.Matches(" Entrust  or withdraw items. ","Entrust or withdraw items."));
        Check("gil is not items",!RetainerMenuPolicy.Matches("Entrust or withdraw gil.","Entrust or withdraw items."));
        Check("no substring action",!RetainerMenuPolicy.Matches("Withdraw and sell","Withdraw"));
        Check("empty labels rejected",!RetainerMenuPolicy.Matches("",""));
        Check("localized exact",RetainerMenuPolicy.Matches("アイテムを預ける。","アイテムを預ける"));
        Check("observed inventory counter",RetainerMenuPolicy.Matches("Entrust or withdraw items. (Slots filled: 175)","Entrust or withdraw items."));
        Check("observed gil counter and icon",RetainerMenuPolicy.Matches("Entrust or withdraw gil. (Gil entrusted: 12,981\uE049)","Entrust or withdraw gil."));
        Check("localized counter",RetainerMenuPolicy.Matches("アイテムを預ける。（使用数：175）","アイテムを預ける。"));
        Check("counter template",RetainerMenuPolicy.Matches("Entrust or withdraw items. (Slots filled: 175)","Entrust or withdraw items. (Slots filled: )"));
        Check("different action with counter",!RetainerMenuPolicy.Matches("Entrust or withdraw gil. (Gil entrusted: 500)","Entrust or withdraw items."));
        Check("action suffix rejected",!RetainerMenuPolicy.Matches("Withdraw and sell (Quantity: 5)","Withdraw"));
        Check("unterminated counter rejected",!RetainerMenuPolicy.Matches("Withdraw (Quantity: 5","Withdraw"));
        Check("text after counter rejected",!RetainerMenuPolicy.Matches("Withdraw (Quantity: 5) and sell","Withdraw"));
        Check("both observed entries confirm menu",RetainerMenuPolicy.SelectedMenu(1,1,1,true,["Entrust or withdraw items. (Slots filled: 175)","Entrust or withdraw gil. (Gil entrusted: 12,981\uE049)"],"Entrust or withdraw items.","Entrust or withdraw gil."));
        var menu=new[]{"Entrust or withdraw items.","Entrust or withdraw gil.","Quit."};
        Check("menu proves identity before inventory exists",RetainerMenuPolicy.SelectedMenu(1,1,1,true,menu,menu[0],menu[1]));
        Check("stale selected retainer rejected",!RetainerMenuPolicy.SelectedMenu(2,1,1,true,menu,menu[0],menu[1]));
        Check("different active retainer rejected",!RetainerMenuPolicy.SelectedMenu(1,1,2,true,menu,menu[0],menu[1]));
        Check("unrelated menu rejected",!RetainerMenuPolicy.SelectedMenu(1,1,1,true,["Travel","Quit"],menu[0],menu[1]));
        Check("outside bell rejected",!RetainerMenuPolicy.SelectedMenu(1,1,1,false,menu,menu[0],menu[1]));
        const string reminder="Your retainer is qualified to be trained in more advanced traditions. Select Assign retainer a job to proceed.";
        Check("job notice without a speaker",RetainerMenuPolicy.AdvancedJobNotice(7,7,7,true,false,null,reminder));
        Check("job notice with game line wrap",RetainerMenuPolicy.AdvancedJobNotice(7,7,7,true,false,"",reminder.Replace("Select Assign","Select \r\nAssign")));
        Check("job notice rejects stale selection",!RetainerMenuPolicy.AdvancedJobNotice(7,8,7,true,false,null,reminder));
        Check("job notice rejects wrong active retainer",!RetainerMenuPolicy.AdvancedJobNotice(7,7,8,true,false,null,reminder));
        Check("job notice rejects missing identity",!RetainerMenuPolicy.AdvancedJobNotice(0,0,0,true,false,null,reminder));
        Check("job notice requires bell",!RetainerMenuPolicy.AdvancedJobNotice(7,7,7,false,false,null,reminder));
        Check("job notice yields to prompt",!RetainerMenuPolicy.AdvancedJobNotice(7,7,7,true,true,null,reminder));
        Check("job notice rejects different speaker",!RetainerMenuPolicy.AdvancedJobNotice(7,7,7,true,false,"Other",reminder));
        Check("job notice never picks menu action",!RetainerMenuPolicy.AdvancedJobNotice(7,7,7,true,false,null,"Assign retainer a job"));
        Check("job notice rejects extra question",!RetainerMenuPolicy.AdvancedJobNotice(7,7,7,true,false,null,reminder+" Proceed?"));
        Check("job notice rejects unrelated message",!RetainerMenuPolicy.AdvancedJobNotice(7,7,7,true,false,"","Your retainer has returned from a venture."));
        const string combat="As a Disciple of War or Magic, your retainer will be able to undertake hunting and field exploration ventures.";
        const string confirm="Emerald' will become an archer. Are you certain you wish to proceed?";
        var pages=new Dictionary<string,string>{
            ["RECOMMEND_JOB_CHANGE"]=reminder,
            ["TUTORIAL_INTRO_1"]="Introduction to ventures.",
            ["CLASS_EXPLAIN_MINER"]="Miner explanation.",
            ["CLASS_EXPLAIN_BOTANIST"]="Botanist explanation.",
            ["CLASS_EXPLAIN_FISHER"]="Fisher explanation.",
            ["TUTORIAL_CLASS_1"]="Choose your class.",
            ["TUTORIAL_FIRST_CLASS_2"]="Main hand needed.",
            ["TUTORIAL_FIRST_WEAPON_2"]="Main hand equipped.",
            ["CLASS_CONFIRM_ASK"]=confirm,["RESET_CLASS_QUESTION"]="Reset this class?",
            ["FIRST_VENTURE_4"]="First venture reminder.",
            ["FORTUNE_TASK_UNLOCK_1"]="Quick Exploration unlocked."};
        bool Page(int step,int job,int chosen,string line)=>RetainerMenuPolicy.Information(
            RetainerMenuPolicy.PreparationPage(step),job,chosen,"Emerald'","archer",line,pages);
        Check("bell introduction only",RetainerMenuPolicy.Introduction("Introduction to ventures.",pages) &&
            !RetainerMenuPolicy.Introduction(combat,pages) && !RetainerMenuPolicy.Introduction("Reset this class?",pages));
        const string completed="Shiny-emerald has completed a venture!";
        const string claim="To claim the fruits of your retainer's labor, select view venture report from the retainer menu.";
        bool Opening(string line,string? speaker=null,bool atBell=true)=>
            RetainerMenuPolicy.OpeningCompletion(atBell,speaker,line,pages,name=>name=="Shiny-emerald");
        Check("1047 · first completion before selecting a retainer",Opening(completed) && Opening(claim));
        bool Simba(string line)=>RetainerMenuPolicy.OpeningCompletion(true,null,line,pages,
            name=>name is "Emerald'" or "Goddess'emerald");
        Check("1048 · Golem first report keeps trailing punctuation",Simba("Emerald' has completed a venture!") &&
            Simba("To claim the fruits of your retainer's labor, select view venture report from\nthe retainer menu.") &&
            !Simba("Emerald has completed a venture!") && !Simba(completed));
        Check("1047 · opening requires an exact owned name",!Opening("Other has completed a venture!") &&
            !Opening("Shiny-emerald has completed a venture! Continue?") && !Opening("has completed a venture!"));
        Check("1047 · opening requires the bell and no speaker",!Opening(completed,"Shiny-emerald") &&
            !Opening(claim,"Someone") && !Opening(completed,atBell:false) && !Opening(claim,atBell:false));
        Check("1047 · opening never approves a menu or confirmation",!Opening("View venture report") &&
            !Opening(claim+" Accept?") && !Opening(confirm) && !Opening("Reset this class?") && !Opening(reminder));
        pages["FIRST_COMPLETED_2"]="Localized claim message.";
        Check("1047 · opening matches the complete localized follow-up",Opening("Localized\nclaim message.") &&
            !Opening("Localized claim message. Continue?") && !Opening(""));
        Check("Seller and Ventures accept the verified job reminder on an assigned retainer",
            Page(0,5,0,reminder) && !Page(0,0,0,reminder) && !Page(0,5,0,reminder+" Reset?"));
        Check("before and after Archer selection",
            Page(1,0,5,"Choose your class.") && !Page(1,0,5,combat) && Page(2,0,5,combat.Replace("and field","\r\nand field")) &&
            !Page(2,0,16,combat) && !Page(2,5,5,combat) && !Page(2,0,0,combat) && !Page(2,0,5,combat+" Proceed?"));
        Check("only the selected gathering class",
            Page(2,0,16,"Miner explanation.") && Page(2,0,17,"Botanist explanation.") &&
            Page(2,0,18,"Fisher explanation.") && !Page(2,0,17,"Miner explanation.") && !Page(2,0,5,"Fisher explanation."));
        Check("class confirmation is never skipped as tutorial text",Enumerable.Range(0,5).All(step=>
            !Page(step,0,5,confirm) && !Page(step,5,5,"Reset this class?")) &&
            RetainerMenuPolicy.ClassConfirmation(confirm,"Emerald'","Archer") &&
            !RetainerMenuPolicy.ClassConfirmation(confirm,"Goddess","archer") &&
            !RetainerMenuPolicy.ClassConfirmation(confirm,"Emerald'","miner") &&
            !RetainerMenuPolicy.ClassConfirmation(confirm+" Reset?","Emerald'","archer"));
        Check("class result matches the retainer and chosen job while the menu catches up",
            Page(3,0,5,"Emerald' has become an archer!") && Page(3,5,5,"Main hand needed.") &&
            !Page(3,5,5,"Goddess has become an archer!") && !Page(3,5,5,"Emerald' has become a miner!") &&
            !Page(3,17,5,"Main hand needed.") && !Page(3,5,5,"Main hand equipped."));
        Check("starter equipped pages require matching class and retainer",
            Page(4,5,5,"You have equipped a main arm to Emerald'!") && Page(4,5,5,"Main hand equipped.") &&
            !Page(4,5,5,"You have equipped a main arm to Goddess!") && !Page(4,0,5,"Main hand equipped."));
        Check("venture tutorial is restricted to the correct action",
            RetainerMenuPolicy.Information(RetainerPage.VentureSent,5,0,"Test","","First venture reminder.",pages) &&
            !Page(0,5,0,"First venture reminder.") && Page(0,5,0,"Quick Exploration unlocked."));
        const string recall="As you may recall, the ventures your retainer can undertake are determined by his or her class.";
        bool VenturePage(int job,string line,int expected=0)=>RetainerMenuPolicy.Information(
            RetainerPage.VentureMenu,job,expected,"Emerald'","",line,pages);
        var intro=Enumerable.Range(1,6).Select(i=>pages["ABOUT_VENTURES_"+i]="Venture introduction "+i).ToArray();
        Check("first assignment continues from page six through the class reminder and Archer explanation",
            intro.Append(recall.Replace("can undertake","can\r\nundertake")).Append(combat).All(line=>VenturePage(5,line,5)));
        pages["CLASS_EXPLAIN_START"]="Localized class reminder.";
        pages["CLASS_EXPLAIN_BATTLE"]="Localized combat explanation.";
        pages["ABOUT_RETAINER_TIP_1"]="No currency available.";
        Check("first assignment follows the current class even with localized pages",
            VenturePage(23,"Localized class reminder.",23) && VenturePage(23,"Localized combat explanation.",23) &&
            VenturePage(16,"Miner explanation.",16) && VenturePage(17,"Botanist explanation.",17) &&
            VenturePage(18,"Fisher explanation.",18) && VenturePage(5,"No currency available.") &&
            !VenturePage(5,"Miner explanation.") && !VenturePage(18,combat) && !VenturePage(16,"Fisher explanation.") &&
            !VenturePage(16,recall,5) && !VenturePage(17,"Botanist explanation.",16));
        Check("first assignment rejects wrong context, questions and unrelated prompts",
            !VenturePage(0,recall) && !VenturePage(8,recall) && !VenturePage(5,recall+" Proceed?") &&
            !VenturePage(5,confirm) && !VenturePage(5,"Reset this class?") && !VenturePage(5,"Assign venture") &&
            !VenturePage(5,"First venture reminder.") && !VenturePage(5,"Main hand equipped.") &&
            !Page(0,5,0,recall) && !Page(0,5,0,combat) && !Page(2,0,23,combat) && Page(1,0,5,recall));
        var start=DateTimeOffset.UnixEpoch;
        var seen=new HashSet<string>();
        DateTimeOffset Advance(int deadline,int now,string line)=>RetainerMenuPolicy.TutorialDeadline(
            start,start.AddSeconds(deadline),start.AddSeconds(now),seen,line);
        Check("tutorial time only renews on fresh pages and stays bounded",
            Advance(30,18,intro[0])==start.AddSeconds(48) &&
            Advance(48,26,intro[0].Replace(" ","\n"))==start.AddSeconds(48) &&
            Advance(48,45,intro[1])==start.AddSeconds(75) &&
            Advance(75,61,intro[0])==start.AddSeconds(75) &&
            Advance(75,68,recall)==start.AddSeconds(90) &&
            Advance(90,88,combat)==start.AddSeconds(90) &&
            Advance(30,31,intro[2])==start.AddSeconds(30));
        foreach(var phase in Enum.GetValues<RetainerPage>())
            Check("routine notices can arrive between actions · "+phase,
                RetainerMenuPolicy.Information(phase,5,5,"Emerald'","archer",reminder,pages) &&
                RetainerMenuPolicy.Information(phase,5,5,"Emerald'","archer","Main hand needed.",pages) &&
                !RetainerMenuPolicy.Information(phase,5,5,"Emerald'","archer",confirm,pages) &&
                !RetainerMenuPolicy.Information(phase,5,5,"Emerald'","archer","Reset this class?",pages));
        var settled=TimeSpan.FromSeconds(4);
        Check("refresh a stale class or equipment once, never repeat a confirmation or equipment move",
            RetainerMenuPolicy.RefreshClass(3,5,0,true,true,false,settled) &&
            RetainerMenuPolicy.RefreshClass(3,5,5,false,true,false,settled) &&
            !RetainerMenuPolicy.RefreshClass(3,5,5,true,true,false,settled) &&
            !RetainerMenuPolicy.RefreshClass(3,5,0,true,true,false,TimeSpan.Zero) &&
            !RetainerMenuPolicy.RefreshClass(3,5,0,true,false,false,settled) &&
            !RetainerMenuPolicy.RefreshClass(3,5,0,true,true,true,settled) &&
            !RetainerMenuPolicy.RefreshClass(3,5,16,false,true,false,settled) &&
            !RetainerMenuPolicy.RefreshClass(4,5,0,false,true,false,settled));
        Console.WriteLine("PASS retainer notices across workflow stages and once-only class refresh");
    }
}
