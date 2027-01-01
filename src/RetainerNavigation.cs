using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private sealed record RetainerNavigationEntry(DateTimeOffset At,ulong Retainer,string State);
    private readonly Queue<RetainerNavigationEntry> retainerNavigation=[];
    private void TraceRetainerNavigation(string state){var id=CurrentRetainerIdentity();if(retainerNavigation.LastOrDefault() is {} last&&last.Retainer==id&&last.State==state)return;retainerNavigation.Enqueue(new(DateTimeOffset.UtcNow,id,state));while(retainerNavigation.Count>60)retainerNavigation.Dequeue();}
    private static unsafe ulong CurrentRetainerIdentity(){var rm=RetainerManager.Instance();return rm==null?0:rm->LastSelectedRetainerId;}
    private Dictionary<string,string>? retainerPageText;
    private DateTimeOffset retryRetainerPageText;
    private IReadOnlyDictionary<string,string> RetainerPageText()
    {
        var now=DateTimeOffset.UtcNow;
        if(retainerPageText!=null && (retainerPageText.Count>0 || now<retryRetainerPageText))return retainerPageText;
        retryRetainerPageText=now.AddSeconds(5);
        retainerPageText=new();
        const string prefix="TEXT_CMNDEFRETAINERCALL_00010_";
        try
        {
            var sheet=DataManager.GetExcelSheet<NativeEventQuestText>(name:"custom/000/CmnDefRetainerCall_00010");
            foreach(var row in sheet)
            {
                string key=row.Key;
                if(key.StartsWith(prefix,StringComparison.Ordinal))retainerPageText[key[prefix.Length..]]=row.PlainText;
            }
        }
        catch(Exception ex){retainerPageText.Clear();Log.Debug(ex,"Retainer tutorial text unavailable");}
        return retainerPageText;
    }

    private (ulong Owner,ulong Retainer,string Text,DateTimeOffset At) lastRetainerTalk;
    // A visible message owns this tick, including while waiting for identity or
    // handling an unknown message. Never fall through to a menu action behind it.
    private unsafe bool WaitForRetainerDialogue(ulong id,RetainerPage page=RetainerPage.Menu,int chosen=0,bool closing=false,bool departure=false)
    {
        var talk=SellerAddon("Talk");
        var ok=(AddonSelectOk*)SellerAddon("SelectOk");
        if(talk==null && ok==null)return VisibleFollowAddon("Talk") || VisibleFollowAddon("SelectOk");
        var rm=RetainerManager.Instance();
        if(!Player.IsLoaded || Player.ContentId==0 || rm==null || !rm->IsReady)return true;
        var active=rm->GetActiveRetainer();
        bool bell=Conditions[ConditionFlag.OccupiedSummoningBell];
        bool blocked=VisibleFollowAddon("RetainerList") || VisibleFollowAddon("SelectYesno") ||
            (VisibleFollowAddon("Talk") && VisibleFollowAddon("SelectOk")) || VisibleFollowAddon("SelectString") || VisibleFollowAddon("SelectIconString") ||
            VisibleFollowAddon("RetainerSell") || VisibleFollowAddon("Bank") || VisibleFollowAddon("Shop") ||
            VisibleFollowAddon("RetainerTaskAsk") || VisibleFollowAddon("InputNumeric") ||
            VisibleFollowAddon("Request") || VisibleFollowAddon("Trade") || VisibleFollowAddon("ContextMenu");
        if(departure && (VisibleFollowAddon("RetainerSellList") || VisibleFollowAddon("RetainerTaskResult") ||
            VisibleFollowAddon("ItemSearchHistory") || VisibleFollowAddon("ItemSearchResult") ||
            VisibleFollowAddon("RetainerCharacter") || VisibleFollowAddon("Talk") && VisibleFollowAddon("SelectOk")))return true;
        ulong activeId=active==null?0:active->RetainerId;
        bool verified=active!=null && active->Available &&
            RetainerMenuPolicy.TalkOwner(id,rm->LastSelectedRetainerId,activeId,bell,blocked);
        if(!verified && !(departure && bellExit.QuitSent && talk!=null && ok==null && !blocked))
        {
            TraceRetainerNavigation($"Waiting for retainer message · {page} · "+(blocked?"another window is open":"checking identity"));
            return true;
        }
        string? who=null;
        string text;
        if(ok!=null)
        {
            if(ok->PromptText==null)return true;
            text=RetainerMenuPolicy.Plain(TravelMenuText(ok->PromptText->NodeText.StringPtr));
        }
        else
        {
            if(talk==null || talk->AtkValues==null || talk->AtkValuesCount<2)return true;
            var speaker=talk->AtkValues[1];
            int type=(int)speaker.Type&15;
            var message=talk->AtkValues[0];
            if(type is not (0 or 1 or 8 or 10) || ((int)message.Type&15) is not (8 or 10))return true;
            who=type is 8 or 10?TravelMenuText(speaker.String.Value):null;
            text=RetainerMenuPolicy.Plain(TravelMenuText(message.String.Value));
        }
        if(text.Length==0)return true;
        string name=verified?active->NameString:bellExitName;
        if(string.IsNullOrWhiteSpace(name))return true;
        bool named=!string.IsNullOrWhiteSpace(who);
        if(named)
        {
            // Only the selected retainer's greeting, farewell or venture response.
            if(who!=name || !(verified && SellerActive(id) ||
                departure && id==bellExit.Retainer && bellExit.Farewell(Player.ContentId,Client.TerritoryType,
                    bell,rm->LastSelectedRetainerId,activeId,blocked,bellExitName,who)))return true;
        }
        else
        {
            if(!verified)return true;
            string title=page==RetainerPage.ClassResult && chosen>0?
                DataManager.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>().GetRowOrDefault((uint)chosen)?.Name.ExtractText()??"":"";
            bool reminder=active->ClassJob!=0 &&
                RetainerMenuPolicy.AdvancedJobNotice(id,rm->LastSelectedRetainerId,active->RetainerId,bell,blocked,who,text);
            if(!reminder && !RetainerMenuPolicy.Information(page,active->ClassJob,chosen,name,title,text,RetainerPageText(),talk:ok==null))
            {
                TraceRetainerNavigation($"Waiting for unrecognized {(ok!=null?"SelectOk":"Talk")} · {page} · "+text[..Math.Min(180,text.Length)]);
                return true;
            }
        }
        var now=DateTimeOffset.UtcNow;
        if(lastRetainerTalk.Owner==Player.ContentId && lastRetainerTalk.Retainer==id &&
            now-lastRetainerTalk.At<TimeSpan.FromMilliseconds(lastRetainerTalk.Text==text?1200:450))return true;
        if(ok!=null ? VentureClick(&ok->AtkUnitBase,ok->OkButton) : ClickVisibleTalk())
        {
            lastRetainerTalk=(Player.ContentId,id,text,now);
            if(!named)
            {
                TraceRetainerNavigation($"Retainer dialogue advanced · {(closing?"Closing":page.ToString())} · "+text[..Math.Min(140,text.Length)]);
                if(ventureRun is {} run && run.Owner==Player.ContentId && run.Retainer==id &&
                    run.Stage is >=VStage.Report and <=VStage.Close && run.Equipment==null &&
                    page is RetainerPage.VentureMenu or RetainerPage.VentureReturn or RetainerPage.VentureSent)
                    run.Deadline=RetainerMenuPolicy.TutorialDeadline(run.Started,run.Deadline,now,run.TutorialPages,text);
            }
        }
        return true;
    }
    private static unsafe bool RetrieverActive(ulong id)
    {
        if(SellerActive(id))return true;
        var rm=RetainerManager.Instance();
        if(id==0||rm==null||!rm->IsReady||rm->LastSelectedRetainerId!=id||!Conditions[ConditionFlag.OccupiedSummoningBell]||SellerAddon("RetainerList")!=null)return false;
        var current=rm->GetActiveRetainer();if(current==null||current->RetainerId!=id)return false;
        var menu=(AddonSelectString*)SellerAddon("SelectString");if(menu==null)return false;
        var entries=new List<string>();for(var i=0;i<Math.Min(20,(int)menu->PopupMenu.PopupMenu.EntryCount);i++)entries.Add(TravelMenuText(menu->PopupMenu.PopupMenu.EntryNames[i].Value)??"");
        var sheet=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Addon>();
        // Inventory ownership may not be populated until inventory is opened. Verify
        // the selected native retainer and both distinctive menu actions instead.
        return RetainerMenuPolicy.SelectedMenu(id,rm->LastSelectedRetainerId,current->RetainerId,true,entries,sheet.GetRow(2378).Text.ExtractText(),sheet.GetRow(2379).Text.ExtractText());
    }
}
