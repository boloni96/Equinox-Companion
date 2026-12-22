using System.Numerics;
using Dalamud.Bindings.ImGui;
using Kits=EquinoxCompanion.SubmarineKits;
using Supply=EquinoxCompanion.SubmarineDelivery;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private ulong workshopKitOwner;
    private string workshopKitPairing="";
    private sealed record KitShipment(string Session,Supply.Target[] Recipients,DeliveryRoundStop[] Stops,DeliveryItem[] Reserve);
    private KitShipment? kitShipment;
    private sealed class KitDeliveryDraft(ulong owner,string pairing,bool estate)
    {
        internal readonly ulong Owner=owner;
        internal readonly string Pairing=pairing;
        internal readonly HashSet<(string Fc,int Number)> Excluded=[];
        internal readonly HashSet<string> Omitted=[];
        internal string Account="",Relay="";
        internal bool Estate=estate;
        internal KitShipment? Pending;
        internal List<Kits.Slot>? Slots;
        internal Supply.Contact[] Contacts=[];
        internal Supply.Target[] Rows=[];

        internal void Refresh(List<Kits.Slot> slots,SharedRoster roster)
        {
            if(ReferenceEquals(Slots,slots))return;
            Contacts=Supply.Contacts(roster);
            Rows=Supply.Targets(slots,Contacts,Excluded);
            Slots=slots;
        }
    }
    private KitDeliveryDraft? kitDraft;
    private bool CanOpenKitDelivery=>deliveryRun.Length==0 && menuDelivery==null && !DeliveryWriting && roundAction.Length==0;

    private void OpenKitDelivery(bool fromWorkshop)
    {
        if(!CanOpenKitDelivery)return;
        kitDraft=new(Player.ContentId,config.PairingKey,roundCheckEstate);
        if(fromWorkshop && workshopKitOwner==Player.ContentId && workshopKitPairing==config.PairingKey)
            kitDraft.Excluded.UnionWith(workshopExcludedSlots);
        kitRefresh=default;
        deliveryNotice="";
        if(fromWorkshop)OpenItemDelivery();
    }

    private void DrawKitDelivery(KitDeliveryDraft draft)
    {
        ImGui.TextUnformatted("Submarine kits");
        ImGui.SameLine();
        ImGui.BeginDisabled(DeliveryWriting);
        if(ImGui.SmallButton("Back to deliveries")){
            kitDraft=null;ImGui.EndDisabled();return;
        }
        if(draft.Owner!=Player.ContentId || draft.Pairing!=config.PairingKey){
            ImGui.EndDisabled();ImGui.TextWrapped("Carrier changed. Open a new kit delivery on the intended character.");return;
        }
        try{
            if(DeliveryWriting){ImGui.TextDisabled("Creating the delivery…");return;}
            var view=GetFleetView();
            if(view?.Roster==null || submarineDisplayCache.Busy || submarineDisplayCache.Error.Length!=0){
                ImGui.TextWrapped(submarineDisplayCache.Error.Length!=0?submarineDisplayCache.Error:"Checking paired fleets…");return;
            }
            if(ImGui.RadioButton("SSSS · Shark",!workshopUpgradeKit))workshopUpgradeKit=false;
            ImGui.SameLine();
            if(ImGui.RadioButton("SSSU · upgrade bridge",workshopUpgradeKit))workshopUpgradeKit=true;
            ImGui.SameLine();
            bool refresh=ImGui.SmallButton("Refresh");
            if(draft.Excluded.Count>0){
                ImGui.TextDisabled($"{draft.Excluded.Count} workshop slots excluded");
                ImGui.SameLine();
                if(ImGui.SmallButton("Include all slots")){draft.Excluded.Clear();draft.Slots=null;}
            }
            var slots=KnownKits(view.Index,refresh || draft.Slots==null);
            draft.Refresh(slots,view.Roster);
            var source=draft.Contacts.FirstOrDefault(c=>c.Id==roundLiveRecipient);
            if(source==null || !source.Synced || source.Character.ContentId!=Player.ContentId.ToString() ||
                CurrentSharedCharacter()?.Id!=source.Id || roundStock==null){
                ImGui.TextWrapped("Waiting for the carrier's paired character, service account and loaded bags.");return;
            }
            ImGui.TextWrapped($"Carrier · {source.Label} · {slots.Count} open · {slots.Count(s=>s.Supplied)} supplied");
            var pending=draft.Rows.Where(t=>t.NeedsVisit).ToArray();
            foreach(var t in pending.Where(t=>!t.Available))
                ImGui.TextWrapped($"{t.Company} · {t.Receiver?.Label??"No assigned character"} · sync this FC member and account to deliver.");
            var own=draft.Rows.FirstOrDefault(t=>t.Receiver?.Id==source.Id);
            if(own?.NeedsVisit==true)ImGui.TextWrapped("Carrier’s own slot still needs · "+RoundAmounts(own.Missing));
            var accounts=pending.Where(t=>t.Available && t.Receiver!.Id!=source.Id)
                .GroupBy(t=>t.Receiver!.Account).OrderBy(g=>g.First().Receiver!.SameService(source))
                .ThenByDescending(g=>g.Count()).ToArray();
            if(accounts.Length==0){
                ImGui.TextWrapped(pending.Length==0?"No deliveries needed for these slots.":"No other eligible recipients.");return;
            }
            string AccountLabel(IGrouping<string,Supply.Target> batch)=>
                $"{batch.First().Receiver!.AccountLabel} · {batch.Count()}"+(batch.First().Receiver!.SameService(source)?" · via second carrier":"");
            if(draft.Account=="")draft.Account=accounts[0].Key;
            var group=accounts.FirstOrDefault(g=>g.Key==draft.Account);
            if(ImGui.BeginCombo("Receiving account",group==null?"Choose account":AccountLabel(group))){
                foreach(var option in accounts)
                    if(ImGui.Selectable(AccountLabel(option)+"##"+option.Key,option==group)){
                        draft.Account=option.Key;draft.Relay="";group=option;
                    }
                ImGui.EndCombo();
            }
            if(group==null){ImGui.TextWrapped("No remaining deliveries on this account. Choose another account.");return;}
            bool same=group.First().Receiver!.SameService(source);
            if(!same)ImGui.Checkbox("Skip floaters without FC estate teleport",ref draft.Estate);
            ImGui.BeginChild("KitRecipients",new Vector2(0,Math.Clamp(group.Count()*3.6f,4f,11f)*ImGui.GetTextLineHeightWithSpacing()),true);
            foreach(var target in group){
                var receiver=target.Receiver!;
                bool include=!draft.Omitted.Contains(receiver.Id);
                ImGui.PushID(receiver.Id);
                if(ImGui.Checkbox($"{receiver.Label} · {target.Company} · slot {string.Join(", ",target.Slots)}",ref include)){
                    if(include)draft.Omitted.Remove(receiver.Id);else draft.Omitted.Add(receiver.Id);
                }
                ImGui.TextWrapped((target.Verified?"Need · ":"Unverified · up to ")+RoundAmounts(target.Missing));
                if(!target.Registration)ImGui.TextDisabled("Check FC registration rights.");
                ImGui.PopID();
            }
            ImGui.EndChild();
            var selected=group.Where(t=>!draft.Omitted.Contains(t.Receiver!.Id)).ToArray();
            if(selected.Length==0){ImGui.TextDisabled("Choose at least one recipient.");return;}
            Supply.Contact? relay=null;
            if(same){
                ImGui.TextWrapped("Choose a carrier with an FC estate. On that client open Deliver submarine kits, select this account and start the second round. Unverified bags use the maximum for loading.");
                relay=draft.Contacts.FirstOrDefault(c=>c.Id==draft.Relay && c.Synced && !c.SameService(source));
                if(ImGui.BeginCombo("Second carrier",relay?.Label??"Choose another account")){
                    foreach(var contact in draft.Contacts.Where(c=>c.Synced && !c.SameService(source)).OrderBy(c=>c.Character.Name))
                        if(ImGui.Selectable($"{contact.Label} · {contact.AccountLabel}##{contact.Id}",contact==relay)){
                            relay=contact;draft.Relay=contact.Id;
                        }
                    ImGui.EndCombo();
                }
                if(relay==null)return;
                if(draft.Rows.Any(t=>t.Receiver?.Id==relay.Id))
                    ImGui.TextWrapped("The second carrier's own workshop supplies are reserved.");
            }
            var stops=Supply.Plan(source,selected,relay,draft.Rows,draft.Estate,RoundOnHand);
            if(stops.Length==0){
                ImGui.TextWrapped(same?"Second carrier already stocked. Start the distribution on that client.":"Everyone selected is stocked.");return;
            }
            var reserve=own?.Goal??[];
            DrawDeliveryTotals(stops.Select(s=>(s.Recipient,s.Items,true)),true,reserve);
            var shortfall=Supply.Shortages(stops,RoundOnHand,roundStock,reserve);
            if(shortfall.Length>0)ImGui.TextWrapped("Still needed in the carrier's tradable bags · "+RoundAmounts(shortfall));
            ImGui.BeginDisabled(WorkshopUiBusy || shortfall.Length!=0 || !CanOpenKitDelivery);
            bool start=ImGui.Button(same?"Load second carrier":$"Start carrier · {stops.Length} {(stops.Length==1?"recipient":"recipients")}",new Vector2(-1,0));
            ImGui.EndDisabled();
            if(start)StartKitDelivery(draft,view,source,selected,relay,stops);
        }catch(InvalidOperationException e){deliveryNotice=e.Message;}
        finally{ImGui.EndDisabled();}
    }

    private void StartKitDelivery(KitDeliveryDraft draft,FleetView view,Supply.Contact source,
        Supply.Target[] selected,Supply.Contact? relay,DeliveryRoundStop[] preview)
    {
        // Read both fresh stock and the slot assignments before creating the shared round.
        draft.Refresh(KnownKits(view.Index,true),view.Roster!);
        var owners=selected.Select(t=>t.Receiver!.Id).ToHashSet();
        var fresh=draft.Rows.Where(t=>t.NeedsVisit && t.Receiver!=null && owners.Contains(t.Receiver.Id)).ToArray();
        var reserve=draft.Rows.FirstOrDefault(t=>t.Receiver?.Id==source.Id)?.Goal??[];
        var stops=Supply.Plan(source,fresh,relay,draft.Rows,draft.Estate,RoundOnHand);
        if(!CanOpenKitDelivery || WorkshopUiBusy || draft.Owner!=Player.ContentId || draft.Pairing!=config.PairingKey ||
            roundLiveRecipient!=source.Id || roundStock==null || fresh.Length!=selected.Length ||
            !Supply.Matches(preview,stops) || !fresh.Zip(selected).All(p=>p.First.Missing.SequenceEqual(p.Second.Missing) &&
                p.First.Slots.SequenceEqual(p.Second.Slots) && p.First.Verified==p.Second.Verified) ||
            Supply.Shortages(stops,RoundOnHand,roundStock,reserve).Length>0)
            throw new InvalidOperationException("Stock or recipients changed. Review the updated amounts before starting.");
        draft.Pending=new("",fresh,stops,reserve);
        StartSupplyRound(source.Character,stops,true,kits:true);
    }

    private bool KitShipmentReady(KitShipment shipment,DeliveryLeg leg)
    {
        var requested=shipment.Stops.FirstOrDefault(stop=>stop.Recipient==leg.To).Items;
        if(!leg.TopUp || requested==null || !(leg.Requested??leg.Items).SequenceEqual(requested) ||
            leg.Items.Any(i=>!requested.Any(r=>r.ItemId==i.ItemId && r.Hq==i.Hq && i.Quantity>0 && i.Quantity<=r.Quantity)))
            throw new InvalidOperationException("Submarine delivery targets changed. Review this delivery.");
        var planned=shipment.Recipients.FirstOrDefault(t=>t.Receiver?.Id==leg.To);
        if(planned==null)return true; // A second carrier only holds the items for distribution.
        var character=DeliveryCharacter(leg.To);
        if(character==null || character.FcMember==false || character.FcId!=planned.Fc ||
            character.ContentId!=planned.Receiver!.Character.ContentId)
            throw new InvalidOperationException("Submarine recipient changed. Review this delivery.");
        if(GetFleetView()?.Index is not {} index || submarineDisplayCache.Busy){
            deliveryNotice="Verifying the recipient’s open submarine slots.";
            return false;
        }
        var record=index.Direct.GetValueOrDefault(planned.Fc);
        var cache=index.CompanyCaches.GetValueOrDefault(planned.Fc);
        int? registered=record?.Submarines.Length??cache?.Data.Submarines.Length;
        int? open=record?.Slots??cache?.Data.Slots;
        if(!registered.HasValue || !open.HasValue || planned.Slots.Any(n=>n<=registered.Value || n>open.Value))
            throw new InvalidOperationException("The submarine slot changed. Rebuild this delivery from the workshop.");
        return true;
    }
}
