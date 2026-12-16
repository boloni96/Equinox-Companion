using System.Numerics;
namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Keep the clicked object separate from the walking target. Navigation
    // releases the latter as soon as the player enters interaction range.
    private sealed class GuildContact(string run,uint territory,ulong actor,uint npc,string name,DateTimeOffset started)
    {
        public readonly string Run=run,Name=name;
        public readonly uint Territory=territory,Npc=npc;
        public readonly ulong Actor=actor;
        public readonly DateTimeOffset Started=started;
        public DateTimeOffset Last=started,QuietSince;
        public uint Event,Source;
        public string Reported="";
        public HashSet<string>? Lines;
    }
    private GuildContact? guildContact;

    private HashSet<string> ReadGuildLines(uint quest,uint intro)
    {
        var lines=new HashSet<string>(StringComparer.Ordinal);
        foreach(uint id in new[]{quest,intro}.Distinct())
        {
            try
            {
                var q=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRowOrDefault(65536+id);
                if(!q.HasValue)continue;
                var sheet=DataManager.GetExcelSheet<NativeEventQuestText>(name:$"quest/{id/100:000}/{q.Value.Id}");
                foreach(var row in sheet)
                {
                    string text=HelperCanonical(row.PlainText);
                    if(text.Length>=12)lines.Add(text);
                }
            }
            catch(Exception e){Log.Debug(e,"Guild dialogue text unavailable");}
        }
        return lines;
    }

    private bool GuildPageBlocked()=>HelperCutsceneReplayPolicy.BlockingAddons.Any(VisibleFollowAddon) ||
        VisibleFollowAddon("SelectOk") || VisibleFollowAddon("Request") || VisibleFollowAddon("InputNumeric") ||
        VisibleFollowAddon("SystemMenu") || HelperSoloDutyVisible() || HelperReplayPromptVisible() ||
        HelperInCutscene() || independentTravelOwned || WorkflowTravelActive();

    private unsafe bool AdvanceGuildPage(VentureQuestVisit visit,DateTimeOffset now)
    {
        if(guildContact is not {} c || c.Run!=independentQuestRun || c.Territory!=Client.TerritoryType ||
            now-c.Started>TimeSpan.FromMinutes(2) || c.Actor==0 || c.Npc==0 || c.Npc!=independentNpc ||
            !independentStepSent && !independentSceneSeen || !VisibleFollowAddon("Talk") ||
            Objects.LocalPlayer is not {} self)return false;
        var last=independentActionAt>c.Last?independentActionAt:c.Last;
        if(now-last<TimeSpan.FromMilliseconds(750))return true;
        if(now-last>TimeSpan.FromSeconds(30))return false;
        var target=Targets.Target;
        if(target!=null && (target.GameObjectId!=c.Actor || target.BaseId!=c.Npc))return false;
        var actor=target??Objects.FirstOrDefault(x=>x.GameObjectId==c.Actor && x.BaseId==c.Npc);
        if(actor==null || Vector3.Distance(self.Position,actor.Position)>6)return false;
        var talk=KeyboundAddon("Talk");
        if(talk==null || !talk->IsVisible || !talk->IsReady || talk->AtkValues==null || talk->AtkValuesCount<2)return false;
        var page=talk->AtkValues[0];var speaker=talk->AtkValues[1];
        if(((int)page.Type&15) is not (8 or 10) || ((int)speaker.Type&15) is not (0 or 1 or 8 or 10))return false;
        var line=TravelMenuText(page.String.Value)?.Trim()??"";
        if(line.Length is 0 or >4000)return false;
        string name=((int)speaker.Type&15) is 8 or 10?(TravelMenuText(speaker.String.Value)??"").Trim():"";
        var (intro,join)=VentureUnlockPolicy.Guild(visit.Guild);
        bool localized=name.Length==0 && (c.Lines??=ReadGuildLines(visit.Quest,intro)).Contains(HelperCanonical(line));
        if(!IndependentDialoguePolicy.GuildPage(visit.Quest,intro,join,c.Npc,c.Event,c.Source,
            target!=null,name.Length!=0,string.Equals(name,c.Name,StringComparison.OrdinalIgnoreCase),
            localized,GuildPageBlocked(),(now-last).TotalSeconds))return false;
        helperReplaying=true;
        try{if(!ClickVisibleTalk())return false;}finally{helperReplaying=false;}
        independentActionAt=c.Last=now;c.QuietSince=default;
        questToolsStatus="Advancing guild dialogue · "+c.Name;
        TraceGuildWindow("guild-talk-advanced","Talk",c);
        return true;
    }

    private void TraceGuildWindow(string action,string addon,GuildContact c)
    {
        var key=$"{action}/{addon}/{c.Event}/{c.Source}";
        if(c.Reported==key)return;
        c.Reported=key;
        TraceKeyboundRun(independentQuestRun,action,
            $"Quest {independentQuestId}, NPC {c.Npc}, window {addon}, event {c.Event}, source {c.Source}",
            "companion-quest",false);
    }

    private void NoteGuildWindow()
    {
        if(guildContact is not {} c || c.Run!=independentQuestRun)return;
        string addon=HelperCutsceneReplayPolicy.BlockingAddons.FirstOrDefault(VisibleFollowAddon)??
            (VisibleFollowAddon("SelectOk")?"SelectOk":VisibleFollowAddon("Talk")?"Talk":"Other");
        TraceGuildWindow("guild-window-wait",addon,c);
        questToolsStatus+=" · "+addon+" · "+c.Name;
    }

    // A journal completion can arrive between two pages, just before the
    // receptionist offers the next quest. Wait for a quiet interval. Never
    // send a second interaction while the original conversation is visible.
    private bool WaitForGuildClose(DateTimeOffset now)
    {
        if(guildContact is not {} c || c.Run!=independentQuestRun)return false;
        if(QuestConversationVisible() || VisibleFollowAddon("SelectOk") || VisibleFollowAddon("SelectYesno"))
        {
            c.QuietSince=default;
            questToolsStatus="Finishing guild conversation";
            NoteGuildWindow();
            return true;
        }
        if(c.QuietSince==default)c.QuietSince=now;
        if(now-c.QuietSince>=TimeSpan.FromSeconds(1.5))return false;
        questToolsStatus="Waiting for guild dialogue to finish";
        return true;
    }
}
