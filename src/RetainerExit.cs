using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private readonly RetainerExitPolicy bellExit=new();
    private string bellExitName="",bellExitStatus="";
    private DateTimeOffset bellExitPoll;
    private bool recoveringBell;
    private static readonly string[] bellExitWindows=[
        "SelectYesno","JournalAccept","JournalResult","Request","Trade","InputNumeric","CutSceneSelectString",
        "SelectIconString","DifficultySelectYesNo","GrandCompanySupplyReward","ShopExchangeCurrencyDialog",
        "ShopExchangeItemDialog","RetainerTaskAsk","RetainerTaskResult","RetainerCharacter","Bank","Shop",
        "Talk","SelectOk","ContextMenu","ItemSearchHistory","ItemSearchResult","RetainerSell",
        "RetainerSellList","SelectString","RetainerList","InventoryRetainer","InventoryRetainerLarge"];

    private bool AtSummoningBell=>Player.IsLoaded && Conditions[ConditionFlag.OccupiedSummoningBell];

    private string BellExitWindow()
    {
        foreach(var name in bellExitWindows)
            if(VisibleFollowAddon(name))return name;
        return "Waiting for the bell";
    }

    private void ObserveBellExit(DateTimeOffset now,ulong expected=0)
    {
        string window=BellExitWindow();
        if(bellExit.Observe(Player.ContentId,Client.TerritoryType,expected,CurrentRetainerIdentity(),window,now))
        {
            if(bellExit.Retainer!=0 && bellExitName.Length==0)
                bellExitName=ReadSellerRetainers().FirstOrDefault(r=>r.Id==bellExit.Retainer)?.Name??"";
            var who=bellExitName.Length==0?"Summoning bell":bellExitName;
            bellExitStatus=who+" · "+(bellExit.ChangedRetainer?"different retainer · waiting at ":window switch
            {
                "Talk" or "SelectOk"=>"checking retainer dialogue · ",
                "SelectString"=>"looking for Quit · ",
                "RetainerList" or "RetainerSellList"=>"closing ",
                "InventoryRetainer" or "InventoryRetainerLarge"=>"retainer inventory open · ",
                _=>"waiting · "
            })+window;
            RecordTravelPrompt("Leaving summoning bell",new{window,bellExit.Retainer,bellExit.ChangedRetainer,bellExitStatus});
        }
        if(bellExit.Warn(now))
        {
            bellExitStatus="Stalled · "+bellExitStatus;
            RecordTravelPrompt("Bell exit stalled",new{window,bellExit.Retainer,bellExit.Since,bellExitStatus});
            PrintEquinox(bellExitStatus+". Retrying verified exit steps. Check the open window if it stays there.");
        }
    }

    // Re-read the top window on every attempt. Only the departure path calls this,
    // after the normal pause, transaction, travel and competing-work checks.
    private unsafe void AdvanceBellExit(DateTimeOffset now)
    {
        if(!bellExit.SameVisit(Player.ContentId,Client.TerritoryType,AtSummoningBell) ||
            VentureDuty() || retainerAdventure!=null || WorkflowTravelActive())return;
        ulong id=bellExit.Retainer;
        var action=bellExit.Next(now,CurrentRetainerIdentity(),StorageOperationsPending());
        if(action==BellExitAction.Wait || SellerAddon(bellExit.Window)==null)return;
        switch(action)
        {
            case BellExitAction.CloseInventory:
                var agent=AgentRetainer.Instance();
                if(!recoveringBell || !retrievalPort.ContextMatches || BellExitWindow()!=bellExit.Window ||
                    agent==null || !agent->IsAgentActive() || !SellerActive(id) ||
                    !CaptureRetainerBeforeClose() || StorageOperationsPending())return;
                agent->Hide();
                RecordTravelPrompt("Closing interrupted workshop inventory",new{retainer=id,window=bellExit.Window});
                break;
            case BellExitAction.Dialogue:
                var previous=lastRetainerTalk.At;
                WaitForRetainerDialogue(id,closing:true,departure:true);
                if(lastRetainerTalk.At!=previous)
                    RecordTravelPrompt("Advanced retainer dialogue while leaving bell",new{retainer=id,window=bellExit.Window});
                break;
            case BellExitAction.Menu:
                var menu=SellerAddon("SelectString");
                if(menu==null || !RetrieverActive(id))return;
                var choices=TransportChoices(menu);
                var quit=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Addon>().GetRowOrDefault(2383)?.Text.ExtractText();
                int exit=choices.ToList().FindIndex(c=>RetainerMenuPolicy.Matches(c,quit));
                bool farewell=exit>=0;
                if(exit<0)exit=WorkflowLogoutGate.ExitChoice(choices);
                if(exit<0 || FleetChoiceEnabled(menu,exit)!=true)return;
                RecordTravelPrompt("Leaving retainer menu",new{retainer=id,choice=choices[exit]});
                SelectTravelChoice(menu,exit);
                if(farewell)bellExit.SentQuit();
                break;
            case BellExitAction.CloseWindow:
                if(!SellerActive(id))return;
                goto case BellExitAction.CloseList;
            case BellExitAction.CloseList:
                CloseSellerAddon(bellExit.Window);
                break;
        }
        transitionMenuNext=now.AddMilliseconds(450);
    }

    private void EndBellExit()
    {
        recoveringBell=false;
        bellExit.Reset();
        bellExitName=bellExitStatus="";
        bellExitPoll=default;
    }

    // Called from the release of an automated workshop withdrawal only.
    // The normal departure gate still owns all menu and dialogue actions.
    private unsafe void ArmWorkshopBellExit(DateTimeOffset now,ulong expected)
    {
        var agent=AgentRetainer.Instance();
        if(expected==0 || !AtSummoningBell || !retrievalPort.ContextMatches ||
            CurrentRetainerIdentity()!=expected || !SellerActive(expected) ||
            agent==null || !agent->IsAgentActive() ||
            BellExitWindow() is not ("InventoryRetainer" or "InventoryRetainerLarge"))return;
        ObserveBellExit(now,expected);
        if(!bellExit.ArmInventory(Player.ContentId,Client.TerritoryType,AtSummoningBell,expected,CurrentRetainerIdentity(),now))
            return;
        recoveringBell=true;
        bellExitPoll=now.AddMilliseconds(500);
    }

    // A timed-out automated visit may have no remaining owner or upcoming fleet.
    // Bind cleanup to this exact live visit. Manual Stop never arms this path.
    private void RecoverTimedOutBell(VRun run,DateTimeOffset now)
    {
        if(run.Request.AtBell || !AtSummoningBell || run.Owner==0 || Player.ContentId!=run.Owner ||
            Client.TerritoryType!=run.Territory || run.Stage is <VStage.List or >VStage.Leave)return;
        ulong expected=run.Posting?.Retainer.Id ?? (run.Stage==VStage.Leave?run.ExitRetainer:run.Retainer);
        if(expected==0 || expected!=CurrentRetainerIdentity())return;
        ObserveBellExit(now,expected);
        recoveringBell=true;
    }

    private void TickBellExit(DateTimeOffset now)
    {
        if(!bellExit.Active)return;
        if(!bellExit.SameVisit(Player.ContentId,Client.TerritoryType,AtSummoningBell) ||
            Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] ||
            Conditions[ConditionFlag.LoggingOut])
        {
            RecordTravelPrompt("Bell exit ended",new{bellExit.Retainer,occupied=AtSummoningBell});
            EndBellExit();
            return;
        }
        if(!recoveringBell || now<bellExitPoll)return;
        if(ventureRun!=null || sellerRun.Running || retainerAdventure!=null || organizeRunning ||
            retrievalRun.Running || retainerGilRunning || chestRunning || localStorageRunning)
        {
            EndBellExit();
            return;
        }
        bellExitPoll=now.AddMilliseconds(350);
        WorkflowWait(now,leaveBell:true);
    }
}
