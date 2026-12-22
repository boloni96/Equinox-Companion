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
        internal bool Estate=estate,Choosing;
        internal string FocusFc="";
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

    private string KitMemberLabel(Supply.Contact member)
    {
        var c=member.Character;
        string role=c.FcMaster || PairedMasterId(c.FcId,c.World)==c.Id?"FC master":member.Floater?"Floater":"Member";
        return $"{member.Label} · {role} · {member.AccountLabel} · {FleetOperator(c).RegistrationLabel}";
    }

    private void PickKitRecipient(KitDeliveryDraft draft,(string Fc,int Number) key,Supply.Contact? member)
    {
        if(member==null)kitRecipients.Remove(key);
        else{
            kitRecipients[key]=member.Pick;
            draft.Omitted.Remove(member.Id);
        }
        draft.Account=member?.Account??"";
        draft.Relay="";
        deliveryNotice="";
        kitRefresh=default;
    }

    private void DrawKitRecipients(KitDeliveryDraft draft,List<Kits.Slot> slots,Supply.Contact source)
    {
        if(ImGui.SmallButton("Review delivery")){draft.Choosing=false;return;}
        if(draft.FocusFc.Length!=0){
            SameLineIfFits(ButtonWidth("Show all FCs"));
            if(ImGui.SmallButton("Show all FCs"))draft.FocusFc="";
        }
        if(kitRecipients.Count>0){
            SameLineIfFits(ButtonWidth("Reset all to automatic"));
            if(ImGui.SmallButton("Reset all to automatic")){
                kitRecipients.Clear();draft.Account=draft.Relay=deliveryNotice="";kitRefresh=default;return;
            }
        }
        ImGui.TextWrapped("Choose a member for each slot. FC workshop and Item Delivery use their bags for this session on this client. Receiving a kit does not grant registration rights.");
        ImGui.BeginChild("KitChoices"+draft.FocusFc,new Vector2(0,Math.Max(100,ImGui.GetContentRegionAvail().Y)),true);
        foreach(var slot in slots){
            if(draft.FocusFc.Length!=0 && draft.FocusFc!=slot.Fc)continue;
            var key=(slot.Fc,slot.Number);
            bool assigned=kitRecipients.TryGetValue(key,out var picked);
            bool excluded=draft.Excluded.Contains(key);
            var current=draft.Contacts.FirstOrDefault(c=>c.Id==slot.Holder?.Owner && c.Character.FcId==slot.Fc);
            string label=current==null?slot.Holder?.Label??"No available member":KitMemberLabel(current);
            ImGui.PushID(slot.Fc+"/"+slot.Number);
            ImGui.TextWrapped($"{slot.Company} · slot {slot.Number} · "+(excluded?"Excluded in FC workshop":slot.Readiness));
            ImGui.BeginDisabled(excluded);
            ImGui.SetNextItemWidth(-1);
            if(ImGui.BeginCombo("##member",assigned?(current==null?"Recipient unavailable · choose again":label):"Automatic · "+label)){
                if(ImGui.Selectable("Automatic",!assigned))PickKitRecipient(draft,key,null);
                foreach(var option in draft.Contacts.Where(c=>c.Character.FcId==slot.Fc && c.Character.FcMember!=false)
                    .OrderBy(c=>c.Character.Name).ThenBy(c=>c.AccountLabel)){
                    string reason=option.Id==source.Id?" · carrier":!option.CanReceive(slot.Fc)?" · sync first":"";
                    ImGui.BeginDisabled(reason.Length!=0);
                    if(ImGui.Selectable(KitMemberLabel(option)+reason+"##"+option.Id,option.Pick==picked))
                        PickKitRecipient(draft,key,option);
                    ImGui.EndDisabled();
                }
                ImGui.EndCombo();
            }
            ImGui.EndDisabled();
            if(assigned && current==null)ImGui.TextWrapped("Delivery for this slot is blocked. Choose a synced FC member or Automatic.");
            else if(!excluded && !slot.Supplied){
                ImGui.TextWrapped((slot.Known?"Need · ":"Unverified bags · up to ")+string.Join(" · ",
                    slot.Missing.Select(KitPart).Concat(slot.CreditsMissing>0?[$"{slot.CreditsMissing} Dive Credits"]:Array.Empty<string>())));
                if(assigned && kitSlots.FirstOrDefault(s=>s.Fc==slot.Fc && s.Number==slot.Number && s.Supplied &&
                    s.Holder?.Owner!=current?.Id) is {} stocked)
                    ImGui.TextWrapped($"Kit already recorded on {stocked.Holder!.Label}. This choice supplies another member separately.");
            }
            ImGui.Separator();
            ImGui.PopID();
        }
        ImGui.EndChild();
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
            var slots=KnownKits(view.Index,refresh || draft.Slots==null,planning:true);
            draft.Refresh(slots,view.Roster);
            var source=draft.Contacts.FirstOrDefault(c=>c.Id==roundLiveRecipient);
            if(source==null || !source.Synced || source.Character.ContentId!=Player.ContentId.ToString() ||
                CurrentSharedCharacter()?.Id!=source.Id || roundStock==null){
                ImGui.TextWrapped("Waiting for the carrier's paired character, service account and loaded bags.");return;
            }
            ImGui.TextWrapped($"Carrier · {source.Label} · {slots.Count} open · {slots.Count(s=>s.Supplied)} supplied");
            if(draft.Choosing){DrawKitRecipients(draft,slots,source);return;}
            if(ImGui.SmallButton("Choose recipients…")){draft.Choosing=true;draft.FocusFc="";return;}
            if(kitRecipients.Count>0){
                SameLineIfFits(160);
                ImGui.TextDisabled($"{kitRecipients.Count} manually assigned");
            }
            var pending=draft.Rows.Where(t=>t.NeedsVisit).ToArray();
            foreach(var t in pending.Where(t=>!t.Available))
                ImGui.TextWrapped($"{t.Company} · slot {string.Join(", ",t.Slots)} · {t.Receiver?.Label??"Recipient unavailable"} · sync this member or choose another recipient.");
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
                SameLineIfFits(ButtonWidth("Change…"));
                if(ImGui.SmallButton("Change…")){draft.Choosing=true;draft.FocusFc=target.Fc;}
                ImGui.TextWrapped((target.Verified?"Need · ":"Unverified · up to ")+RoundAmounts(target.Missing));
                if(!target.Registration)ImGui.TextDisabled(FleetOperator(receiver.Character).RegistrationLabel+" · check registration access before building.");
                foreach(var prior in kitSlots.Where(s=>s.Fc==target.Fc && target.Slots.Contains(s.Number) &&
                    s.Supplied && s.Holder?.Owner!=receiver.Id))
                    ImGui.TextWrapped($"Slot {prior.Number} already supplied on {prior.Holder!.Label}. This delivery supplies {receiver.Label} separately.");
                ImGui.PopID();
            }
            ImGui.EndChild();
            var selected=group.Where(t=>!draft.Omitted.Contains(t.Receiver!.Id)).ToArray();
            if(selected.Length==0){ImGui.TextDisabled("Choose at least one recipient.");return;}
            Supply.Contact? relay=null;
            if(same){
                ImGui.TextWrapped("Choose a carrier with an FC estate. On that client open Deliver submarine kits, select the same recipients and start the second round. Unverified bags use the maximum for loading.");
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
        draft.Refresh(KnownKits(view.Index,true,planning:true),view.Roster!);
        var owners=selected.Select(t=>t.Receiver!.Id).ToHashSet();
        var fresh=draft.Rows.Where(t=>t.NeedsVisit && t.Receiver!=null && owners.Contains(t.Receiver.Id)).ToArray();
        var reserve=draft.Rows.FirstOrDefault(t=>t.Receiver?.Id==source.Id)?.Goal??[];
        var stops=Supply.Plan(source,fresh,relay,draft.Rows,draft.Estate,RoundOnHand);
        if(!CanOpenKitDelivery || WorkshopUiBusy || draft.Owner!=Player.ContentId || draft.Pairing!=config.PairingKey ||
            roundLiveRecipient!=source.Id || roundStock==null || fresh.Length!=selected.Length ||
            !Supply.Matches(preview,stops) || !fresh.Zip(selected).All(p=>p.First.Fc==p.Second.Fc &&
                p.First.Receiver?.Pick==p.Second.Receiver?.Pick && p.First.Missing.SequenceEqual(p.Second.Missing) &&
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
            character.ContentId!=planned.Receiver!.Character.ContentId || character.World!=planned.Receiver.Character.World ||
            leg.ToAccount!=planned.Receiver.Account || RoundAccount(leg.To)!=leg.ToAccount)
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
