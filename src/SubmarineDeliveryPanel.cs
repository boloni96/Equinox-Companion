using System.Numerics;
using Dalamud.Bindings.ImGui;
using Kits=EquinoxCompanion.SubmarineKits;
using Supply=EquinoxCompanion.SubmarineDelivery;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private ulong workshopKitOwner;
    private string workshopKitPairing="";
    private sealed record KitShipment(string Session,Supply.Target[] Recipients,DeliveryRoundStop[] Stops,DeliveryItem[] Reserve,bool Spares=false);
    private KitShipment? kitShipment;
    private class KitPickList(Dictionary<(string Fc,int Number),Supply.Recipient> assignments)
    {
        internal readonly Supply.Selection Selection=new(assignments);
        internal string Account="",Group="",FcOwner="",Search="",SelectionNote="";
        internal Supply.Target[] Selected=[];
        internal virtual void SwitchAccount(string account)
        {
            if(Account==account)return;
            Account=account;
            Group=FcOwner=Search=SelectionNote="";
            Selection.Clear();
            Selected=[];
        }
    }
    private sealed class KitDeliveryDraft(ulong owner,string pairing,bool estate,
        Dictionary<(string Fc,int Number),Supply.Recipient> assignments):KitPickList(assignments)
    {
        internal readonly ulong Owner=owner;
        internal readonly string Pairing=pairing;
        internal readonly HashSet<(string Fc,int Number)> Excluded=[];
        internal HashSet<(string Fc,int Number)>? Only;
        internal readonly KitPickList Back=new(assignments);
        internal string Relay="";
        internal bool Estate=estate,Choosing;
        internal string FocusFc="";
        internal KitShipment? Pending;
        internal List<Kits.Slot>? Slots;
        private SharedRoster? lastRoster;
        internal Supply.Contact[] Contacts=[];
        internal Supply.Choice[] Choices=[];
        internal Supply.Target[] Rows=[];
        internal UpgradeLoad? Home;

        internal override void SwitchAccount(string account)
        {
            if(Account==account)return;
            base.SwitchAccount(account);
            Back.SwitchAccount("");
            Relay="";
        }

        internal Supply.Choice[] ReturnOptions(string account)=>Choices.Where(o=>o.Member.Account==account &&
            !Selection.Claimed(o)).ToArray();

        internal void Refresh(List<Kits.Slot> slots,SharedRoster roster)
        {
            if(ReferenceEquals(Slots,slots) && ReferenceEquals(lastRoster,roster))return;
            lastRoster=roster;
            Home=null;
            if(Only!=null)SubmarineKitSelection.UpdateExclusions(Excluded,slots,Only);
            Contacts=Supply.Contacts(roster);
            Rows=Supply.Targets(slots,Contacts,Excluded);
            Choices=Supply.Choices(slots,Contacts,Excluded,Owner.ToString());
            Selected=Selection.ForRound(Account,slots,Choices,Contacts);
            Back.Selected=Back.Selection.ForRound(Back.Account,slots,ReturnOptions(Back.Account),Contacts);
            Slots=slots;
        }
    }
    private KitDeliveryDraft? kitDraft;

    private DeliveryItem[] KitCarrierReserve(KitDeliveryDraft draft,Supply.Contact source)
    {
        if(roundStock==null || roundLiveBags==null || source.Id!=roundLiveRecipient ||
            HasSpareTransfer(Player.ContentId))
            throw new InvalidOperationException("Check the carrier's inventory and outstanding swaps first.");
        var home=draft.Home??=PreparedParts([],registration:draft.Slots);
        var own=draft.Rows.FirstOrDefault(t=>t.Receiver?.Id==source.Id)?.Goal??[];
        return CarrierTradableHold(Supply.Sum(home.KeepBags.Concat(own)));
    }
    private bool CanOpenKitDelivery=>deliveryRun.Length==0 && menuDelivery==null && !DeliveryWriting && roundAction.Length==0;

    private void OpenKitDelivery(bool fromWorkshop)=>OpenKitDelivery(fromWorkshop,null);
    private void OpenKitDelivery(bool fromWorkshop,HashSet<(string Fc,int Number)>? only)
    {
        if(!CanOpenKitDelivery || spareDraft!=null)return;
        kitDraft=new(Player.ContentId,config.PairingKey,roundCheckEstate,kitRecipients){Only=only};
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
        var note=DeliveryTeleport.Note(c);
        return $"{member.Label} · {role} · {member.AccountLabel} · {FleetOperator(c).RegistrationLabel}"+
            (note.Length>0?" · "+note:"");
    }

    private void PickKitRecipient(KitDeliveryDraft draft,(string Fc,int Number) key,Supply.Contact? member)
    {
        if(member==null)kitRecipients.Remove(key);
        else draft.SwitchAccount(member.Account);
        draft.Selection.Set(key,member);
        draft.SelectionNote="";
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
                kitRecipients.Clear();draft.SwitchAccount("");deliveryNotice="";kitRefresh=default;return;
            }
        }
        ImGui.TextWrapped("Choose a member for each slot. FC workshop and Item Delivery use their bags for this session on this client. Receiving a kit does not grant registration rights.");
        ImGui.BeginChild("KitChoices"+draft.FocusFc,new Vector2(0,Math.Max(100,ImGui.GetContentRegionAvail().Y)),true);
        foreach(var slot in slots){
            if(draft.FocusFc.Length!=0 && draft.FocusFc!=slot.Fc)continue;
            var key=(slot.Fc,slot.Number);
            if(draft.Only!=null && !draft.Only.Contains(key))continue;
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
                    ImGui.BeginDisabled(reason.Length!=0 || DeliveryTeleport.Blocked(option.Character));
                    if(ImGui.Selectable(KitMemberLabel(option)+reason+"##"+option.Id,option.Pick==picked))
                        PickKitRecipient(draft,key,option);
                    ImGui.EndDisabled();
                }
                ImGui.EndCombo();
            }
            ImGui.EndDisabled();
            if(assigned && draft.Contacts.FirstOrDefault(c=>c.Pick==picked) is {} saved && DeliveryTeleport.Blocked(saved.Character))
                ImGui.TextWrapped(saved.Label+" · "+DeliveryTeleport.Note(saved.Character)+". Choose another member or Automatic.");
            else if(assigned && current==null)ImGui.TextWrapped("Delivery for this slot is blocked. Choose a synced FC member or Automatic.");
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

    private bool DrawKitChoices(KitPickList draft,Supply.Choice[] options)
    {
        var filter=DrawRecipientFilters(options.Select(o=>o.Member.Character),ref draft.Group,ref draft.FcOwner,ref draft.Search);
        var shown=options.Where(o=>filter.Matches(o.Member.Character,DeliveryCompany(o.Member.Character),o.Slot.Company)).ToArray();
        bool changed=false;
        void Select(IEnumerable<Supply.Choice> choices)
        {
            // Keep an unavailable explicit assignment until the user picks a replacement.
            int ambiguous=draft.Selection.SelectShown(choices.Where(o=>!kitRecipients.TryGetValue(o.Key,out var saved) ||
                DeliveryCharacter(saved.Id) is not {} c || !DeliveryTeleport.Blocked(c)));
            draft.SelectionNote=ambiguous==0?"":$"Choose one member for each remaining slot with multiple matches ({ambiguous}).";
            changed=true;
        }
        var all=DeliverySelectionButtons();
        if(all.Select)Select(shown);
        if(all.Clear){draft.Selection.Clear();draft.SelectionNote="";changed=true;}
        int hidden=draft.Selection.Count-shown.Count(draft.Selection.Contains);
        SameLineIfFits(160);
        ImGui.TextDisabled($"{draft.Selection.Count} slots selected"+(hidden>0?$" · {hidden} hidden by filters":""));
        if(shown.Length==0)ImGui.TextDisabled("No matching characters for the remaining slots.");
        else{
            float lines=Math.Clamp(3+shown.Length*2,6,11);
            ImGui.BeginChild("KitRecipients"+draft.Account,new Vector2(0,lines*ImGui.GetTextLineHeightWithSpacing()),true);
            foreach(var group in shown.GroupBy(o=>SharedCharacterGrouping.Group(o.Member.Character))){
                ImGui.PushID(group.Key);
                var actions=DeliverySelectionButtons(group.Key);
                if(actions.Select)Select(group);
                if(actions.Clear){draft.Selection.Clear(group);draft.SelectionNote="";changed=true;}
                SameLineIfFits(175);
                ImGui.SetNextItemOpen(true,ImGuiCond.Once);
                if(ImGui.TreeNode("Choose characters")){
                    if(ImGui.BeginTable("Recipient companies",3,ImGuiTableFlags.SizingStretchSame|ImGuiTableFlags.RowBg)){
                        ImGui.TableSetupColumn("Character / World",ImGuiTableColumnFlags.WidthStretch,1.45f);
                        ImGui.TableSetupColumn("Free Company · slot",ImGuiTableColumnFlags.WidthStretch,1f);
                        ImGui.TableSetupColumn("FC master",ImGuiTableColumnFlags.WidthStretch,1f);
                        ImGui.TableHeadersRow();
                        foreach(var option in group){
                            var member=option.Member;
                            var slot=option.Slot;
                            var fc=DeliveryCompany(member.Character);
                            ImGui.PushID(member.Id+"/"+slot.Fc+"/"+slot.Number);
                            ImGui.TableNextRow();ImGui.TableNextColumn();
                            bool include=draft.Selection.Contains(option);
                            if(ImGui.Checkbox(member.Label+"##choice",ref include)){
                                draft.Selection.Set(option.Key,include?member:null);
                                draft.SelectionNote="";changed=true;
                            }
                            if(ImGui.IsItemHovered())ImGui.SetTooltip(KitMemberLabel(member)+"\n"+slot.Company+
                                " · slot "+slot.Number+" · one recipient per slot");
                            ImGui.TextDisabled(FleetOperator(member.Character).RegistrationLabel);
                            if(DeliveryTeleport.Note(member.Character) is {Length:>0} note)ImGui.TextDisabled(note);
                            ImGui.TableNextColumn();ImGui.TextWrapped($"{slot.Company} · slot {slot.Number}");
                            ImGui.TableNextColumn();ImGui.TextWrapped(fc.Person.Length>0?fc.Master+" · "+fc.Person:fc.Master);
                            ImGui.PopID();
                        }
                        ImGui.EndTable();
                    }
                    ImGui.TreePop();
                }
                ImGui.PopID();
            }
            ImGui.EndChild();
        }
        if(draft.SelectionNote.Length>0)ImGui.TextWrapped(draft.SelectionNote);
        return changed;
    }

    private void DrawKitDelivery(KitDeliveryDraft draft)
    {
        ImGui.TextUnformatted("Submarine kits");
        ImGui.SameLine();
        ImGui.BeginDisabled(DeliveryWriting);
        bool back=ImGui.SmallButton("Back to deliveries");
        ImGui.EndDisabled();
        if(back){kitDraft=null;return;}
        if(draft.Owner!=Player.ContentId || draft.Pairing!=config.PairingKey){
            ImGui.TextWrapped("Carrier changed. Open a new kit delivery on the intended character.");return;
        }
        var view=GetFleetView();
        bool stale=view==null || !KitViewReady(view);
        ImGui.BeginDisabled(stale);
        try{
            if(DeliveryWriting){ImGui.TextDisabled("Creating the delivery…");return;}
            if(view?.Roster==null || stale && draft.Slots==null){
                ImGui.TextWrapped(submarineDisplayCache.Error.Length!=0?submarineDisplayCache.Error:"Checking paired fleets…");return;
            }
            if(stale){
                ImGui.SameLine();
                ImGui.TextDisabled(submarineDisplayCache.Error.Length!=0?"Paired fleet data unavailable":"Refreshing…");
                if(submarineDisplayCache.Error.Length!=0 && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip(submarineDisplayCache.Error);
            }
            var prepared=config.WorkshopQueues.FirstOrDefault(q=>q.Character==draft.Owner)?.UpgradeBatches;
            if(draft.Only==null && ImGui.Button("All submarine supplies · combined round…",new System.Numerics.Vector2(-1,0))){
                OpenPreparedDelivery(prepared??[],true);return;
            }
            if(prepared is {Length:>0}){
                if(ImGui.Button("Prepared upgrades + spares…",new System.Numerics.Vector2(-1,0))){
                    OpenPreparedDelivery(prepared);return;
                }
            }else ImGui.TextDisabled("Save a Submarine upgrades review to deliver finished builds here.");
            if(ImGui.RadioButton("SSSS · Shark",!workshopUpgradeKit))workshopUpgradeKit=false;
            ImGui.SameLine();
            if(ImGui.RadioButton("SSSU · upgrade bridge",workshopUpgradeKit))workshopUpgradeKit=true;
            ImGui.SameLine();
            bool refresh=ImGui.SmallButton("Refresh");
            if(draft.Only!=null || draft.Excluded.Count>0){
                ImGui.TextDisabled(draft.Only!=null?$"Workshop selection · {draft.Only.Count} slots":
                    $"{draft.Excluded.Count} workshop slots excluded");
                ImGui.SameLine();
                if(ImGui.SmallButton("Include all slots")){draft.Only=null;draft.Excluded.Clear();draft.Slots=null;}
            }
            var slots=stale?draft.Slots!:KnownKits(view.Index,refresh || draft.Slots==null,planning:true);
            if(!draft.Choosing && draft.Only==null && DrawFirstKitOptions(view.Index,draft.Excluded)){
                slots=KnownKits(view.Index,planning:true);
            }
            draft.Refresh(slots,view.Roster);
            var source=draft.Contacts.FirstOrDefault(c=>c.Id==roundLiveRecipient);
            if(source==null || !source.Synced || source.Character.ContentId!=Player.ContentId.ToString() ||
                CurrentSharedCharacter()?.Id!=source.Id || roundStock==null){
                ImGui.TextWrapped("Waiting for the carrier's paired character, service account and loaded bags.");return;
            }
            var scoped=slots.Where(s=>!draft.Excluded.Contains((s.Fc,s.Number))).ToArray();
            ImGui.TextWrapped($"Carrier · {source.Label} · {scoped.Length} open · {scoped.Count(s=>s.Supplied)} supplied");
            if(draft.Choosing){DrawKitRecipients(draft,slots,source);return;}
            var accounts=draft.Choices.GroupBy(o=>o.Member.Account)
                .OrderBy(g=>g.First().Member.SameService(source))
                .ThenByDescending(g=>g.Count(o=>o.Slot.Holder?.Owner==o.Member.Id))
                .ThenBy(g=>g.First().Member.AccountLabel).ToArray();
            if(draft.Account=="" && accounts.Length>0)
                draft.SwitchAccount(accounts.FirstOrDefault(g=>g.Key==roundRecipientsAccount)?.Key??accounts[0].Key);
            var account=draft.Account;
            if(DrawReceivingAccount(accounts.Select(g=>(g.Key,g.First().Member.AccountLabel+
                (g.First().Member.SameService(source)?" · via second carrier":""))).ToArray(),ref account)){
                draft.SwitchAccount(account);deliveryNotice="";
            }
            var group=accounts.FirstOrDefault(g=>g.Key==draft.Account);
            bool edited=group!=null && DrawKitChoices(draft,group.ToArray());
            if(edited){
                // Reallocate before computing any target. The chosen bags may change
                // bridge type, credits and the supplies reserved for sibling slots.
                kitRefresh=default;deliveryNotice="";
                slots=KnownKits(view.Index,planning:true);
                draft.Refresh(slots,view.Roster);
                if(roundStock==null || roundLiveRecipient!=source.Id){
                    ImGui.TextWrapped("Waiting for the carrier's bags.");return;
                }
            }
            if(ImGui.SmallButton("Choose by slot…")){draft.Choosing=true;draft.FocusFc="";return;}
            if(kitRecipients.Count>0){
                SameLineIfFits(200);
                ImGui.TextDisabled("Workshop assignments kept for this session");
            }
            var own=draft.Rows.FirstOrDefault(t=>t.Receiver?.Id==source.Id);
            if(own?.NeedsVisit==true)DrawDeliveryLine(DeliverySummary("Carrier’s own slot still needs",own.Missing));
            foreach(var t in draft.Rows.Where(t=>t.NeedsVisit && !t.Available))
                ImGui.TextWrapped($"{t.Company} · slot {string.Join(", ",t.Slots)} · {t.Receiver?.Label??"Recipient unavailable"} · sync this member or choose another recipient.");
            if(group==null){
                ImGui.TextWrapped(accounts.Length>0?"Choose a receiving account.":draft.Rows.Any(t=>t.NeedsVisit)?
                    "No other eligible recipients.":"No deliveries needed for these slots.");
                return;
            }
            bool same=group.First().Member.SameService(source);
            ImGui.Checkbox("Skip floaters without FC estate teleport",ref draft.Estate);
            var carriers=draft.Contacts.Where(c=>c.Synced && !c.SameService(source) &&
                (same || c.Account==draft.Account)).ToArray();
            bool newCarrier=DrawSecondCarrier(carriers,ref draft.Relay,same);
            if(newCarrier){
                draft.Back.SwitchAccount("");
                if(!same && draft.Relay.Length>0){
                    draft.Back.SwitchAccount(source.Account);
                    // Default to remaining kits with a clear recipient on this account.
                    // A checked outbound slot can never also be sent on the way back.
                    int ambiguous=draft.Back.Selection.SelectShown(draft.ReturnOptions(source.Account)
                        .Where(o=>o.Slot.Holder?.Owner!=source.Id && (!kitRecipients.TryGetValue(o.Key,out var picked) ||
                            picked==o.Member.Pick)));
                    if(ambiguous>0)draft.Back.SelectionNote=$"Choose a recipient for {ambiguous} more slots.";
                }
                kitRefresh=default;deliveryNotice="";
                draft.Refresh(KnownKits(view.Index,planning:true),view.Roster);
            }
            if(same || draft.Relay.Length>0){
                var relay=carriers.FirstOrDefault(c=>c.Id==draft.Relay);
                if(relay==null){ImGui.TextWrapped("Choose a synced second carrier with FC estate access.");return;}
                if(DeliveryTeleport.Blocked(relay.Character)){
                    ImGui.TextWrapped(relay.Label+" · "+DeliveryTeleport.Note(relay.Character)+". Choose another second carrier.");
                    return;
                }
                if(!same){
                    if(draft.Back.SelectionNote.Length>0)ImGui.TextWrapped(draft.Back.SelectionNote);
                    ImGui.PushID("returnKits");
                    bool changed=false;
                    if(ImGui.TreeNode($"Return to {source.AccountLabel} · {draft.Back.Selection.Count} slots selected###returnKitsList")){
                        changed=DrawKitChoices(draft.Back,draft.ReturnOptions(source.Account));
                        ImGui.TreePop();
                    }
                    ImGui.PopID();
                    if(changed){
                        kitRefresh=default;deliveryNotice="";
                        draft.Refresh(KnownKits(view.Index,planning:true),view.Roster);
                    }
                }
                if((same?draft.Selected:draft.Back.Selected).Length==0){
                    ImGui.TextWrapped("Select the remaining slots on the original account or choose one-way delivery.");return;
                }
                DeliveryRelayPlan Build(bool preview){
                    var stock=ManualStock(source.Id,relay.Id);
                    var hold=KitCarrierReserve(draft,source);
                    var protectedRows=draft.Rows.Where(r=>r.Receiver?.Id!=source.Id)
                        .Append(new Supply.Target(source,"",source.Character.FcId,[],true,false,hold,[])).ToArray();
                    var plan=Supply.Relay(source,relay,same?[]:draft.Selected,
                        same?draft.Selected:draft.Back.Selected,protectedRows,draft.Estate,RoundOnHand,
                        stock,key=>ManualCopies(relay.Id,key));
                    if(preview)DrawDeliverySkips(stock);
                    return plan;
                }
                DrawRelayLaunch(Build(true),()=>{
                    if(!ReferenceEquals(view,GetFleetView()) || !KitViewReady(view))
                        throw new InvalidOperationException("Paired fleets changed. Review the updated delivery.");
                    draft.Refresh(KnownKits(view.Index,true,planning:true),view.Roster);
                    if(draft.Pairing!=config.PairingKey || draft.Owner!=Player.ContentId ||
                        !draft.Contacts.Any(c=>c.Pick==relay.Pick) || !draft.Contacts.Any(c=>c.Pick==source.Pick))
                        throw new InvalidOperationException("Carrier changed. Review your kit delivery.");
                    return Build(false);
                },direct=>draft.Pending=new("",draft.Selected,direct.Stops,direct.SourceReserve));
                return;
            }
            var selected=draft.Selected;
            if(selected.Length==0){ImGui.TextDisabled("Choose a recipient or use Select all shown.");return;}
            foreach(var target in selected){
                var receiver=target.Receiver!;
                foreach(var prior in kitSlots.Where(s=>s.Fc==target.Fc && target.Slots.Contains(s.Number) &&
                    s.Supplied && s.Holder?.Owner!=receiver.Id))
                    ImGui.TextWrapped($"Slot {prior.Number} already supplied on {prior.Holder!.Label}. This delivery supplies {receiver.Label} separately.");
            }
            if(ImGui.TreeNode("What each recipient needs")){
                foreach(var target in selected){
                    var receiver=target.Receiver!;
                    ImGui.PushID(receiver.Id);
                    ImGui.TextWrapped($"{receiver.Label} · {target.Company} · slot {string.Join(", ",target.Slots)}");
                    SameLineIfFits(ButtonWidth("Change…"));
                    if(ImGui.SmallButton("Change…")){draft.Choosing=true;draft.FocusFc=target.Fc;}
                    DrawDeliveryLine(DeliverySummary(target.Verified?"Need":"Unverified · up to",target.Missing));
                    ImGui.PopID();
                }
                ImGui.TreePop();
            }
            var targets=Supply.Plan(source,selected,null,draft.Rows,draft.Estate,RoundOnHand);
            if(targets.Length==0){ImGui.TextWrapped("Everyone selected is stocked.");return;}
            var reserve=KitCarrierReserve(draft,source);
            var stops=AvailableTopUps(source.Id,targets,reserve,preview:true);
            if(stops.Length==0){ImGui.TextWrapped("No available parts or credits to send.");return;}
            DrawDeliveryTotals(stops.Select(s=>(s.Recipient,s.Items,true)),true,reserve);
            ImGui.BeginDisabled(WorkshopUiBusy || !CanOpenKitDelivery);
            bool start=ImGui.Button($"Start carrier · {stops.Length} {(stops.Length==1?"recipient":"recipients")}###startKitCarrier",new Vector2(-1,0));
            ImGui.EndDisabled();
            if(start)StartKitDelivery(draft,view,source,selected,stops);
        }catch(InvalidOperationException e){deliveryNotice=e.Message;}
        finally{ImGui.EndDisabled();}
    }

    private void StartKitDelivery(KitDeliveryDraft draft,FleetView view,Supply.Contact source,
        Supply.Target[] selected,DeliveryRoundStop[] preview)
    {
        // Read both fresh stock and the slot assignments before creating the shared round.
        if(!ReferenceEquals(view,GetFleetView()) || !KitViewReady(view))
            throw new InvalidOperationException("Paired fleets changed. Review the updated delivery.");
        draft.Refresh(KnownKits(view.Index,true,planning:true),view.Roster!);
        var fresh=draft.Selected;
        var reserve=KitCarrierReserve(draft,source);
        var targets=Supply.Plan(source,fresh,null,draft.Rows,draft.Estate,RoundOnHand);
        var stops=AvailableTopUps(source.Id,targets,reserve,preview:false);
        if(!CanOpenKitDelivery || WorkshopUiBusy || draft.Owner!=Player.ContentId || draft.Pairing!=config.PairingKey ||
            roundLiveRecipient!=source.Id || roundStock==null || fresh.Length!=selected.Length ||
            !Supply.Matches(preview,stops) || !fresh.Zip(selected).All(p=>p.First.Fc==p.Second.Fc &&
                p.First.Receiver?.Pick==p.Second.Receiver?.Pick && p.First.Missing.SequenceEqual(p.Second.Missing) &&
                p.First.Slots.SequenceEqual(p.Second.Slots) && p.First.Verified==p.Second.Verified))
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
        // Spare deliveries go to an existing fleet. No new registration slot is required.
        return shipment.Spares && planned.Slots.Length==0 || RelayKitReady(leg,new(planned.Fc,planned.Slots));
    }

    private bool RelayKitReady(DeliveryLeg leg,DeliveryKitCheck planned)
    {
        var recipient=DeliveryCharacter(leg.To);
        if(recipient==null || recipient.FcMember==false || recipient.FcId!=planned.Fc || planned.Slots.Length==0)
            throw new InvalidOperationException("Submarine recipient changed. Review this delivery.");
        if(GetFleetView()?.Index is not {} index || submarineDisplayCache.Busy){
            deliveryNotice="Verifying the recipient’s open submarine slots.";
            return false;
        }
        // The second carrier receives the reviewed slot number in the shared round.
        // Either side still rejects the stop if a vessel has since been registered.
        bool first=planned.Slots is [1] && (kitRecipientPairing==config.PairingKey && firstKitPlans.Contains(planned.Fc) ||
            leg.TopUp && leg.Kit is {Slots:[1]} checkedKit && checkedKit.Fc==planned.Fc);
        if(!index.KitStillOpen(planned.Fc,planned.Slots,first))
            throw new InvalidOperationException("The submarine slot changed. Rebuild this delivery from the workshop.");
        return true;
    }
}
