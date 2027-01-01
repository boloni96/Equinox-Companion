using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Component.GUI;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private string interactionSignal="";
    private int interactionAttempts;
    private DateTimeOffset interactionNext;
    private string facingSignal="";
    private ulong facingObject;
    private DateTimeOffset facingReadyAt;
    private unsafe bool FaceTravelTarget(FollowPortalSignal signal,Dalamud.Game.ClientState.Objects.Types.IGameObject target,DateTimeOffset now)
    {
        if(Objects.LocalPlayer is not {} self)return false;
        // Rotate only our actor toward the exact verified travel object. Never
        // cycle targets, turn the camera, or synthesize a target-selection key.
        if(facingSignal!=signal.Id||facingObject!=target.GameObjectId){
            facingSignal=signal.Id;facingObject=target.GameObjectId;
            Targets.Target=target;
            var targetPosition=target.Position;
            var action=FFXIVClientStructs.FFXIV.Client.Game.ActionManager.Instance();
            if(action!=null)action->AutoFaceTargetPosition(&targetPosition,target.GameObjectId);
            var delta=targetPosition-self.Position;
            if(delta.X*delta.X+delta.Z*delta.Z>.001f)
                ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)self.Address)->SetRotation(MathF.Atan2(delta.X,delta.Z));
            facingReadyAt=now.AddMilliseconds(250);return false;
        }
        return now>=facingReadyAt;
    }
    private unsafe void RetryTravelInteraction(FollowPortalSignal signal,DateTimeOffset now)
    {
        if(interactionSignal!=signal.Id){interactionSignal=signal.Id;interactionAttempts=0;interactionNext=default;}
        if(now<interactionNext||interactionAttempts>=3||!travelStepReady||followStopPending||followStopUnconfirmed||FollowTransitionBusy()||Objects.LocalPlayer is not {} self)return;
        foreach(var name in new[]{"SelectString","SelectYesno","Talk","TelepotTown","HousingSelectBlock","HousingSelectRoom","MansionSelectRoom"})if(VisibleFollowAddon(name))return;
        var source=Objects.FirstOrDefault(x=>x.BaseId==signal.BaseId&&x.IsTargetable&&(signal.SourceKind.Length==0||x.ObjectKind.ToString()==signal.SourceKind)&&Vector3.DistanceSquared(x.Position,new(signal.X,signal.Y,signal.Z))<1&&FollowAethernetSource.InRange(signal,self.Position,x.Position,x.HitboxRadius,3));
        if(source==null||!FaceTravelTarget(signal,source,now))return;
        interactionAttempts++;interactionNext=now.AddSeconds(2);facingSignal="";
        // Exact recorded object and range were verified above; do not require camera visibility.
        relayInteracting=true;
        try{Targets.Target=source;TargetSystem.Instance()->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)source.Address,false);}
        finally{relayInteracting=false;}
        RecordFollowTravel("Interact",new {signal.Id,signal.TravelKind,source=source.Name.TextValue,attempt=interactionAttempts});
    }
    private unsafe bool AdvanceTravelTalk(FollowPortalSignal signal)
    {
        if(signal.SourceKind!="EventNpc"||Targets.Target is not {} target||target.BaseId!=signal.BaseId||Vector3.DistanceSquared(target.Position,new(signal.X,signal.Y,signal.Z))>=1)return false;
        return ClickVisibleTalk();
    }
    private unsafe bool AdvanceQuestTalk(HelperAction action)
    {
        var line=HelperTalk();
        if(helperNpcActive?.Conversation!=action.Npc.Conversation||!HelperPolicy.SceneMatches(action.Scene,HelperScene())||line.Signature.Length==0||line.Signature!=action.Signature||line.Text!=action.Text)return false;
        // A quest can clear/change the target during its scene or after Complete.
        // The recorded conversation, native scene, speaker and line are the identity checks here.
        return ClickVisibleTalk();
    }
    private DateTimeOffset lastRoutineTalkClick;
    private unsafe bool ClickVisibleTalk()
    {
        if(VisibleFollowAddon("SelectString")||VisibleFollowAddon("SelectYesno")||VisibleFollowAddon("SelectIconString")||VisibleFollowAddon("CutSceneSelectString")||VisibleFollowAddon("JournalAccept")||VisibleFollowAddon("JournalResult"))return false;
        var talk=(AtkUnitBase*)GardenGui.GetAddonByName("Talk").Address;
        if(talk==null||!talk->IsVisible||!talk->IsReady||AtkStage.Instance()==null)return false;
        var evt=new AtkEvent{Listener=(AtkEventListener*)talk,Target=&AtkStage.Instance()->AtkEventTarget,State=new(){StateFlags=(AtkEventStateFlags)132}};
        var data=new AtkEventData();
        lastRoutineTalkClick=DateTimeOffset.UtcNow;
        talk->ReceiveEvent(AtkEventType.MouseDown,0,&evt,&data);
        talk->ReceiveEvent(AtkEventType.MouseClick,0,&evt,&data);
        talk->ReceiveEvent(AtkEventType.MouseUp,0,&evt,&data);
        return true;
    }
}


