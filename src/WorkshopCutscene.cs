using FFXIVClientStructs.FFXIV.Client.System.Input;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private readonly WorkshopSceneReturn workshopSceneReturn=new();
    private WorkshopProductionScene? workshopProductionScene;
    private bool fleetSceneArmed;
    private bool workshopSceneArmed,workshopEscapeActive,workshopSkipConfirmed;
    private string workshopScene="";
    private readonly WorkshopEscapeRetry workshopEscapeRetry=new();
    private void ResetWorkshopCutscene()
    {
        if(workshopEscapeActive){workshopEscapeActive=false;EndHelperNativeEscape();}
        workshopSceneReturn.Reset();
        workshopProductionScene=null;
        workshopEscapeRetry.Reset();
        fleetSceneArmed=workshopSceneArmed=workshopSkipConfirmed=false;workshopScene="";
    }
    private bool FleetDepartureSceneOwned => fleetSceneArmed && fleetRun is { Step: FleetStep.Receipt } run &&
        Player.IsLoaded && Player.ContentId == run.Owner && run.DepartureTerritory == Client.TerritoryType;

    // A voyage movie can run without a quest scene ID. The dispatch receipt
    // owns this interval until the movie returns or the recorded departure settles.
    private string WorkshopSceneIdentity()
    {
        if(FleetDepartureSceneOwned)return "submarine departure";
        if(!workshopRunning||!workshopQueueRun||!workshopSceneArmed||workshopStage!=WorkshopStage.MenuTransition||
            workshopActive==null||!Player.IsLoaded||Player.ContentId!=workshopActive.Character||
            Player.CurrentWorld.RowId!=workshopActive.World||Conditions[ConditionFlag.BetweenAreas]||
            Conditions[ConditionFlag.BetweenAreas51])return "";
        var native=HelperScene();
        if(native.Length>0||!helperSceneHookFailed)return native;
        return workshopProductionScene?.Identity(workshopActive,workshopBefore,Client.TerritoryType,DateTimeOffset.UtcNow)??"";
    }

    private void SceneStatus(string message)
    {
        if (fleetSceneArmed) fleetMessage = message;
        else workshopStatus = message;
    }

    private bool WorkshopEscapeAllowed(int id)=>id==3&&HelperNativeSkipPolicy.Escape(
        FleetDepartureSceneOwned || workshopRunning&&workshopQueueRun&&workshopSceneArmed&&workshopActive!=null&&Player.IsLoaded&&Player.ContentId==workshopActive.Character&&Player.CurrentWorld.RowId==workshopActive.World,
        workshopEscapeActive,HelperInCutscene(),workshopScene,WorkshopSceneIdentity(),id,DateTimeOffset.UtcNow,helperNativeEscapeUntil);
    private unsafe bool TickWorkshopCutscene(DateTimeOffset now)
    {
        var departure = FleetDepartureSceneOwned;
        if(!workshopSceneArmed && !departure)return false;
        var inScene=HelperInCutscene();
        var returned=workshopSceneReturn.Observe(inScene,Conditions[ConditionFlag.BetweenAreas]||Conditions[ConditionFlag.BetweenAreas51],now);
        if(!inScene){
            if(!workshopSceneReturn.Seen)return false;
            // Release synthetic Escape immediately, even during the return debounce.
            if(workshopEscapeActive){workshopEscapeActive=false;EndHelperNativeEscape();}
            if (departure) fleetRun!.Deadline = now.AddSeconds(45); else workshopDeadline=now.AddSeconds(45);
            if(!returned)return true;
            RecordTravelPrompt(departure ? "Submarine departure scene returned" : "Workshop production scene returned",new{
                scene=workshopScene,skipped=workshopSkipConfirmed,project=workshopBefore?.ItemId,
                observerUnavailable=helperSceneHookFailed,attempts=workshopEscapeRetry.Pulses,
                setupFailures=workshopEscapeRetry.Failures,lastReads=workshopEscapeRetry.Pulses==0?0:helperNativeEscapeReads});
            ResetWorkshopCutscene();
            if(!departure && workshopStage==WorkshopStage.MenuTransition){
                workshopMenuBefore="";workshopInteraction=default;
                workshopNext=now.AddSeconds(2);
                WorkshopTransition(WorkshopStage.Browse,"Waiting for the workshop to finish progressing the project",now);
                return true;
            }
            return false;
        }
        if (departure) fleetRun!.Deadline = now.AddSeconds(45); else workshopDeadline=now.AddSeconds(45);
        var scene=WorkshopSceneIdentity();if(scene.Length==0)return true;
        if(workshopScene.Length==0){
            workshopScene=scene;
            if(!departure)RecordTravelPrompt("Workshop production scene detected",new{scene,observerUnavailable=helperSceneHookFailed,project=workshopBefore?.ItemId});
        }
        if(scene!=workshopScene)return true;
        if(TryHelperSkipMenu(out var menu,out _,out _)){
            if(workshopSkipConfirmed)return true;
            var list=((AddonSelectString*)menu)->PopupMenu.PopupMenu.List;
            if(list==null||list->ListLength!=2||!list->IsItemInteractionEnabled||list->GetItemDisabledState(0))return true;
            if(workshopEscapeActive){workshopEscapeActive=false;EndHelperNativeEscape();}
            workshopSkipConfirmed=true;helperReplaying=true;
            try{list->DispatchItemEvent(0,AtkEventType.ListItemClick);}finally{helperReplaying=false;}
            SceneStatus(departure ? "Skipping submarine departure cutscene" : "Skipping workshop production cutscene");RecordTravelPrompt("Workshop cutscene skipped",new{scene,project=workshopBefore?.ItemId});return true;
        }
        // A verified skip prompt can still arrive after the last allowed pulse.
        if(workshopSkipConfirmed||!workshopEscapeRetry.Ready(now)||HelperCutsceneReplayPolicy.BlockingAddons.Any(VisibleFollowAddon)||WaitingOnTextEntry(now,ChatWait.WorkshopScene))return true;
        try{
            helperEscapeDownHook??=Interop.HookFromAddress<FollowInputRead>(InputData.MemberFunctionPointers.IsInputIdDown,ReadHelperEscapeDown);
            helperEscapePressedHook??=Interop.HookFromAddress<FollowInputRead>(InputData.MemberFunctionPointers.IsInputIdPressed,ReadHelperEscapePressed);
            if(!helperEscapeDownHook.IsEnabled)helperEscapeDownHook.Enable();
            if(!helperEscapePressedHook.IsEnabled)helperEscapePressedHook.Enable();
        }catch(Exception e){
            workshopEscapeActive=false;EndHelperNativeEscape();
            bool allocation=MovementRetry.IsAllocationFailure(e);
            workshopEscapeRetry.Failed(DateTimeOffset.UtcNow,allocation);
            RecordTravelPrompt("Workshop cutscene input unavailable",new{scene,setupFailure=workshopEscapeRetry.Failures,error=e.GetType().Name,allocation});
            SceneStatus("Waiting for the cutscene to finish");Log.Debug(e,"Workshop cutscene input");
            return true;
        }
        // Recheck after a potentially slow setup. Never send Escape to a new
        // scene, a prompt that opened in the meantime, or a text input.
        if(!HelperInCutscene()||WorkshopSceneIdentity()!=scene||FollowStopTextEntryActive()||
            HelperCutsceneReplayPolicy.BlockingAddons.Any(VisibleFollowAddon)){
            workshopEscapeActive=false;EndHelperNativeEscape();return true;
        }
        helperNativeEscapeReads=0;
        helperNativeEscapeUntil=workshopEscapeRetry.Armed(DateTimeOffset.UtcNow);
        workshopEscapeActive=true;
        SceneStatus(departure ? "Opening departure cutscene skip prompt" : "Opening workshop cutscene skip prompt");
        RecordTravelPrompt("Workshop cutscene Escape armed",new{scene,attempt=workshopEscapeRetry.Pulses,setupFailures=workshopEscapeRetry.Failures});
        return true;
    }
}
