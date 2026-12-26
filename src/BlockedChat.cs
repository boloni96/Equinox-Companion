using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private readonly ChatFocusPolicy blockedChat=new();

    // Framework updates only. The native input callbacks and movement-key
    // probes must remain read-only, even while a route is running.
    private unsafe bool WaitingOnTextEntry(DateTimeOffset now,ChatWait step)
    {
        if(!FollowStopTextEntryActive()){blockedChat.Reset();return false;}
        if(!Player.IsLoaded || Conditions[ConditionFlag.LoggingOut] || Conditions[ConditionFlag.BetweenAreas] ||
           Conditions[ConditionFlag.BetweenAreas51] || Dalamud.Bindings.ImGui.ImGui.GetIO().WantTextInput ||
           VisibleFollowAddon("SelectYesno") || VisibleFollowAddon("InputNumeric") || VisibleFollowAddon("SystemMenu"))
        {blockedChat.Reset();return true;}
        var stage=AtkStage.Instance();
        if(stage==null || stage->AtkInputManager==null || !stage->AtkInputManager->IsTextInputActive){blockedChat.Reset();return true;}
        var addon=SellerAddon("ChatLog");
        var field=addon!=null?((AddonChatLog*)addon)->TextInput:null;
        var input=stage->AtkInputManager->TextInput;
        if(field==null || !field->IsActive || field->OwnerAddon!=addon || input==null ||
           input->TargetTextInputEventInterface!=&field->AtkTextInputEventInterface)
        {blockedChat.Reset();return true;}
        var focus=stage->GetFocus();
        if(focus!=null){
            var node=focus;
            for(int depth=0;node!=null && depth<16 && node!=(AtkResNode*)field->OwnerNode;depth++)
                node=node->ParentNode;
            if(node==null || node!=(AtkResNode*)field->OwnerNode){blockedChat.Reset();return true;}
        }
        // Native string sizes include the terminator. Never copy, transmit,
        // submit or erase chat text, including macros and auto-translate.
        bool empty=ChatFocusPolicy.Empty(field->RawString.BufUsed,field->EvaluatedString.BufUsed,
            input->TextLength,input->CompletionDepth) &&
            input->RawInputString.Length==0 && input->EvaluatedInputString.Length==0;
        if(blockedChat.Ready(now,step,Player.ContentId,Client.TerritoryType,(nint)field,empty)){
            stage->ClearFocus();
            RecordTravelPrompt("Empty chat focus release requested",new{step=step.ToString()});
        }
        // No movement, keystroke or action in the frame that released focus.
        // Check the actual game state again on the next update.
        return true;
    }
}
