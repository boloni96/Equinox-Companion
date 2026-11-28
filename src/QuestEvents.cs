using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private bool infernalFlow, infernalDutyPending, infernalDutyEntered, infernalProceedSent;
    private string infernalNotice = "";
    private static readonly DateTimeOffset InfernalStart = new(2026,11,18,8,0,0,TimeSpan.Zero);
    private static readonly DateTimeOffset InfernalEnd = new(2026,12,9,15,0,0,TimeSpan.Zero);
    private static readonly DateTimeOffset TroveStart = new(2026,12,1,8,0,0,TimeSpan.Zero);
    private static readonly DateTimeOffset TroveEnd = new(2027,1,12,8,0,0,TimeSpan.Zero);
    private static bool IsInfernalQuest(uint id) => QuestToolsPolicy.ShortId(id) is >=4796 and <=4798;
    private static unsafe uint NextInfernalQuest()
    {
        var journal=QuestManager.Instance();
        if(journal!=null)
            for(uint id=4796;id<=4798;id++)
                if(journal->IsQuestAccepted(id) && !QuestManager.IsQuestComplete(id))return id;
        for(uint id=4796;id<=4798;id++)
            if(!QuestManager.IsQuestComplete(id))return id;
        return 0;
    }

    private void StartInfernalFlow()
    {
        var now=DateTimeOffset.UtcNow;
        if(now<InfernalStart || now>=InfernalEnd){infernalNotice="The Path Infernal is outside its event period.";return;}
        if(!Player.IsLoaded){infernalNotice="Log in to start the event.";return;}
        if(NextInfernalQuest()==0){infernalNotice="All three quests are complete.";return;}
        if(Player.Level<50 || !QuestManager.IsQuestComplete(4522)){infernalNotice="Requires level 50 and The Ultimate Weapon.";return;}
        BeginQuestChain(NextInfernalQuest(),infernal:true);
        infernalNotice=infernalFlow?"":questToolsStatus;
    }

    private unsafe void DrawInfernalFlow()
    {
        if(infernalFlow){
            ImGui.TextWrapped(questChainStatus);
            if(ImGui.SmallButton("Stop The Path Infernal"))StopQuestChain("Stopped by you.");
        }else{
            var next=Player.IsLoaded?NextInfernalQuest():4796u;
            if(next==0)ImGui.TextDisabled("All three quests complete");
            else if(ImGui.Button(next==4796 && !(Player.IsLoaded && QuestManager.Instance()!=null && QuestManager.Instance()->IsQuestAccepted(next))?"Start The Path Infernal":"Resume The Path Infernal"))StartInfernalFlow();
            if(infernalNotice.Length>0)ImGui.TextWrapped(infernalNotice);
        }
    }

    private unsafe bool ConfirmInfernalDuty(DateTimeOffset now)
    {
        if(!infernalDutyPending || !independentStepSent || independentNpc!=1046055 ||
            QuestManager.GetQuestSequence(4798)!=1)return false;
        foreach(var name in new[]{"DifficultySelectYesNo","SelectYesno"}){
            if(!ReadHelperDutyPrompt(name,out var prompt,out var button) || HelperDutyPolicy.QuestTitle(prompt)!=QuestTitle(4798))continue;
            if(!infernalProceedSent && NativeEventButton(KeyboundAddon(name),button)){
                infernalProceedSent=true;independentActionAt=now;
            }
            return true;
        }
        return false;
    }

    private EventQuestDefinition[][] festivalQuestGroups=[];
    private readonly HashSet<uint> eventRouteIds=[];
    private unsafe void DrawQuestEvents()
    {
        var now=DateTimeOffset.UtcNow;
        UpdateEventCalendar(now);
        ImGui.TextUnformatted("Active events");
        DrawCalendarRows(now,false);
        if(now>=InfernalStart && now<InfernalEnd){
            ImGui.TextWrapped("The Path Infernal · through 9 December");
            DrawInfernalFlow();
            DrawEventWishlist("infernal","The Path Infernal",festivalQuestGroups.SelectMany(g=>g).Where(q=>IsInfernalQuest(q.Id)).SelectMany(q=>q.Rewards));
        }
        var game=GameMain.Instance();
        bool Active(uint id){
            if(!Player.IsLoaded || game==null || id==0)return false;
            foreach(var festival in game->ActiveFestivals)if(festival.Id==id)return true;
            return false;
        }
        foreach(var group in festivalQuestGroups){
            if(!Active(group[0].FestivalId) || group.All(q=>IsInfernalQuest(q.Id) || QuestToolsPolicy.ShortId(q.Id)==NativeEventPolicy.Quest))continue;
            if(!ImGui.CollapsingHeader(group[0].FestivalName+"###festival"+group[0].FestivalId))continue;
            DrawEventWishlist("festival-"+group[0].FestivalId,group[0].FestivalName,group.SelectMany(q=>q.Rewards));
            foreach(var quest in group){
                var id=QuestToolsPolicy.ShortId(quest.Id);
                ImGui.PushID((int)id);
                ImGui.TextWrapped(quest.Name);
                if(QuestManager.IsQuestComplete(id))ImGui.TextDisabled("Complete");
                else if(IsInfernalQuest(id))DrawInfernalFlow();
                else if(id==NativeEventPolicy.Quest){
                    if(ImGui.SmallButton("Start Keyward Bound"))StartNativeEventQuest();
                    ImGui.TextWrapped(nativeEventStatus);
                }else if(eventRouteIds.Contains(id)){
                    if(ImGui.SmallButton("Run quest") && !questChainActive && !eventAccountActive)StartIndependentQuest(id);
                    if(independentQuestId==id && ImGui.SmallButton("Stop quest"))StopIndependentQuest("Stopped by you.");
                    ImGui.TextWrapped(questToolsStatus);
                }else ImGui.TextDisabled("Manual quest · no imported route");
                ImGui.PopID();
            }
        }
        if(now>=new DateTimeOffset(2026,10,28,8,0,0,TimeSpan.Zero) && (DataManager.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRowOrDefault(65536+NativeEventPolicy.Quest) is {} keyward && (Active(keyward.Festival.RowId) || DataManager.GetExcelSheet<Lumina.Excel.Sheets.ExVersion>().GetRowOrDefault(6) is null))){
            ImGui.TextWrapped("Keybound Brawler · until Patch 8.0");
            if(ImGui.SmallButton("Keyward Bound quest"))StartNativeEventQuest();
            if(nativeEventActive && ImGui.SmallButton("Stop Keyward Bound"))StopNativeEventQuest("Stopped by you.");
            ImGui.TextWrapped(nativeEventStatus);
            if(ImGui.TreeNode("Reward wishlist##Keybound")){
                var roster=config.SharedRoster?.People.SelectMany(p=>p.Characters).FirstOrDefault(c=>c.ContentId==Player.ContentId.ToString());
                foreach(var wish in roster?.KeyboundWishlist??[])if(wish.Wanted)ImGui.TextUnformatted(wish.Name+(wish.Obtained?" · obtained":""));
                if(keyboundBuying)DrawKeyboundBuyButton();
                else if(rewardRun?.Key=="keybound"){if(ImGui.SmallButton("Stop reward trip"))EndRewardRun("Stopped.");}
                else if(ImGui.SmallButton("Go buy & use wishlist")&&rewardRun==null&&config.EnableKeyboundBrawler&&config.KeyboundUseJournalWishlist&&roster?.KeyboundWishlist?.Any(w=>w.Wanted)==true)
                    StartRewardRun("keybound",[],[],true);
                if(!config.EnableKeyboundBrawler||!config.KeyboundUseJournalWishlist)ImGui.TextDisabled("Enable Keybound Brawler and its Journal wishlist to shop.");
                ImGui.TextWrapped(keyboundBuying?keyboundBuyStatus:rewardNotice);ImGui.TreePop();
            }
        }
        if(now<TroveStart){ImGui.Separator();ImGui.TextUnformatted("Upcoming events");}
        if(now<TroveEnd){
            ImGui.TextWrapped("Moogle Treasure Trove · The Second Hunt for Astronomy");
            ImGui.TextDisabled(now<TroveStart?"Starts 1 December · 08:00 UTC":"Collect irregular tomestones · through 12 January 07:59 UTC");
            DrawEventWishlist("trove-astronomy-2","Moogle Treasure Trove",active:now>=TroveStart);
            if(ImGui.SmallButton("Event details"))Dalamud.Utility.Util.OpenLink("https://na.finalfantasyxiv.com/lodestone/special/mogmog-collection/202612/v261tbo7cq");
        }
        if(now>=TroveStart && eventCalendar.Any(e=>e.Start>now)){ImGui.Separator();ImGui.TextUnformatted("Upcoming events");}
        DrawCalendarRows(now,true);
        if(calendarNotice.Length>0)ImGui.TextDisabled(calendarNotice);
    }
}
