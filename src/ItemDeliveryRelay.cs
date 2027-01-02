using Dalamud.Bindings.ImGui;
using Supply=EquinoxCompanion.SubmarineDelivery;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private static bool DrawSecondCarrier(Supply.Contact[] choices,ref string second,bool required=false)
    {
        var previous=second;
        var selected=choices.FirstOrDefault(c=>c.Id==previous);
        string label=selected==null?(required?"Choose another account":previous.Length>0?"Carrier unavailable":"None · one way"):
            selected.Label+" · "+selected.AccountLabel;
        if(selected!=null && DeliveryTeleport.Note(selected.Character) is {Length:>0} status)label+=" · "+status;
        if(ImGui.BeginCombo("Second carrier",label)){
            if(!required && ImGui.Selectable("None · one way",second.Length==0))second="";
            foreach(var member in choices.OrderBy(c=>c.Character.Name).ThenBy(c=>c.Character.World)){
                var note=DeliveryTeleport.Note(member.Character);
                ImGui.BeginDisabled(DeliveryTeleport.Blocked(member.Character));
                if(ImGui.Selectable($"{member.Label} · {member.AccountLabel}"+(note.Length>0?" · "+note:"")+"##"+member.Id,member.Id==second))
                    second=member.Id;
                ImGui.EndDisabled();
            }
            ImGui.EndCombo();
        }
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Choose a character with FC estate access. They receive the return supplies last and deliver them without another start.");
        return previous!=second;
    }

    private void DrawRelayLaunch(DeliveryRelayPlan plan,Func<DeliveryRelayPlan> rebuild,
        Action<DeliveryRelayPlan>? prepareDirect=null,Dictionary<string,DeliveryOrganizerLoad>? organizer=null)
    {
        var first=DeliveryCharacter(plan.Source);
        if(plan.Stops.Length==0){ImGui.TextWrapped("Nothing available for these recipients.");return;}
        if(plan.Returns.Length==0){
            ImGui.TextWrapped("No return stops remain. No carrier handoff needed.");
            if(first==null)return;
            DrawDeliveryTotals(plan.Stops.Select(s=>(s.Recipient,s.Items,plan.TopUp)),true,plan.SourceReserve);
            if(ImGui.Button($"Start carrier · {plan.Stops.Length} outbound stops")){
                RefreshRoundStock(force:true);
                var direct=rebuild();
                if(direct.Returns.Length>0 || roundLiveRecipient!=first.Id || first.ContentId!=Player.ContentId.ToString() ||
                    !CanOpenKitDelivery || WorkshopUiBusy || prepareDirect!=null && !plan.Matches(direct))
                    throw new InvalidOperationException("Carrier or destinations changed. Review both routes.");
                if(direct.Stops.Length==0){deliveryNotice="Nothing left to deliver.";return;}
                prepareDirect?.Invoke(direct);
                StartSupplyRound(first,direct.Stops,direct.TopUp,kits:prepareDirect!=null,organizer:organizer);
            }
            return;
        }
        var second=DeliveryCharacter(plan.SecondCarrier);
        if(second!=null && DeliveryTeleport.Blocked(second)){
            ImGui.TextWrapped(second.Name+" · "+DeliveryTeleport.Note(second)+". Choose another second carrier.");
            return;
        }
        if(first==null || second==null || first.GameAccountKey==second.GameAccountKey ||
            RoundAccount(first.Id)==RoundAccount(second.Id))
            throw new InvalidOperationException("Choose synced carriers on separate service accounts.");
        ImGui.TextWrapped($"{first.Name} · {plan.Stops.Length-1} stops → handoff to {second.Name} @ {second.World} → {plan.Returns.Length} return stops");
        var load=plan.Stops[^1];
        DrawDeliveryLine(DeliverySummary("Handoff",load.Items,plan.TopUp?load.Recipient:null,forwarding:true));
        if(plan.SecondReserve.Length>0)
            DrawDeliveryLine(DeliverySummary($"Keep on {second.Name}",plan.SecondReserve));
        if(ImGui.TreeNode("What each recipient needs")){
            foreach(var stop in plan.Stops.SkipLast(1).Concat(plan.Returns)){
                var c=DeliveryCharacter(stop.Recipient);
                DrawDeliveryLine(DeliverySummary($"{c?.Name} @ {c?.World}",stop.Items,plan.TopUp?stop.Recipient:null));
            }
            ImGui.TreePop();
        }
        DrawDeliveryTotals(plan.Stops.Select(s=>(s.Recipient,s.Items,plan.TopUp)),true,plan.SourceReserve,plan.SecondCarrier);
        ImGui.TextWrapped("Join the second client once. Both clients switch roles automatically after the handoff.");
        if(deliverySupplyProtocol<2){
            ImGui.TextWrapped(deliverySupplyProtocol==0?"Checking the Journal delivery service…":
                "Update Journal Pages to 7.11.327 and both Companions to 0.5.1.891 for automatic carrier changes.");
            return;
        }
        bool shortfall=RelayShortfall(plan);
        if(shortfall)ImGui.TextWrapped("The first carrier needs more tradable stock for this round.");
        ImGui.BeginDisabled(shortfall || !CanOpenKitDelivery || WorkshopUiBusy || roundStock==null);
        bool start=ImGui.Button("Start both routes",new System.Numerics.Vector2(-1,0));
        ImGui.EndDisabled();
        if(!start)return;
        RefreshRoundStock(force:true);
        var fresh=rebuild();
        if(!CanOpenKitDelivery || WorkshopUiBusy || CurrentSharedCharacter()?.Id!=plan.Source ||
            roundLiveRecipient!=plan.Source || first.ContentId!=Player.ContentId.ToString() || roundStock==null ||
            prepareDirect!=null && !plan.Matches(fresh) || RelayShortfall(fresh))
            throw new InvalidOperationException("Carriers, bags or recipients changed. Review the refreshed routes.");
        if(fresh.Stops.Length==0){deliveryNotice="Nothing left to deliver.";return;}
        if(fresh.Returns.Length==0){
            prepareDirect?.Invoke(fresh);
            StartSupplyRound(first,fresh.Stops,fresh.TopUp,kits:prepareDirect!=null,organizer:organizer);
            return;
        }
        CheckRoundClient();
        roundAction="createRelay";
        DeliveryPost(new {type="createRelayRound",liveStock=true,supplyProtocol=2,plan=fresh,clientId=deliveryClientId,
            accountKey=CurrentDeliveryAccount(),fingerprint=roundFingerprint,characterId=first.Id,contentId=first.ContentId});
        if(organizer is {Count:>0})TrackDeliveryPlans(first.Id,organizer.Values);
    }

    private bool RelayShortfall(DeliveryRelayPlan plan)
    {
        if(roundStock==null)return true;
        Dictionary<TradeItemKey,long> needed=[];
        foreach(var stop in plan.Stops)
            foreach(var item in stop.Items){
                var key=new TradeItemKey(item.ItemId,item.Hq);
                var held=stop.Recipient==plan.SecondCarrier?RelayOnHand(stop.Recipient,key):RoundOnHand(stop.Recipient,key);
                var need=plan.TopUp?DeliverySupplyTotal.Missing(item.Quantity,held)??0:item.Quantity;
                needed[key]=needed.GetValueOrDefault(key)+need;
            }
        foreach(var (key,count) in needed){
            if(count==0)continue;
            var keep=plan.SourceReserve.FirstOrDefault(i=>i.ItemId==key.Item && i.Hq==key.Hq)?.Quantity??0;
            if(count+keep+roundReserved.GetValueOrDefault(key.Item)>roundStock.GetValueOrDefault(key))return true;
        }
        return false;
    }
}
