using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private readonly RoutineStoryGate routineStory=new();
    private DateTimeOffset nextRoutineStoryCheck;
    private bool routineEscape;

    // Explicit live owners only. Never derive permission from the indicator,
    // a saved queue, a timer, pending login, a watcher or FollowThem.
    private object? RoutineStoryOwner()
    {
        if(faulted || routineConnection is {Active:true} || !Player.IsLoaded || Player.ContentId==0 || character!=Player.ContentId ||
            independentUserPaused || helperPermission.Active || helperReplaying || helperTextAdvanceOwned ||
            nativeEventActive || independentQuestId!=0 || workshopSceneArmed || fleetSceneArmed ||
            nativeEventEscapeScene.Length!=0 || workshopEscapeActive || sellerRun is {Running:true,Paused:true})
            return null;
        if(ventureRun is {} v && v.Stage!=VStage.WaitFleet)
            return v.Owner==Player.ContentId && v.Stage is not (VStage.Switch or VStage.Prepare or VStage.Unlock) &&
                v.TimingHold is not ("Manual movement" or "Current task" or "Artisan") ? v : null;
        if(fleetRun is {} f)return f.Owner==Player.ContentId?f:null;
        if(workshopRunning && workshopActive is {} queue)
            return queue.Character==Player.ContentId && queue.World==Player.CurrentWorld.RowId?queue:null;
        if(frameRun!=null)return frameRun;
        if(gardenCareRun is {Running:true} care)return care;
        if(gardenAutoPlantPlan!=null)return gardenAutoPlantPlan;
        if(gardenHousePlant!=null)return gardenHousePlant;
        if(gardenHouseHarvest!=null)return gardenHouseHarvest;
        if(gardenTendRoute!=null)return gardenTendRoute;
        if(rewardRun!=null)return rewardRun;
        if(keyboundBuying)return "reward purchase";
        if(retainerAdventure!=null)return retainerAdventure;
        if(organizeRunning)return organizeMoves;
        if(chestRunning)return "chest";
        if(retainerGilRunning)return "retainer gil";
        if(gearRouting)return "gear";
        if(armoireRunning)return "armoire";
        if(retrievalRun.Running)return retrievalRun;
        if(sellerRun.Running)return sellerRun;
        if(itemTrade.Running)return itemTrade;
        if(gilTrade.Running)return gilTrade;
        if(houseEntryRun!=null)return houseEntryRun;
        if(estateTrip!=null)return estateTrip;
        if(nativeHousingTrip!=null)return nativeHousingTrip;
        if(nativeWorldTrip!=null)return nativeWorldTrip;
        if(nativeAethernetTrip!=null)return nativeAethernetTrip;
        if(shoppingTravel!=null)return shoppingTravel;
        if(estateHomeReturn!=null)return estateHomeReturn;
        if(bringTrip!=null)return bringTrip;
        if(goSeeHomeTrip!=null)return goSeeHomeTrip;
        if(goSeeFriendTrip!=null)return goSeeFriendTrip;
        if(workshopJourney!=null)return workshopJourney;
        if(workshopReturn!=null)return workshopReturn;
        if(deliveryRun.Length>0 && (deliveryReturning ||
            deliverySessions.Any(s=>s.Id==deliveryRun && !s.Paused && !s.Stopped &&
                s.Status is not ("paused" or "complete" or "stopped"))))return deliveryRun;
        return null;
    }

    private bool RoutineStorySafe()=>!Conditions[ConditionFlag.BetweenAreas] && !Conditions[ConditionFlag.BetweenAreas51] &&
        !Conditions[ConditionFlag.LoggingOut] && !Conditions[ConditionFlag.InCombat] &&
        !Conditions[ConditionFlag.BoundByDuty] && !Conditions[ConditionFlag.Unconscious] &&
        !Conditions[ConditionFlag.TradeOpen] && !Conditions[ConditionFlag.Crafting] && !Conditions[ConditionFlag.Gathering];

    // OccupiedInCutSceneEvent alone also describes conversations. Only pulse
    // Escape in an actual movie. A native skip menu can still identify itself.
    private bool RoutineMovie=>Conditions[ConditionFlag.WatchingCutscene] || Conditions[ConditionFlag.WatchingCutscene78];
    private static readonly string[] RoutineOtherWindows=["SystemMenu","RetainerList","RetainerSell","RetainerSellList",
        "Bank","Trade","Shop","ShopExchangeCurrency","GrandCompanySupplyList","InputString","SelectYesnoCount"];
    private bool RoutineStoryBlocked(bool skipMenu)
    {
        if(FollowStopTextEntryActive())return true;
        foreach(var name in VentureWindows)
            if(name!="Talk" && !(skipMenu && name=="SelectString") && VisibleFollowAddon(name))return true;
        foreach(var name in RoutineOtherWindows)if(VisibleFollowAddon(name))return true;
        return false;
    }

    private bool RoutineOwnerMatches()=>RoutineStoryOwner() is {} owner && routineStory.Matches(owner,Player.ContentId,
        Player.CurrentWorld.RowId,Client.TerritoryType);
    private bool RoutineCanPulse()=>RoutineMovie && RoutineStorySafe() && RoutineOwnerMatches() &&
        !routineStory.Confirmed && !AtSummoningBell && !RoutineStoryBlocked(false);
    private bool RoutineEscapeAllowed(DateTimeOffset now)
    {
        try{return now<helperNativeEscapeUntil && RoutineCanPulse();}
        catch{return false;} // Native input hook. Fall back to the original input.
    }

    private unsafe void OpenRoutineSkip()
    {
        if(helperNativeEscapeUntil!=default || !RoutineCanPulse())return;
        try
        {
            helperEscapeDownHook??=Interop.HookFromAddress<FollowInputRead>(InputData.MemberFunctionPointers.IsInputIdDown,ReadHelperEscapeDown);
            helperEscapePressedHook??=Interop.HookFromAddress<FollowInputRead>(InputData.MemberFunctionPointers.IsInputIdPressed,ReadHelperEscapePressed);
            if(!helperEscapeDownHook.IsEnabled)helperEscapeDownHook.Enable();
            if(!helperEscapePressedHook.IsEnabled)helperEscapePressedHook.Enable();
            if(!RoutineCanPulse()){EndHelperNativeEscape();return;}
            helperNativeEscapeReads=0;
            helperNativeEscapeUntil=routineStory.Escape.Armed(DateTimeOffset.UtcNow);
            routineEscape=true;
        }
        catch(Exception ex)
        {
            EndHelperNativeEscape();
            routineStory.Escape.Failed(DateTimeOffset.UtcNow,MovementRetry.IsAllocationFailure(ex));
            Log.Debug(ex,"Automation cutscene skip unavailable");
        }
    }

    private unsafe bool RoutineTalkLine(out string key,out string text)
    {
        key=text="";
        var talk=SellerAddon("Talk");
        if(talk==null || !talk->IsVisible || !talk->IsReady || talk->AtkValues==null || talk->AtkValuesCount<2)return false;
        var line=talk->AtkValues[0];
        var speaker=talk->AtkValues[1];
        int type=(int)speaker.Type&15;
        if(((int)line.Type&15) is not (8 or 10) || type is not (0 or 1 or 8 or 10))return false;
        text=RetainerMenuPolicy.Plain(TravelMenuText(line.String.Value));
        if(text.Length==0)return false;
        var who=type is 8 or 10?TravelMenuText(speaker.String.Value):null;
        if(AtSummoningBell || ventureRun is {Stage:>=VStage.Open and <=VStage.Close})
        {
            // Only unvoiced pages for the selected retainer of this exact
            // venture visit. Greetings, exit and other bell work stay local.
            if(!string.IsNullOrWhiteSpace(who) || ventureRun is not {} v ||
                v.Stage is not (>=VStage.Menu and <=VStage.Close) || v.Request.Action!=SupplyAction.Normal ||
                v.Equipment!=null || v.Territory!=Client.TerritoryType || v.Row==null ||
                v.Owner!=Player.ContentId || Player.CurrentWorld.RowId!=Player.HomeWorld.RowId)return false;
            var rm=RetainerManager.Instance();
            if(rm==null || !rm->IsReady)return false;
            var active=rm->GetActiveRetainer();
            if(active==null || !active->Available || active->ClassJob==0 || active->ClassJob!=v.Row.Job ||
                !RetainerMenuPolicy.TalkOwner(v.Retainer,rm->LastSelectedRetainerId,active->RetainerId,AtSummoningBell,false))return false;
            // Only a positively identified informational tutorial may bypass
            // a busy-game hold. Menu and report actions stay with VentureBell.
            if(!RetainerMenuPolicy.QuickTutorial(active->ClassJob,v.Row.Job,text,RetainerPageText()))return false;
            key=v.Retainer+"|"+text;
        }
        else
        {
            if(ventureRun is {} run && run.Stage!=VStage.WaitFleet &&
                !VentureStepHandles(run,"Talk") && !WorkflowTravelActive())return false;
            key=who+"|"+text;
        }
        return true;
    }

    private unsafe void TickRoutineStory(DateTimeOffset now)
    {
        nextRoutineStoryCheck=now.AddMilliseconds(125);
        var run=RoutineStoryOwner();
        if(run==null || !RoutineStorySafe())
        {
            if(routineEscape)EndHelperNativeEscape();
            if(routineStory.Active)routineStory.Reset();
            return;
        }
        bool talk=VisibleFollowAddon("Talk");
        bool scene=RoutineMovie || HelperInCutscene() && VisibleFollowAddon("SelectString") &&
            TryHelperSkipMenu(out _,out _,out _);
        if(routineEscape && (!scene || !RoutineEscapeAllowed(now)))EndHelperNativeEscape();
        if(!routineStory.Observe(run,Player.ContentId,Player.CurrentWorld.RowId,Client.TerritoryType,talk,scene,now))return;
        if(scene && !AtSummoningBell)
        {
            if(routineStory.Confirmed)return;
            if(TryHelperSkipMenu(out var menu,out _,out _))
            {
                if(routineEscape)EndHelperNativeEscape();
                if(RoutineStoryBlocked(true) || !RoutineOwnerMatches())return;
                var list=((AddonSelectString*)menu)->PopupMenu.PopupMenu.List;
                bool ready=list!=null && list->ListLength==2 && list->IsItemInteractionEnabled && !list->GetItemDisabledState(0);
                if(!routineStory.Confirm(true,ready))return;
                helperReplaying=true;
                try{list->DispatchItemEvent(0,AtkEventType.ListItemClick);}
                finally{helperReplaying=false;}
                RecordTravelPrompt("Automation cutscene skip selected",new{attempts=routineStory.Escape.Pulses});
                return;
            }
            if(routineEscape)return;
            if(routineStory.CanOpen(now)){OpenRoutineSkip();return;}
            if(routineStory.Escape.Pulses is 1 or 2 && routineStory.Escape.Failures==0)return;
        }
        if(!talk || RoutineStoryBlocked(false) || !RoutineTalkLine(out var key,out var text))
        {routineStory.HoldPage(now);return;}
        if(!routineStory.Advance(key,false,now,lastRoutineTalkClick) || !RoutineOwnerMatches())return;
        if(ClickVisibleTalk())
        {
            RecordTravelPrompt("Automation advanced dialogue",new{bell=AtSummoningBell,scene,stage=ventureRun?.Stage.ToString()});
            if(AtSummoningBell && ventureRun is {} v)
            {
                lastRetainerTalk=(Player.ContentId,v.Retainer,text,now);
                v.Deadline=RetainerMenuPolicy.TutorialDeadline(v.Started,v.Deadline,now,v.TutorialPages,text);
            }
        }
    }
}
