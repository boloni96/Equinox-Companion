using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private string roundDraftName="",handoffDraftName="";

    private void DrawSavedDeliveryPlans(bool round)
    {
        ref string name=ref (round ? ref roundDraftName : ref handoffDraftName);
        ImGui.PushID(round?"saved-rounds":"saved-handoffs");
        if(ImGui.BeginCombo("Saved plans","Load a plan…")){
            foreach(var plan in config.DeliveryPlans.Where(p=>(p.Round!=null)==round).OrderBy(p=>p.Name,StringComparer.OrdinalIgnoreCase)){
                if(!ImGui.Selectable(plan.Name))continue;
                name=plan.Name;
                RestoreDeliveryChoices(round,plan.Organizer);
                if(plan.Round is {} r){
                    roundRecipientsAccount=r.Account;
                    roundRecipients.Clear();
                    roundRecipients.UnionWith(r.Recipients);
                    roundSecondCarrier=r.SecondCarrier??"";
                    roundReturnRecipients.Clear();roundReturnRecipients.UnionWith(r.ReturnRecipients??[]);
                    backGroup=backOwner=backSearch="";
                    roundGroup=r.Group;roundOwner=r.Owner;roundSearch=r.Search;
                    regularSupplies=r.RegularItems;floaterSupplies=r.FloaterItems;otherSupplies=r.OtherItems;
                    roundTopUp=r.TopUp;roundCheckEstate=r.CheckEstate;
                }else if(plan.Handoff is {} h){
                    deliverySource=h.Source;deliveryRecipient=h.Recipient;deliveryIntermediary=h.Intermediary;
                    deliveryPreferred=h.PreferredHouse;deliveryMateria=h.MateriaHouse;deliveryItemsText=h.Items;
                }
                deliveryNotice="Loaded "+plan.Name+".";
            }
            ImGui.EndCombo();
        }
        ImGui.InputText("Plan name",ref name,100);
        var label=name.Trim();
        bool Matches(NamedDeliveryPlan p)=>(p.Round!=null)==round && string.Equals(p.Name,label,StringComparison.OrdinalIgnoreCase);
        var replacing=config.DeliveryPlans.Any(Matches);
        ImGui.BeginDisabled(label.Length==0);
        if(ImGui.SmallButton(replacing?"Replace saved plan":"Save plan")){
            DeliveryRoundDraft? r=round?new(roundRecipientsAccount,roundRecipients.ToArray(),roundGroup,roundOwner,roundSearch,
                regularSupplies,floaterSupplies,otherSupplies,roundTopUp,roundCheckEstate,roundSecondCarrier,roundReturnRecipients.ToArray()):null;
            DeliveryHandoffDraft? h=round?null:new(deliverySource,deliveryRecipient,deliveryIntermediary,deliveryPreferred,deliveryMateria,deliveryItemsText);
            config.SaveDeliveryPlan(new NamedDeliveryPlan(label,r,h){Organizer=SavedDeliveryChoices(round)});
            name=label;SaveConfiguration();
            deliveryNotice=(replacing?"Replaced ":"Saved ")+label+".";
        }
        ImGui.EndDisabled();
        ImGui.PopID();
    }
}
