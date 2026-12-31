using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private sealed record RejectedVisit(string Session,int Leg,string Id,int Attempt,string World,DateTimeOffset At);
    private RejectedVisit? rejectedDeliveryWorld;
    private sealed record PublicOffer(string Session,int Leg,string Id,int Attempt,ulong Actor,uint Source,
        DateTimeOffset At,string[] Worlds,Dictionary<string,uint> Stops);
    private PublicOffer? deliveryDetourOffer;
    private (uint World,uint Stop,DateTimeOffset At)? deliveryPublicTeleport;

    private void RejectDeliveryWorld(NativeWorldTrip trip,DateTimeOffset now)
    {
        if(trip.CarrierRoute is not {} route || route.Session!=deliveryRun || route.Leg!=activeRoundLeg ||
           route.Slot!=roundServiceSlot || route.Character!=Player.ContentId || trip.Leg!=trip.Destination ||
           trip.TransferCommitted || trip.Owner!="delivery-round" || deliveryTrade.Length!=0 || itemTrade.Running ||
           deliverySessions.FirstOrDefault(s=>s.Id==deliveryRun) is not {Status:"ready",Paused:false} session ||
           session.Index!=route.Leg || session.Plan.Legs.ElementAtOrDefault(session.Index) is not {Started:false} leg ||
           leg.Armed.Count!=0 || leg.Receipts.Count!=0 || WorldName(trip.Leg) is not {Length:>0} world)return;
        rejectedDeliveryWorld=new(session.Id,session.Index,leg.Id,leg.Attempt,world,now);
        deliveryHeartbeat=default;
        deliveryDetourOffer=null;
        deliveryPublicTeleport=null;
        RecordTravelPrompt("Delivery World Visit rejected",new{leg=session.Index,leg.Attempt,world});
    }

    private RejectedVisit? PendingRejection(DeliverySession s,DeliveryLeg leg)
    {
        var pending=rejectedDeliveryWorld;
        if(pending==null || pending.Session!=s.Id || pending.Leg!=s.Index || pending.Id!=leg.Id ||
           pending.Attempt!=leg.Attempt || s.Detour?.Blocked?.Contains(pending.World)==true)return null;
        return pending;
    }

    // Only build this on an actual rejection or a request from the other
    // client. Never scan the teleport list or every World on ordinary ticks.
    private unsafe PublicOffer? DeliveryPublicOptions(DeliverySession s,DeliveryLeg leg,DateTimeOffset now)
    {
        if(!HasRecentWorldStatus(now) || !Player.IsLoaded || Player.ContentId==0 || Player.CurrentWorld.RowId==0)return null;
        if(deliveryDetourOffer is {} known && known.Session==s.Id && known.Leg==s.Index && known.Id==leg.Id &&
           known.Attempt==leg.Attempt && known.Actor==Player.ContentId && known.Source==Player.CurrentWorld.RowId &&
           now-known.At<TimeSpan.FromSeconds(15))return known;
        var telepo=Telepo.Instance();
        if(telepo==null || telepo->ActiveTeleportRequest)return null;
        telepo->UpdateAetheryteList();
        var names=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Aetheryte>(Dalamud.Game.ClientLanguage.English);
        var stops=new Dictionary<string,uint>();
        foreach(var e in telepo->TeleportList){
            if(e.SubIndex!=0 || e.HouseId.Id!=0 || e.Ward!=0 || e.Plot!=0 || e.AetheryteId==0 ||
               names.GetRowOrDefault(e.AetheryteId) is not {IsAetheryte:true} place)continue;
            if(DeliveryDetour.PublicStop(e.AetheryteId,place.PlaceName.Value.Name.ToString()) is {} stop)
                stops[stop]=e.AetheryteId;
        }
        if(stops.Count==0)return null;
        EnsureBidWorlds();
        var carrier=DeliveryCharacter(s.Plan.Collection==null?leg.From:leg.To);
        var basis=bidWorlds!.FirstOrDefault(w=>w.Name==carrier?.World);
        if(basis.Id==0)return null;
        var region=TravelRegion(Player.HomeWorld.RowId);
        var canChangeDc=DcTravelRestriction()==null;
        var worlds=bidWorlds!.Where(w=>w.Id!=0 && NativeTravelPolicy.RegionReachable(region,(uint)w.Region) &&
                (canChangeDc || UsesWorldVisit(Player.CurrentWorld.RowId,w.Id)) && WorldRestriction(w.Name)==null)
            .OrderBy(w=>DeliveryDetour.Priority(w.Name,w.Dc,(uint)w.Region,basis.Name,basis.Dc,(uint)basis.Region))
            .ThenBy(w=>w.Name,StringComparer.Ordinal).Select(w=>w.Name).Distinct().Take(128).ToArray();
        return deliveryDetourOffer=new(s.Id,s.Index,leg.Id,leg.Attempt,Player.ContentId,Player.CurrentWorld.RowId,now,worlds,stops);
    }

    private object? DeliveryDetourHeartbeat(DeliverySession s,DeliveryMember member,DateTimeOffset now)
    {
        if(deliveryDetourOffer is not {} options || options.Session!=s.Id || options.Leg!=s.Index ||
           s.Status!="ready" || s.Paused || activeRoundLeg!=s.Index || deliveryMustReconcile ||
           s.Plan.Legs.ElementAtOrDefault(s.Index) is not {Started:false} leg || leg.Armed.Count!=0 ||
           leg.Id!=options.Id || leg.Attempt!=options.Attempt || deliveryTrade.Length!=0 || itemTrade.Running ||
           !Player.IsLoaded || Player.ContentId!=options.Actor || Player.CurrentWorld.RowId!=options.Source ||
           member.CharacterId!=(member.AccountKey==leg.FromAccount?leg.From:leg.To) ||
           member.ContentId!=Player.ContentId.ToString() || now-options.At>=TimeSpan.FromSeconds(15) ||
           !HasRecentWorldStatus(now))return null;
        var blocked=PendingRejection(s,leg)?.World??"";
        if(blocked.Length==0 && (s.Detour is not {World:"",Exhausted:false} d || !d.Matches(leg.Id,leg.Attempt)))return null;
        return new{legId=leg.Id,attempt=leg.Attempt,blocked,worlds=options.Worlds,stops=options.Stops.Keys.ToArray()};
    }

    private bool DeliveryDetourReady(DeliverySession s,DeliveryLeg leg,IPlayerCharacter? partner,bool moving,DateTimeOffset now)
    {
        if(WorkflowTravelActive() || LifestreamBusy() || WorkflowTransitionBusy(now))return false;
        var pending=PendingRejection(s,leg);
        var route=s.Detour;
        if(route?.Exhausted==true){
            deliveryNotice="No common World or aetheryte available. Meet in person to continue.";
            return false;
        }
        if(!HasRecentWorldStatus(now)){deliveryNotice=WorldStatusWait(now);return false;}
        var offer=DeliveryPublicOptions(s,leg,now);
        if(offer==null){deliveryNotice="Checking unlocked public aetherytes for delivery.";return false;}
        if(pending!=null || route==null || route.World==""){
            StopDeliveryWalk("Finding a shared delivery destination.");
            var world=pending?.World??route?.Blocked.LastOrDefault();
            deliveryNotice=world+" congested · waiting for a shared meeting point.";
            if(pending!=null && now-pending.At>TimeSpan.FromSeconds(25) || route?.World=="")
                deliveryNotice+=" Requires Journal 7.11.347 and both clients on 0.5.1.1043 or later.";
            return false;
        }
        if(!route.Matches(leg.Id,leg.Attempt) || !route.ValidChoice(offer.Worlds,offer.Stops.Keys.ToArray())){
            deliveryNotice="Shared meeting point no longer available. Check World status or meet in person.";
            return false;
        }
        var destination=bidWorlds!.FirstOrDefault(w=>w.Name==route.World).Id;
        var stop=offer.Stops[route.Stop];
        var label=route.Stop+" @ "+route.World;
        if(Player.CurrentWorld.RowId!=destination){
            deliveryPublicTeleport=null;
            CollectionWorld(destination,now);
            deliveryNotice="Congestion fallback · travelling to "+label;
            return false;
        }
        if(partner!=null)return DeliveryPartnerReady(partner,moving,now);
        StopDeliveryWalk("Waiting at the public meeting point.");
        if(Objects.LocalPlayer is not {} self)return false;
        if(Objects.Any(o=>o.ObjectKind==ObjectKind.Aetheryte && o.BaseId==stop &&
           Vector3.DistanceSquared(o.Position,self.Position)<=15*15)){
            deliveryNotice="Waiting for "+gilPartnerName+" · "+label;
            return false;
        }
        if(deliveryPublicTeleport is {} last && last.World==destination && last.Stop==stop){
            if(now-last.At>TimeSpan.FromMinutes(2))throw new InvalidOperationException("Could not confirm arrival at "+label+".");
            deliveryNotice="Waiting for arrival at "+label;
            return false;
        }
        if(!RequestNativePublicTeleport(stop))throw new InvalidOperationException("Cannot teleport to "+label+".");
        deliveryPublicTeleport=(destination,stop,now);
        deliveryNotice="Congestion fallback · teleporting to "+label;
        RecordTravelPrompt("Shared delivery meeting point",new{leg=s.Index,route.World,route.Stop,route.Blocked});
        return false;
    }
}
