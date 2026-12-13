using System.Numerics;
using System.Text.Json;
namespace EquinoxCompanion;

internal sealed record QuestCatalogueRow(uint Id,string Name,string Group);
internal enum EventRoutineAction { Quest, Farm, BuyAndUse, Verify, Next }
internal static class QuestToolsPolicy
{
    internal static bool EventCharacterReady(string current,string target,int serviceAccount)=>
        current.Length>0&&target.Length>0&&(current==target||serviceAccount is >=0 and <=15);
    internal const uint KeywardBound=5466;
    internal static uint ShortId(uint id)=>id&0xffff;
    internal static EventRoutineAction Next(bool questComplete,bool planKnown,long cost,long wallet,int usable,int held)
    {
        if(!questComplete)return EventRoutineAction.Quest;
        if(!planKnown||held>0)return EventRoutineAction.Verify;
        if(cost>0)return wallet>=cost?EventRoutineAction.BuyAndUse:EventRoutineAction.Farm;
        return usable>0?EventRoutineAction.BuyAndUse:EventRoutineAction.Next;
    }
    internal static bool RecordWindow(string name)=>!string.IsNullOrWhiteSpace(name)&&
        !name.StartsWith("_",StringComparison.Ordinal)&&
        !new[]{"Chat","Social","Friend","BlackList","LinkShell","FreeCompany","PartyMember","Config","InputString","InputSearch","Letter","Mail","Login","Title","CharaSelect"}.Any(x=>name.Contains(x,StringComparison.OrdinalIgnoreCase));
}

// Build labels once when the packaged catalogue loads. Class chains use the final job's directory.
internal sealed record QuestLibraryEntry(QuestCatalogueRow Row,string Expansion,string Type,string Job,string Search,bool GuildStart)
{
    internal const string Classes="Class & job quests";
    internal const string Guilds="Starting class quests";
    private static readonly Dictionary<string,string> Names=new()
    {
        ["GLA"]="Gladiator",["PLD"]="Gladiator / Paladin (GLA / PLD)",["WAR"]="Marauder / Warrior (MRD / WAR)",
        ["MNK"]="Pugilist / Monk (PGL / MNK)",["DRG"]="Lancer / Dragoon (LNC / DRG)",
        ["BRD"]="Archer / Bard (ARC / BRD)",["NIN"]="Rogue / Ninja (ROG / NIN)",
        ["WHM"]="Conjurer / White Mage (CNJ / WHM)",["BLM"]="Thaumaturge / Black Mage (THM / BLM)",
        ["SMN"]="Arcanist / Summoner (ACN / SMN)",["SCH"]="Scholar (SCH)",
        ["DRK"]="Dark Knight (DRK)",["GNB"]="Gunbreaker (GNB)",["AST"]="Astrologian (AST)",
        ["SGE"]="Sage (SGE)",["SAM"]="Samurai (SAM)",["RPR"]="Reaper (RPR)",["VPR"]="Viper (VPR)",
        ["MCH"]="Machinist (MCH)",["DNC"]="Dancer (DNC)",["RDM"]="Red Mage (RDM)",
        ["PCT"]="Pictomancer (PCT)",["BLU"]="Blue Mage (BLU)",["Beastmaster Quests"]="Beastmaster",
        ["MIN"]="Miner (MIN)",["BTN"]="Botanist (BTN)",["FSH"]="Fisher (FSH)",
        ["ALC"]="Alchemist (ALC)",["ARM"]="Armorer (ARM)",["BSM"]="Blacksmith (BSM)",
        ["CRP"]="Carpenter (CRP)",["CUL"]="Culinarian (CUL)",["GSM"]="Goldsmith (GSM)",
        ["LTW"]="Leatherworker (LTW)",["WVR"]="Weaver (WVR)"
    };
    internal static QuestLibraryEntry Create(QuestCatalogueRow row)
    {
        var parts=row.Group.Split('/');
        var type=(parts.Length>1?parts[1]:"Other") switch
        {
            "Class Quests" or "Class & Job Quests"=>Classes,
            "MSQ" or "MSQ-1" or "MSQ-2"=>"Main scenario",
            "Sidequests" or "Side Quests"=>"Side quests",
            "Seasonal Events" or "Seasonal Quests"=>"Seasonal events",
            string group when group.StartsWith("Allied Societ",StringComparison.Ordinal)=>"Allied societies",
            string group=>group
        };
        var job=type==Classes?Names.GetValueOrDefault(parts[^1],parts[^1]):"";
        bool start=type==Classes && (row.Name.StartsWith("Way of the ",StringComparison.OrdinalIgnoreCase) ||
            row.Name.StartsWith("So You Want to Be ",StringComparison.OrdinalIgnoreCase));
        return new(row,parts[0],type,job,$"{row.Id} {row.Name} {row.Group} {type} {job}",start);
    }
    internal bool Matches(string search,string type,string job,string expansion)=>
        (type.Length==0 || (type==Guilds?GuildStart:Type==type)) &&
        (job.Length==0 || Job==job) && (expansion.Length==0 || Expansion==expansion) &&
        (search.Length==0 || Search.Contains(search,StringComparison.OrdinalIgnoreCase));
    internal static bool ProgressMatches(string filter,string? status)=>filter=="" ||
        (filter=="Incomplete"?status is "Accepted" or "Not started":filter==status);
}

internal sealed record QuestPoint(int Sequence,int Index,uint Territory,Vector3 Position,
    string Action,JsonElement Step)
{
    // Map links take thousandths of a world unit along the horizontal X and Z axes.
    internal int MapX=>(int)MathF.Round(Position.X*1000);
    internal int MapY=>(int)MathF.Round(Position.Z*1000);
    internal static QuestPoint[] Read(JsonElement route,int sequence,int first,
        Func<JsonElement,bool> skip)
    {
        if(!route.TryGetProperty("QuestSequence",out var list)||list.ValueKind!=JsonValueKind.Array)return [];
        var sequences=list.EnumerateArray().Where(s=>s.TryGetProperty("Sequence",out var n)&&n.TryGetInt32(out var id)&&id==sequence).ToArray();
        if(sequences.Length!=1 || !sequences[0].TryGetProperty("Steps",out var steps) ||
            steps.ValueKind!=JsonValueKind.Array || first<0)return [];
        List<QuestPoint> result=[];
        static bool Coordinate(JsonElement p,string key,out float value)
        {
            value=0;
            return p.TryGetProperty(key,out var raw) && raw.ValueKind==JsonValueKind.Number &&
                raw.TryGetSingle(out value) && float.IsFinite(value) && Math.Abs(value)<100000;
        }
        for(int i=first;i<steps.GetArrayLength();i++)
        {
            var step=steps[i];
            if(step.ValueKind!=JsonValueKind.Object ||
                step.TryGetProperty("Disabled",out var disabled)&&disabled.ValueKind==JsonValueKind.True ||
                !step.TryGetProperty("TerritoryId",out var area)||!area.TryGetUInt32(out var territory)||territory==0 ||
                !step.TryGetProperty("Position",out var pos)||pos.ValueKind!=JsonValueKind.Object ||
                !Coordinate(pos,"X",out var x)||!Coordinate(pos,"Y",out var y)||!Coordinate(pos,"Z",out var z)||skip(step))continue;
            string action=step.TryGetProperty("InteractionType",out var a)&&a.ValueKind==JsonValueKind.String?a.GetString()??"":"";
            result.Add(new(sequence,i,territory,new(x,y,z),action,step));
        }
        return result.ToArray();
    }
}
