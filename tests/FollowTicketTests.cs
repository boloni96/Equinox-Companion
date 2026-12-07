using System.Runtime.CompilerServices;
using EquinoxCompanion;
public static class FollowTicketTests
{
 [ModuleInitializer] public static void Run(){
    void Check(bool ok,string label){if(!ok)throw new Exception("Ticket: "+label);}
    foreach(var n in new[]{"1","13","999","1,000"})
        Check(FollowTicketPolicy.Prompt("Use an aetheryte ticket to teleport free of charge? (Total: "+n+")"),"inventory counts");
    Check(FollowTicketPolicy.Prompt("Use an aetheryte ticket to teleport free of\r\ncharge? (Total: 13)"),"wrapped prompt");
    foreach(var text in new[]{"Skip cutscene?","Buy an aetheryte ticket?","Use an aetheryte ticket to teleport free of charge? (Total: 0)","Use an aetheryte ticket to teleport free of charge? (Total: 13) Extra"})
        Check(!FollowTicketPolicy.Prompt(text),"unrelated or invalid prompt");
    Check(FollowTicketPolicy.Prompt("Ein Teleport-Ticket (Besitz: 1.500) verbrauchen und gebührenfrei teleportieren?"),"German ticket");
    Check(FollowTicketPolicy.Prompt("Se téléporter gratuitement en échange d'un billet de transport éthéré (12 possédés) ?"),"French ticket");
    Check(FollowTicketPolicy.Prompt("転送網利用券 (所持数：15）を消費して、\n無料でテレポしますか？"),"Japanese ticket");
    Check(!FollowTicketPolicy.Prompt("Accept the teleport offer?"),"party offer");
    Check(!FollowTicketPolicy.Prompt("Use 100 gil to teleport?"),"paid teleport");
 }
}
