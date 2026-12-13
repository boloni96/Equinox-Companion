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
    }
}
