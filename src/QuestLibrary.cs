using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private const int QuestPageSize=40;
    private QuestLibraryEntry[] questIndex=[],questMatches=[];
    private string[] libraryTypes=[],libraryJobs=[],libraryExpansions=[];
    private string libraryType="",libraryJob="",libraryExpansion="",libraryProgress="";
    private bool selectQuestLibrary=true;
    private int questPage,questProgressCursor;
    private ulong questProgressOwner;
    private long questProgressRefresh;
    private readonly Dictionary<uint,string> questProgress=[];
    private uint questShowSteps;
    private string questMapMessage="";
    private void OpenQuestLibrary()
    {
        selectQuestLibrary=true;
        questToolsWindow.IsOpen=true;
    }
    private void IndexQuestLibrary()
    {
        questIndex=questCatalogue.Select(QuestLibraryEntry.Create).ToArray();
        libraryTypes=[QuestLibraryEntry.Guilds,QuestLibraryEntry.Classes,
            ..questIndex.Select(x=>x.Type).Where(x=>x!=QuestLibraryEntry.Classes).Distinct().Order()];
        libraryJobs=questIndex.Select(x=>x.Job).Where(x=>x!="").Distinct().Order().ToArray();
        libraryExpansions=questIndex.Select(x=>x.Expansion).Distinct().Order().ToArray();
        questProgressCursor=0;
        FilterQuestCatalogue();
    }
    private void FilterQuestCatalogue()
    {
        string query=questSearch.Trim();
        questMatches=questIndex.Where(x=>x.Matches(query,libraryType,libraryJob,libraryExpansion) &&
            QuestLibraryEntry.ProgressMatches(libraryProgress,questProgress.GetValueOrDefault(x.Row.Id))).ToArray();
        questPage=Math.Clamp(questPage,0,Math.Max(0,(questMatches.Length-1)/QuestPageSize));
    }
    // Spread native journal reads across frames. Never reuse progress after a character change.
    private unsafe void RefreshQuestProgress()
    {
        var owner=Player.IsLoaded?Player.ContentId:0;
        if(questProgressOwner!=owner)
        {
            questProgress.Clear();questProgressOwner=owner;questProgressCursor=0;questProgressRefresh=0;
            questPage=0;questShowSteps=0;questMapMessage="";FilterQuestCatalogue();
        }
        if(owner==0 || questIndex.Length==0 || Environment.TickCount64<questProgressRefresh)return;
        var journal=QuestManager.Instance();
        if(journal==null)return;
        int end=Math.Min(questIndex.Length,questProgressCursor+160);
        for(;questProgressCursor<end;questProgressCursor++)
        {
            var id=questIndex[questProgressCursor].Row.Id;
            questProgress[id]=journal->IsQuestAccepted(id)?"Accepted":QuestManager.IsQuestComplete(id)?"Completed":"Not started";
        }
        if(questProgressCursor<questIndex.Length)return;
        questProgressCursor=0;questProgressRefresh=Environment.TickCount64+5000;
        if(libraryProgress!="")FilterQuestCatalogue();
    }
    private static bool QuestFilter(string label,ref string selected,string[] choices,float width)
    {
        ImGui.SetNextItemWidth(width);
        if(!ImGui.BeginCombo("##"+label,selected.Length==0?label:selected))return false;
        string prior=selected;
        if(ImGui.Selectable(label,selected==""))selected="";
        foreach(var option in choices)
            if(ImGui.Selectable(option,option==selected))selected=option;
        ImGui.EndCombo();
        return prior!=selected;
    }
    private void DrawQuestLibrary()
    {
        RefreshQuestProgress();
        float width=Math.Max(100,(ImGui.GetContentRegionAvail().X-ImGui.GetStyle().ItemSpacing.X)/2);
        ImGui.SetNextItemWidth(-65);
        bool changed=ImGui.InputTextWithHint("##QuestSearch","Quest, ID, class or job",ref questSearch,160);
        ImGui.SameLine();
        if(ImGui.SmallButton("Reset"))
        {
            libraryJob=libraryType=libraryExpansion=libraryProgress=questSearch="";
            changed=true;
        }
        changed|=QuestFilter("All quest types",ref libraryType,libraryTypes,width);
        ImGui.SameLine();
        if(QuestFilter("All classes & jobs",ref libraryJob,libraryJobs,width))
        {
            if(libraryJob!="" && libraryType!=QuestLibraryEntry.Guilds)libraryType=QuestLibraryEntry.Classes;
            changed=true;
        }
        if(libraryType!=QuestLibraryEntry.Classes && libraryType!=QuestLibraryEntry.Guilds)libraryJob="";
        changed|=QuestFilter("All expansions",ref libraryExpansion,libraryExpansions,width);
        ImGui.SameLine();
        changed|=QuestFilter("All progress",ref libraryProgress,["Incomplete","Accepted","Not started","Completed"],width);
        if(changed){questPage=0;questShowSteps=0;questMapMessage="";FilterQuestCatalogue();}
        if(ImGui.CollapsingHeader("Quest chain & leveling"))DrawQuestChainOptions();
        else if(questChainActive)
        {
            if(ImGui.SmallButton("Stop quest routine"))StopQuestChain("Stopped by you.");
            ImGui.TextWrapped(questChainStatus);
        }
        if(independentQuestId!=0 && !questChainActive &&
            ImGui.SmallButton(questNavigationPoint==null?"Stop quest":"Stop navigation"))StopIndependentQuest("Stopped by you.");
        if(questToolsStatus.Length>0)ImGui.TextWrapped(questToolsStatus);
        if(questMapMessage.Length>0)ImGui.TextWrapped(questMapMessage);
        if(independentQuestBookError.Length>0)ImGui.TextWrapped(independentQuestBookError);
        if(questProgressOwner==0)ImGui.TextDisabled("Log in for progress and current quest steps.");
        else if(questProgress.Count<questIndex.Length)ImGui.TextDisabled("Reading quest progress…");
        ImGui.Separator();
        int pages=Math.Max(1,(questMatches.Length+QuestPageSize-1)/QuestPageSize);
        ImGui.TextDisabled($"{questMatches.Length:N0} / {questIndex.Length:N0} quests · {questPage+1}/{pages}");
        if(questPage>0){ImGui.SameLine();if(ImGui.SmallButton("Previous"))questPage--;}
        if(questPage+1<pages){ImGui.SameLine();if(ImGui.SmallButton("Next"))questPage++;}
        if(ImGui.BeginChild("QuestCatalogue##"+questPage,Vector2.Zero,true))
        {
            if(changed)ImGui.SetScrollY(0);
            if(questMatches.Length==0 && questIndex.Length>0 && questProgressCursor==0)
                ImGui.TextWrapped("No matches. Change a filter or press Reset.");
            for(int i=questPage*QuestPageSize;i<Math.Min(questMatches.Length,(questPage+1)*QuestPageSize);i++)
                DrawLibraryRow(questMatches[i]);
        }
        ImGui.EndChild();
    }
    private bool QuestActionBusy=>nativeEventActive || questChainActive || independentQuestId!=0 || eventAccountActive || questRecorderActive;
    private void DrawLibraryRow(QuestLibraryEntry entry)
    {
        var q=entry.Row;
        ImGui.PushID((int)q.Id);
        var progress=questProgress.GetValueOrDefault(q.Id,"");
        ImGui.BeginDisabled(QuestActionBusy || !Player.IsLoaded);
        if(ImGui.SmallButton("Helper"))
        {
            questMapMessage="";
            if(q.Id==NativeEventPolicy.Quest)StartNativeEventQuest();
            else if(IsInfernalQuest(q.Id))StartInfernalFlow();
            else BeginQuestChain(q.Id);
        }
        MarketHelp("Run supported quest actions with your chain and leveling settings. Combat and duties stay manual.");
        ImGui.SameLine();
        if(ImGui.SmallButton("Navigate"))UseQuestPoint(q,true);
        MarketHelp("Travel to the next mapped step and stop. Normal teleport costs may apply. You handle quest interactions.");
        ImGui.EndDisabled();
        ImGui.SameLine();
        if(ImGui.SmallButton("Map"))UseQuestPoint(q,false);
        MarketHelp("Mark the next mapped step on the game map. No movement or quest actions.");
        ImGui.SameLine();
        if(ImGui.SmallButton("Steps"))questShowSteps=questShowSteps==q.Id?0:q.Id;
        SameLineIfFits(160);
        ImGui.TextWrapped(q.Name);
        if(ImGui.IsItemHovered())ImGui.SetTooltip(q.Group+" · "+q.Id);
        ImGui.TextDisabled((progress==""?"":progress+" · ")+(entry.Job==""?entry.Type:entry.Job)+" · "+q.Id);
        if(questShowSteps==q.Id)DrawQuestPoints(q);
        ImGui.Separator();
        ImGui.PopID();
    }
}
