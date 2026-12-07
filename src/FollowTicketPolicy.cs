using System.Text.RegularExpressions;

namespace EquinoxCompanion;
public static class FollowTicketPolicy
{
    // Addon 102686. Match the entire payment question, including the held ticket count.
    private const string Count=@"[1-9][0-9]*(?:[,. ][0-9]{3})*";
    private static readonly Regex TicketQuestion=new(
        @"\A(?:Use (?:an )?aetheryte ticket to teleport free of charge\? \(Total: "+Count+@"\)|"+
        @"(?:Ein )?Teleport-Ticket \(Besitz: "+Count+@"\) verbrauchen und gebührenfrei teleportieren\?|"+
        @"Se téléporter gratuitement en échange d['’](?:un )?billet de transport éthéré \("+Count+@" possédés?\) ?\?|"+
        @"転送網利用券 ?[（(]所持数：?"+Count+@"[）)]を消費して、 ?無料でテレポしますか？)\z",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    public static bool Prompt(string text)=>text.Length<=200 &&
        TicketQuestion.IsMatch(Regex.Replace(text,@"\s+"," ").Trim());
}
