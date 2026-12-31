using Dalamud.Bindings.ImGui;
using D=EquinoxCompanion.SubmarineDelivery;
using P=EquinoxCompanion.SubmarineProgression;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed class SpareDelivery(SpareReview review,SpareResult[] rows,bool estate,UpgradeLoad? upgrade=null)
    {
        internal readonly SpareReview Review=review;
        internal readonly UpgradeLoad? Upgrade=upgrade;
        internal readonly PartStop[] Rows=upgrade?.Rows??rows.Select(r=>new PartStop(r.Input.Fleet.Id,r.Input.Fleet.Company,
            r.Input.Member!,r.Order.Goal,r.Preview,r.Verified)).ToArray();
        internal readonly HashSet<string> Skipped=[];
        internal string Account="",Relay="";
        internal bool RelaySuggested;
        internal bool Estate=estate;
        internal KitShipment? Pending;
    }
    private SpareDelivery? spareDraft;

    private void DrawSpareDelivery(SpareDelivery draft)
    {
        ImGui.TextUnformatted(draft.Upgrade==null?"Weekly 2+2 spares":draft.Upgrade.Combined?"All submarine supplies":"Prepared upgrades + spares");
        if(DeliveryWriting || roundAction.Length!=0){ImGui.TextDisabled("Creating the delivery…");return;}
        ImGui.SameLine();
        if(ImGui.SmallButton("Back to deliveries")){spareDraft=null;deliveryNotice="";return;}
        if(frameRun?.Storage!=null){
            ImGui.TextWrapped(workshopStatus);
            if(ImGui.Button("Stop pickup"))StopWorkshop("Stopped by you. Check the last transfer.");
            return;
        }
        var review=draft.Review;
        if(config.SharedRoster is not {} roster || review.Pairing!=config.PairingKey || review.Owner!=Player.ContentId)
            throw new InvalidOperationException("Carrier changed. Reopen the spare check on the intended character.");
        RefreshRoundStock();
        var contacts=D.Contacts(roster);
        var source=contacts.FirstOrDefault(c=>c.Id==roundLiveRecipient);
        if(source==null || !source.Synced || source.Character.ContentId!=Player.ContentId.ToString() ||
            source.Id!=CurrentSharedCharacter()?.Id || roundStock==null){
            ImGui.TextWrapped("Waiting for the paired carrier and loaded inventory.");return;
        }
        if(draft.Rows.Any(r=>!contacts.Any(c=>c.Pick==r.Member.Pick && c.CanReceive(r.Fc))))
            throw new InvalidOperationException("An FC operator changed. Review the workshop plan again.");
        var rows=draft.Rows.Where(r=>r.Member.Id!=source.Id).ToArray();
        if(draft.Upgrade is {} load){
            bool prefer=load.PreferOwn,combined=load.Combined;
            bool update=ImGui.Checkbox("Prefer my FC operators for upgrades and spares",ref prefer);
            if(ImGui.IsItemHovered())ImGui.SetTooltip("Use a synced voyage operator from your own accounts when possible, including an eligible floater. Turn off to follow saved assignments. Registration choices stay separate.");
            if(load.SavedSubs>0)
                update|=ImGui.Checkbox("Include new registrations and Dive Credits outside the saved upgrade plan",ref combined);
            if(update){
                RefreshRoundStock(true);
                var changed=PreparedParts(load.Batches,combined,prefer);
                var next=new SpareDelivery(review,[],draft.Estate,changed){Account=draft.Account,Relay=draft.Relay,RelaySuggested=draft.RelaySuggested};
                next.Skipped.UnionWith(draft.Skipped.Where(fc=>changed.Rows.Any(r=>r.Fc==fc && r.Member.Id!=source.Id)));
                spareDraft=next;
                return;
            }
            if(load.Combined)ImGui.TextWrapped("Includes "+(workshopUpgradeKit?"SSSU / SSSS":"SSSS")+" kits and Dive Credits for selected open slots. Extra sets without a recipient stay here.");
            ImGui.TextWrapped("Upgrades and spares deduct fitted parts and accessible FC stock. Each operator gets one bag target. Frame materials stay here.");
            if(load.SavedSubs>0 && ImGui.TreeNode($"Saved upgrade plan · {load.SavedSubs} submarines · current → target")){
                foreach(var line in load.Breakdown)ImGui.TextWrapped(line);
                ImGui.TreePop();
            }
            if(load.Notes.Length>0 && ImGui.TreeNode($"Local, covered or changed · {load.Notes.Length}")){
                foreach(var note in load.Notes)ImGui.TextWrapped(note);
                ImGui.TreePop();
            }
            var companies=rows.GroupBy(r=>r.Fc).ToArray();
            if(ImGui.TreeNode($"Choose FCs · {companies.Count(g=>!draft.Skipped.Contains(g.Key))}/{companies.Length}")){
                if(ImGui.SmallButton("Select all"))draft.Skipped.Clear();
                ImGui.SameLine();
                if(ImGui.SmallButton("Clear all"))draft.Skipped.UnionWith(rows.Select(r=>r.Fc));
                foreach(var company in companies){
                    var row=company.First();
                    bool include=!draft.Skipped.Contains(row.Fc);
                    var operators=string.Join(", ",company.Select(r=>r.Member.Label));
                    if(ImGui.Checkbox($"{row.Company} · {operators}##upgrade{row.Fc}",ref include)){
                        if(include)draft.Skipped.Remove(row.Fc);else draft.Skipped.Add(row.Fc);
                    }
                }
                ImGui.TreePop();
            }
            rows=rows.Where(r=>!draft.Skipped.Contains(r.Fc)).ToArray();
        }
        if(rows.Length==0){ImGui.TextWrapped("Choose a receiving FC.");return;}
        var groups=rows.GroupBy(r=>r.Member.Account)
            .OrderBy(g=>g.First().Member.SameService(source))
            .ThenByDescending(g=>g.First().Member.SamePerson(source)).ToArray();
        if(!groups.Any(g=>g.Key==draft.Account)){draft.Account=groups.First().Key;draft.Relay="";draft.RelaySuggested=false;}
        if(DrawReceivingAccount(groups.Select(g=>(g.Key,g.First().Member.AccountLabel+$" · {g.Count()} FCs")).ToArray(),
            ref draft.Account)){draft.Relay="";draft.RelaySuggested=false;deliveryNotice="";}
        var current=groups.Single(g=>g.Key==draft.Account).ToArray();
        bool same=current[0].Member.SameService(source);
        var back=same?current:rows.Where(r=>r.Member.Account==source.Account).ToArray();
        var remaining=back.Where(r=>r.Goal.Any(i=>(RoundOnHand(r.Member.Id,new(i.ItemId,i.Hq))??0)<i.Quantity)).ToArray();
        bool requireRelay=same || draft.Upgrade!=null && remaining.Length>0;
        ImGui.TextWrapped($"Carrier · {source.Label} · Top up to the listed bag quantities.");
        ImGui.Checkbox("Skip floaters without FC estate teleport",ref draft.Estate);
        D.Contact? relay=null;
        if(remaining.Length>0){
            var options=contacts.Where(c=>c.Synced && !c.SameService(source) && (same || c.Account==draft.Account) &&
                ulong.TryParse(c.Character.ContentId,out var owner) && !HasSpareTransfer(owner)).ToArray();
            if(!draft.RelaySuggested && draft.Upgrade!=null){
                draft.RelaySuggested=true;
                draft.Relay=D.PreferredRelay(source,options,roundSecondCarrier,collectionMain==source.Id?collectionAlt:"",
                    config.DeliveryPlans.Select(p=>p.Round?.SecondCarrier??""));
            }
            if(DrawSecondCarrier(options,ref draft.Relay,requireRelay))deliveryNotice="";
            relay=options.FirstOrDefault(c=>c.Id==draft.Relay);
        }else{
            draft.Relay="";draft.RelaySuggested=false;
            if(same){ImGui.TextWrapped("All selected operators on this account are stocked.");return;}
        }
        PartStop[] outward=same?[]:current;
        PartStop[] returning=requireRelay || relay!=null?back:[];
        if(requireRelay && relay==null)ImGui.TextWrapped("Choose the second carrier for "+string.Join(", ",remaining.Select(r=>r.Member.Label))+
            (draft.Upgrade!=null?" or uncheck their FCs in Choose FCs.":"."));
        if(!same && back.Length>0 && remaining.Length==0)ImGui.TextWrapped("Your account's operators are already stocked.");
        var shown=outward.Concat(returning).ToArray();
        int outside=rows.Length-shown.Length-(remaining.Length==0?back.Length:0);
        if(outside>0 && ImGui.TreeNode($"{outside} operators outside this route · separate receiving accounts")){
            foreach(var group in groups.Where(g=>g.Key!=draft.Account && g.Key!=source.Account)){
                ImGui.TextWrapped($"{group.First().Member.AccountLabel} · {group.Count()} operators");
                foreach(var row in group)ImGui.TextWrapped($"  {row.Company} · {row.Member.Label}");
            }
            ImGui.TreePop();
        }
        foreach(var row in shown){
            var slots=row.Slots.Length==0?"":" · slots "+string.Join(", ",row.Slots);
            DrawDeliveryLine(DeliverySummary($"{row.Member.Label} · {row.Company}"+slots+(row.Preview?$" · R{P.Start} estimate":row.Verified?"":" · verify")+
                (returning.Contains(row)?" · return":""),row.Goal));
        }
        if((requireRelay || draft.Relay!="") && relay==null)return;
        if(WorkshopCargoBlocked()){
            ImGui.TextWrapped("Preview only · finish queued frame and modified work, including any pending deposit. Keep the completed rows and reopen delivery.");
            return;
        }
        DeliveryRoundStop[] Stops(PartStop[] list)=>list.Select(r=>new DeliveryRoundStop(
            r.Member.Id,r.Goal,draft.Estate && r.Member.Floater,r.Slots.Length==0?null:new DeliveryKitCheck(r.Fc,r.Slots))).ToArray();
        DeliveryItem[] Reserve(string owner){
            if(draft.Upgrade==null)return SpareReserve(review,owner);
            var own=draft.Rows.FirstOrDefault(r=>r.Member.Id==owner);
            if(own==null)return [];
            return own.Goal.Select(i=>{
                var key=new TradeItemKey(i.ItemId,false);
                var held=RoundOnHand(owner,key)??0;
                return i with{Quantity=owner==source.Id?
                    Math.Max(0,i.Quantity-Math.Max(0,held-(roundStock?.GetValueOrDefault(key)??0))):Math.Min(i.Quantity,held)};
            }).Where(i=>i.Quantity>0).ToArray();
        }
        var reserve=Reserve(source.Id);
        void Recheck(){
            if(draft.Upgrade is {} prepared){
                RefreshRoundStock(true);
                var queue=config.WorkshopQueues.FirstOrDefault(q=>q.Character==Player.ContentId);
                if(HasSpareTransfer(Player.ContentId) || WorkshopCargoBlocked() ||
                    PreparedParts(queue?.UpgradeBatches??[],prepared.Combined,prepared.PreferOwn).Stamp!=prepared.Stamp)
                    throw new InvalidOperationException("Fleet or FC stock changed. Reopen prepared deliveries.");
            }else ValidateSpareReview(review);
            var latest=D.Contacts(config.SharedRoster!);
            if(roundLiveRecipient!=source.Id || roundStock==null || !latest.Any(c=>c.Pick==source.Pick) ||
                relay!=null && !latest.Any(c=>c.Pick==relay.Pick) ||
                !reserve.SequenceEqual(Reserve(source.Id)) || !CanOpenKitDelivery ||
                fleetRun!=null || WorkshopUiBusy || StorageOperationsPending())
                throw new InvalidOperationException("Carrier or stock changed. Review the delivery plan.");
        }
        KitShipment Shipment(DeliveryRoundStop[] selected){
            var recipients=outward.Select(r=>new D.Target(r.Member,r.Company,r.Fc,
                r.Slots,r.Verified,false,r.Goal,r.Goal)).ToArray();
            return new("",recipients,selected,reserve,true);
        }
        if(relay!=null){
            DeliveryRelayPlan Route(bool preview){
                var second=Reserve(relay.Id);
                var stopsOut=Stops(outward);
                // A second carrier may itself be an operator short a different
                // component. Keep its existing spares in the handoff target.
                for(int i=0;i<stopsOut.Length;i++)
                    if(stopsOut[i].Recipient==relay.Id)
                        stopsOut[i]=stopsOut[i] with{Items=stopsOut[i].Items.UnionBy(second,p=>p.ItemId).ToArray()};
                var stock=WorkshopRouteStock(source.Id,relay.Id);
                var plan=stock.Relay(source.Id,relay.Id,stopsOut,Stops(returning),true,
                    key=>ManualCopies(relay.Id,key),reserve,second);
                if(preview)DrawDeliverySkips(stock,pickup:true);
                return plan;
            }
            DrawRelayLaunch(Route(true),()=>{
                Recheck();
                return Route(false);
            },direct=>draft.Pending=Shipment(direct.Stops));
            return;
        }
        DeliveryRoundStop[] Direct(bool preview)=>AvailableTopUps(source.Id,Stops(outward),reserve,preview,pickup:true);
        var stops=Direct(true);
        if(stops.Length==0){ImGui.TextWrapped("No deliveries needed or no available stock.");return;}
        DrawDeliveryTotals(stops.Select(s=>(s.Recipient,s.Items,true)),true,reserve);
        ImGui.BeginDisabled(WorkshopUiBusy || fleetRun!=null || !CanOpenKitDelivery);
        bool start=ImGui.Button($"Start carrier · {stops.Length} FCs",new System.Numerics.Vector2(-1,0));
        ImGui.EndDisabled();
        if(!start)return;
        RefreshRoundStock(force:true);
        Recheck();
        if(!D.Matches(stops,Direct(false)))
            throw new InvalidOperationException("Recipient stock changed. Review the delivery plan.");
        draft.Pending=Shipment(stops);
        StartSupplyRound(source.Character,stops,true,kits:true);
    }
}
