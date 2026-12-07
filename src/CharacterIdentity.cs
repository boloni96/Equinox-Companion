using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.Game;
using NativeCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private DateTimeOffset characterReadyAt;
    private static string Ordinal(int n) => n + (n % 100 is 11 or 12 or 13 ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" });
    private unsafe CharacterDetails AddIdentityAndProgress(CharacterDetails details)
    {
        var local = Objects.LocalPlayer;
        var state = UIState.Instance();
        if (local is null || state == null || !state->PlayerState.IsLoaded || DateTimeOffset.UtcNow < characterReadyAt) return details;
        var characterState = (NativeCharacter*)local.Address;
        if (characterState == null || characterState->ContentId != Player.ContentId) return details;
        // Completed level-15 MSQ: the two game-data variants of It's Probably Pirates.
        var msq15 = QuestManager.IsQuestComplete(65781) || QuestManager.IsQuestComplete(66211);
        var hasTag = !string.IsNullOrWhiteSpace(local.CompanyTag.TextValue);
        // Missing tag/proxy data is unknown, not evidence of leaving an FC.
        bool? membership = hasTag || details.FreeCompany is not null ? true : null;
        var accountKey = RememberLoadedLoginAccount();
        var ps = &state->PlayerState;
        var lang = Dalamud.Game.ClientLanguage.English;
        var nameday = ps->BirthMonth is >= 1 and <= 12 && ps->BirthDay is >= 1 and <= 32
            ? $"{Ordinal(ps->BirthDay)} Sun of the {Ordinal((ps->BirthMonth + 1) / 2)} {(ps->BirthMonth % 2 == 1 ? "Astral" : "Umbral")} Moon" : "";
        var guardian = ps->GuardianDeity > 0 ? DataManager.GetExcelSheet<Lumina.Excel.Sheets.GuardianDeity>(lang).GetRowOrDefault(ps->GuardianDeity)?.Name.ToString() ?? "" : "";
        var town = ps->StartTown > 0 ? DataManager.GetExcelSheet<Lumina.Excel.Sheets.Town>(lang).GetRowOrDefault(ps->StartTown)?.Name.ToString() ?? "" : "";
        var gc = ps->GrandCompany;
        var company = gc == 0 && nameday.Length > 0 ? "None" : gc is >= 1 and <= 3 ? DataManager.GetExcelSheet<Lumina.Excel.Sheets.GrandCompany>(lang).GetRowOrDefault(gc)?.Name.ToString() ?? "" : "";
        if (gc is >= 1 and <= 3)
        {
            var rank = ps->GetGrandCompanyRank();
            if (rank > 0)
            {
                var rankName = (gc, Player.Sex == 0) switch
                {
                    (1, true) => DataManager.GetExcelSheet<Lumina.Excel.Sheets.GCRankLimsaMaleText>(lang).GetRowOrDefault(rank)?.Singular.ToString(),
                    (1, false) => DataManager.GetExcelSheet<Lumina.Excel.Sheets.GCRankLimsaFemaleText>(lang).GetRowOrDefault(rank)?.Singular.ToString(),
                    (2, true) => DataManager.GetExcelSheet<Lumina.Excel.Sheets.GCRankGridaniaMaleText>(lang).GetRowOrDefault(rank)?.Singular.ToString(),
                    (2, false) => DataManager.GetExcelSheet<Lumina.Excel.Sheets.GCRankGridaniaFemaleText>(lang).GetRowOrDefault(rank)?.Singular.ToString(),
                    (3, true) => DataManager.GetExcelSheet<Lumina.Excel.Sheets.GCRankUldahMaleText>(lang).GetRowOrDefault(rank)?.Singular.ToString(),
                    (3, false) => DataManager.GetExcelSheet<Lumina.Excel.Sheets.GCRankUldahFemaleText>(lang).GetRowOrDefault(rank)?.Singular.ToString(),
                    _ => null
                };
                company += " / " + (string.IsNullOrWhiteSpace(rankName) ? "Rank " + rank : rankName);
            }
        }
        var teleportUnlocked=ReadCurrentTeleport();
        return details with { TeleportUnlocked = teleportUnlocked, AccountKey = accountKey, Msq15Complete = msq15, FcMember = membership, Nameday = nameday, Guardian = guardian, CityState = town, GrandCompany = company };
    }
    private readonly Dictionary<string,bool> localTeleport=new();
    private readonly Dictionary<(string Name,string World),(string ContentId,bool Value)> namedTeleport=new();
    private DateTimeOffset nextFcTeleportCheck;
    private unsafe bool? ReadCurrentTeleport()
    {
        var state=UIState.Instance();
        var local=Objects.LocalPlayer;
        if(!Player.IsLoaded || local==null || state==null || !state->PlayerState.IsLoaded ||
            Player.ContentId==0 || local.Address==0 || ((NativeCharacter*)local.Address)->ContentId!=Player.ContentId ||
            Conditions[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas] ||
            Conditions[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas51]) return null;
        var actions=ActionManager.Instance();
        bool unlocked=state->IsUnlockLinkUnlocked(4) || actions!=null &&
            actions->GetActionStatus(ActionType.GeneralAction,7,checkRecastActive:false,checkCastingActive:false)==0;
        var id=Player.ContentId.ToString();
        var key=(Player.CharacterName,WorldName(Player.HomeWorld.RowId)??"");
        if(!localTeleport.TryGetValue(id,out var last) || last!=unlocked ||
            !namedTeleport.TryGetValue(key,out var saved) || saved.ContentId!=id)
        {
            localTeleport[id]=unlocked;
            namedTeleport[key]=(id,unlocked);
            fcAccessRevision++;
        }
        return unlocked;
    }
    private bool? CharacterTeleport(SharedCharacter c)
    {
        if(c.ContentId.Length>0 && localTeleport.TryGetValue(c.ContentId,out var value)) return value;
        if(c.ContentId.Length==0 && namedTeleport.TryGetValue((c.Name,c.World),out var sameWorld)) return sameWorld.Value;
        return c.TeleportUnlocked;
    }

}
