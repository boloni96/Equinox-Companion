using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private static unsafe bool BurningWallSurveyVisible(){
        var framework=FFXIVClientStructs.FFXIV.Client.Game.Event.EventFramework.Instance();
        if(framework==null)return false;
        foreach(var task in framework->EventSceneModule.TaskManager.Tasks)
            if(task.Value!=null&&task.Value->Type==FFXIVClientStructs.FFXIV.Client.Game.Event.EventSceneTaskType.Snipe)return true;
        return false;
    }
    private string nativeEventSceneIdentity="",nativeEventSkipAttempt="",nativeEventSkipConfirmed="",nativeEventEscapeScene="";
    private int nativeEventSkipPulses;
    private DateTimeOffset nativeEventSkipLastPulse;
    private bool questCutsceneIsEvent;
    private string CurrentQuestScene=>questCutsceneIsEvent?nativeEventSceneIdentity:independentQuestSceneIdentity;
    private bool CurrentQuestSceneOwned=>Player.IsLoaded&&(questCutsceneIsEvent
        ?nativeEventActive&&nativeEventSceneOwned&&Player.ContentId==nativeEventCharacter
        :independentQuestId!=0&&independentScene&&Player.ContentId==independentQuestCharacter);
    private void ResetQuestCutscene(){
        nativeEventEscapeScene="";EndHelperNativeEscape();
        nativeEventSkipAttempt=nativeEventSkipConfirmed="";nativeEventSkipPulses=0;nativeEventSkipLastPulse=default;
    }
    private void QuestSceneStatus(string text){if(questCutsceneIsEvent)nativeEventStatus=text;else questToolsStatus=text;}
    private void TraceQuestScene(string kind,string text)=>TraceKeyboundRun(questCutsceneIsEvent?keyboundAccountRun:independentQuestRun,kind,text,questCutsceneIsEvent?"event-quest":"companion-quest",false);
    private bool NativeEventEscapeAllowed(int inputId)=>HelperNativeSkipPolicy.Escape(
        CurrentQuestSceneOwned,
        nativeEventEscapeScene.Length>0,HelperInCutscene(),nativeEventEscapeScene,CurrentQuestScene,
        inputId,DateTimeOffset.UtcNow,helperNativeEscapeUntil);
    private bool UpdateNativeEventCutscene(DateTimeOffset now)=>UpdateOwnedQuestCutscene(now,true,()=>NativeEventDialogue(now));
    private unsafe bool UpdateOwnedQuestCutscene(DateTimeOffset now,bool eventRunner,Func<bool> dialogue){
        if(questCutsceneIsEvent!=eventRunner){ResetQuestCutscene();questCutsceneIsEvent=eventRunner;}
        var inScene=HelperInCutscene();var scene=CurrentQuestScene;
        if(!CurrentQuestSceneOwned||scene.Length==0){
            if(inScene)QuestSceneStatus("Cutscene · waiting for verified quest scene identity");
            return inScene;
        }
        if(TryHelperSkipMenu(out var menu,out _,out _)){
            if(nativeEventSkipConfirmed==scene)return true;
            var list=((AddonSelectString*)menu)->PopupMenu.PopupMenu.List;
            if(list==null||list->ListLength!=2||!list->IsItemInteractionEnabled||list->GetItemDisabledState(0))return true;
            nativeEventEscapeScene="";EndHelperNativeEscape();nativeEventSkipConfirmed=scene;
            helperReplaying=true;
            try{list->DispatchItemEvent(0,AtkEventType.ListItemClick);}finally{helperReplaying=false;}
            QuestSceneStatus("Skipping verified quest cutscene · waiting for the next step");
            TraceQuestScene("quest-cutscene-skip",scene);return true;
        }
        if(!inScene){
            if(nativeEventSkipAttempt.Length>0||nativeEventSkipConfirmed.Length>0)ResetQuestCutscene();
            return false;
        }
        if(nativeEventSkipAttempt!=scene){nativeEventSkipPulses=0;nativeEventSkipLastPulse=default;}
        if(HelperCutsceneReplayPolicy.BlockingAddons.Any(VisibleFollowAddon)){
            QuestSceneStatus("Quest scene · waiting for the open choice or confirmation");
            return dialogue();
        }
        if(WaitingOnTextEntry(now,ChatWait.QuestScene)){QuestSceneStatus("Quest cutscene · waiting for text entry to close");return true;}
        // A dialogue-only event can become skippable later without changing its scene ID.
        if(nativeEventSkipPulses>=3&&now-nativeEventSkipLastPulse>=TimeSpan.FromSeconds(12)&&
            (Conditions[Dalamud.Game.ClientState.Conditions.ConditionFlag.WatchingCutscene]||
             Conditions[Dalamud.Game.ClientState.Conditions.ConditionFlag.WatchingCutscene78]))nativeEventSkipPulses=0;
        QuestSceneStatus(nativeEventSkipPulses>=3?"Waiting for the next cutscene or dialogue cue":"Checking for the cutscene skip prompt");
        if(nativeEventSkipConfirmed==scene||!EventCutsceneRetry.Ready(nativeEventSkipPulses,now,nativeEventSkipLastPulse)){
            // Some event scenes are dialogue-only or unskippable. Keep their owned Talk advancing.
            if(VisibleFollowAddon("Talk"))dialogue();
            return true;
        }
        try{
            helperEscapeDownHook??=Interop.HookFromAddress<FollowInputRead>(InputData.MemberFunctionPointers.IsInputIdDown,ReadHelperEscapeDown);
            helperEscapePressedHook??=Interop.HookFromAddress<FollowInputRead>(InputData.MemberFunctionPointers.IsInputIdPressed,ReadHelperEscapePressed);
            nativeEventSkipAttempt=nativeEventEscapeScene=scene;
            nativeEventSkipPulses++;nativeEventSkipLastPulse=now;
            helperNativeEscapeReads=0;helperNativeEscapeUntil=now.AddMilliseconds(250);
            TraceQuestScene("quest-cutscene-escape",$"{scene}; attempt {nativeEventSkipPulses}");
            if(!helperEscapeDownHook.IsEnabled)helperEscapeDownHook.Enable();
            if(!helperEscapePressedHook.IsEnabled)helperEscapePressedHook.Enable();
        }catch(Exception e){nativeEventEscapeScene="";EndHelperNativeEscape();QuestSceneStatus("Cutscene skip unavailable · let it finish or skip manually");Log.Debug(e,"Quest cutscene input");}
        return true;
    }
}
