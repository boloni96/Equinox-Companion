using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private DateTimeOffset nextTeleportTicketCheck;

    private unsafe void UpdateTeleportTicketPrompt(DateTimeOffset now)
    {
        if(now<nextTeleportTicketCheck)return;
        nextTeleportTicketCheck=now.AddMilliseconds(150);
        if(!Player.IsLoaded || Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51])return;
        var dialog=(AddonSelectYesno*)GardenGui.GetAddonByName("SelectYesno").Address;
        if(dialog==null||!dialog->IsVisible||!dialog->IsReady||dialog->PromptText==null)return;
        var cut=AgentCutscene.Instance();
        if(cut!=null&&cut->SkipDialogAddonId==dialog->Id)return;
        var prompt=TravelMenuText(dialog->PromptText->NodeText.StringPtr)??"";
        if(!FollowTicketPolicy.Prompt(prompt))return;
        var button=dialog->YesButton;
        if(button==null||!button->IsEnabled||button->AtkComponentBase.OwnerNode==null)return;
        var evt=button->AtkComponentBase.OwnerNode->AtkResNode.AtkEventManager.Event;var count=0;
        while(evt!=null&&count++<32&&evt->State.EventType is not (AtkEventType.ButtonClick or AtkEventType.MouseClick))evt=evt->NextEvent;
        if(evt==null||count>32)return;
        nextTeleportTicketCheck=now.AddSeconds(1);
        var click=*evt;var data=new AtkEventData();usingSharedTravel=true;
        try{((AtkUnitBase*)dialog)->ReceiveEvent(click.State.EventType,(int)click.Param,&click,&data);}
        finally{usingSharedTravel=false;}
        RecordFollowTravel("Aetheryte ticket confirmed",new {territory=Client.TerritoryType});
    }
}
