using Dalamud.Bindings.ImGui;
using D=EquinoxCompanion.SubmarineDelivery;
using W=EquinoxCompanion.WeeklySparePlan;
using P=EquinoxCompanion.SubmarineProgression;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed class SpareDelivery(SpareReview review,SpareResult[] rows,bool estate)
    {
        internal readonly SpareReview Review=review;
        internal readonly SpareResult[] Rows=rows;
        internal string Account="",Relay="";
        internal bool Estate=estate;
        internal KitShipment? Pending;
    }
    private SpareDelivery? spareDraft;

    private void DrawSpareDelivery(SpareDelivery draft)
    {
        ImGui.TextUnformatted("Weekly 2+2 spares");
        if(DeliveryWriting || roundAction.Length!=0){ImGui.TextDisabled("Creating the delivery…");return;}
        ImGui.SameLine();
        if(ImGui.SmallButton("Back to deliveries")){spareDraft=null;deliveryNotice="";return;}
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
        if(draft.Rows.Any(r=>!contacts.Any(c=>c.Pick==r.Input.Member?.Pick && c.CanReceive(r.Input.Fleet.Id))))
            throw new InvalidOperationException("An FC operator changed. Review the weekly spare check again.");
        var groups=draft.Rows.GroupBy(r=>r.Input.Member!.Account)
            .OrderBy(g=>g.First().Input.Member!.SameService(source)).ToArray();
        if(draft.Account=="")draft.Account=groups.First().Key;
        if(DrawReceivingAccount(groups.Select(g=>(g.Key,g.First().Input.Member!.AccountLabel+$" · {g.Count()} FCs")).ToArray(),
            ref draft.Account)){draft.Relay="";deliveryNotice="";}
        var current=groups.Single(g=>g.Key==draft.Account).ToArray();
        bool same=current[0].Input.Member!.SameService(source);
        var back=same?current:draft.Rows.Where(r=>r.Input.Member!.Account==source.Account).ToArray();
        ImGui.TextWrapped($"Carrier · {source.Label} · Each stop tops up only the listed spares after checking live bags.");
        ImGui.Checkbox("Skip floaters without FC estate teleport",ref draft.Estate);
        D.Contact? relay=null;
        if(back.Length>0){
            var options=contacts.Where(c=>c.Synced && !c.SameService(source) && (same || c.Account==draft.Account) &&
                ulong.TryParse(c.Character.ContentId,out var owner) && !HasSpareTransfer(owner)).ToArray();
            if(DrawSecondCarrier(options,ref draft.Relay,same))deliveryNotice="";
            relay=options.FirstOrDefault(c=>c.Id==draft.Relay);
        }
        SpareResult[] outward=same?[]:current;
        SpareResult[] returning=same || relay!=null?back:[];
        if(same)ImGui.TextWrapped("These operators share the carrier's service account. Choose a second carrier for the handoff.");
        var shown=outward.Concat(returning).ToArray();
        if(shown.Length<draft.Rows.Length)ImGui.TextWrapped($"{draft.Rows.Length-shown.Length} operators on other accounts are outside this route.");
        foreach(var row in shown){
            var op=row.Input.Member!;
            ImGui.TextWrapped($"{op.Label} · {row.Input.Fleet.Company}"+(row.Preview?$" · R{P.Start} estimate":row.Verified?"":" · verify")+
                (returning.Contains(row)?" · return":"")+" · "+RoundAmounts(row.Order.Goal));
        }
        if(same && relay==null || draft.Relay!="" && relay==null)return;
        DeliveryRoundStop[] Stops(SpareResult[] rows)=>W.Stops(rows.Select(r=>r.Order),contacts,source.Id,draft.Estate);
        var reserve=SpareReserve(review,source.Id);
        void Recheck(){
            ValidateSpareReview(review);
            var latest=D.Contacts(config.SharedRoster!);
            if(roundLiveRecipient!=source.Id || roundStock==null || !latest.Any(c=>c.Pick==source.Pick) ||
                relay!=null && !latest.Any(c=>c.Pick==relay.Pick) ||
                !reserve.SequenceEqual(SpareReserve(review,source.Id)) || !CanOpenKitDelivery ||
                fleetRun!=null || WorkshopUiBusy || StorageOperationsPending())
                throw new InvalidOperationException("Carrier or stock changed. Review the spare route.");
        }
        if(relay!=null){
            DeliveryRelayPlan Route(){
                var second=SpareReserve(review,relay.Id);
                var stopsOut=Stops(outward);
                // A second carrier may itself be an operator short a different
                // component. Keep its existing spares in the handoff target.
                for(int i=0;i<stopsOut.Length;i++)
                    if(stopsOut[i].Recipient==relay.Id)
                        stopsOut[i]=stopsOut[i] with{Items=stopsOut[i].Items.UnionBy(second,p=>p.ItemId).ToArray()};
                return DeliveryRelayPlan.Build(source.Id,relay.Id,stopsOut,Stops(returning),true,RoundOnHand,reserve,second);
            }
            var plan=Route();
            if(plan.Returns.Length==0){ImGui.TextWrapped("Return operators already supplied. Refresh the spare check.");return;}
            bool ShortLoad(DeliveryRelayPlan route)=>D.Shortages(route.Stops,(id,key)=>RoundOnHand(id,key)??0,roundStock!,reserve).Length>0;
            if(ShortLoad(plan)){
                DrawDeliveryTotals(plan.Stops.Select(s=>(s.Recipient,s.Items,true)),true,reserve);
                ImGui.TextWrapped("Put enough tradable spares in bags for the full handoff before starting.");return;
            }
            DrawRelayLaunch(plan,()=>{
                Recheck();
                var fresh=Route();
                if(ShortLoad(fresh))throw new InvalidOperationException("Review the remaining carrier stock.");
                return fresh;
            });
            return;
        }
        DeliveryRoundStop[] Direct()=>DeliveryRoundStop.Visits(Stops(outward),true,RoundOnHand);
        var stops=Direct();
        if(stops.Length==0){ImGui.TextWrapped("All selected operators are stocked.");return;}
        DrawDeliveryTotals(stops.Select(s=>(s.Recipient,s.Items,true)),true,reserve);
        bool Short()=>D.Shortages(stops,(id,key)=>RoundOnHand(id,key)??0,roundStock!,reserve).Length>0;
        ImGui.BeginDisabled(WorkshopUiBusy || fleetRun!=null || !CanOpenKitDelivery || Short());
        bool start=ImGui.Button($"Start carrier · {stops.Length} FCs",new System.Numerics.Vector2(-1,0));
        ImGui.EndDisabled();
        if(!start)return;
        Recheck();
        if(!D.Matches(stops,Direct()) || Short())
            throw new InvalidOperationException("Recipient stock changed. Review the spare route.");
        var recipients=outward.Select(r=>new D.Target(r.Input.Member,r.Input.Fleet.Company,r.Input.Fleet.Id,
            [],r.Verified,false,r.Order.Goal,r.Order.Goal)).ToArray();
        draft.Pending=new("",recipients,stops,reserve,true);
        StartSupplyRound(source.Character,stops,true,kits:true);
    }
}
