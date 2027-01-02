using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private sealed record RejectedVisit(string Session,int Leg,string Id,int Attempt,string World,DateTimeOffset At,
        DeliveryCarrierRoute? Returned=null);
    private RejectedVisit? rejectedDeliveryWorld;
    private sealed record PublicOffer(string Session,int Leg,string Id,int Attempt,ulong Actor,uint Source,
        DateTimeOffset At,string[] Worlds,Dictionary<string,uint> Stops);
    private PublicOffer? deliveryDetourOffer;
    private (uint World,uint Stop,DateTimeOffset At)? deliveryPublicTeleport;
    private DateTimeOffset deliveryOfferRefresh;
    private string deliverySpaceRequest="";
    private DateTimeOffset deliverySpaceRetry;
    private readonly Dictionary<string,DateTimeOffset> deliveryUnavailableStops=[];
    private static bool AdaptiveDelivery(DeliverySession s)=>s.Members.Count==2 && s.Members.Values.All(x=>x.Recovery==1);

    private void CheckDeliverySpace(DeliverySession s,DeliveryLeg leg,TradeBagSlot[] bags,DateTimeOffset now)
    {
        if(!AdaptiveDelivery(s)){
            deliveryNotice="Waiting for bag space · automatic splits require Journal 7.11.348 and both clients on 0.5.1.1049 or later.";
            return;
        }
        if(leg.Armed.Count!=0 || leg.Baseline.Count!=0 || leg.Receipts.Count!=0 || leg.Tail!=null ||
           !s.Members.Values.Any(m=>m.AccountKey==leg.FromAccount && m.CharacterId==leg.From &&
             m.ContentId==DeliveryCharacter(leg.From)?.ContentId && now-m.Seen<TimeSpan.FromSeconds(15))){
            deliveryNotice="Checking space and both delivery participants.";return;
        }
        var fit=CollectionPolicy.Fit(leg.Items,bags,id=>OrganizerStackLimit(id));
        bool later=s.Plan.Round && !leg.SpaceRetry && s.Index!=s.Plan.HandoffIndex &&
            s.Plan.Legs.ElementAtOrDefault(s.Index+1)?.From==leg.From;
        if(fit.Length==0 && !later){
            deliveryNotice="No room yet · pending items saved. Free a bag slot or merge stacks to continue.";
            // Capacity can change while the receiver sorts items. No trade has started.
            deliveryActionDeadline=now.AddMinutes(15);return;
        }
        if(fit.SequenceEqual(leg.Items))return;
        string key=s.Id+"/"+leg.Id+"/"+leg.Attempt;
        if(key==deliverySpaceRequest && now<deliverySpaceRetry)return;
        deliverySpaceRequest=key;deliverySpaceRetry=now.AddSeconds(3);
        deliveryNotice=fit.Length==0?"Full bags · scheduling another visit.":"Splitting this shipment to fit the receiver's bags.";
        workflowRecovery.Record(now,"Delivery",deliveryNotice);
        DeliveryPost(new{type="fitDelivery",id=s.Id,revision=s.Revision,clientId=deliveryClientId,
            legId=leg.Id,attempt=leg.Attempt,items=fit});
    }

    private bool CheckDeliveryProgress(DeliverySession s,DeliveryLeg leg,IPlayerCharacter? partner,DateTimeOffset now)
    {
        if(!WorkflowRecovery.MayReroute(s.Status=="ready",leg.Started,leg.Armed.Count,leg.Baseline.Count,
           leg.Receipts.Count,deliveryTrade.Length!=0||itemTrade.Running,WorkflowTravelActive()||LifestreamBusy()||
           WorkflowTransitionBusy(now),s.Paused||deliveryMustReconcile) || PendingRejection(s,leg)!=null)return false;
        if(!s.Members.Values.Any(m=>m.AccountKey==leg.FromAccount&&m.CharacterId==leg.From) ||
           !s.Members.Values.Any(m=>m.AccountKey==leg.ToAccount&&m.CharacterId==leg.To))return false;
        var route=s.Detour;
        if(route!=null && (route.World==""||!route.Matches(leg.Id,leg.Attempt)))return false;
        string target=route?.World??(s.Plan.Collection!=null && leg.Venue=="current"?
            s.Members.Values.FirstOrDefault(m=>m.CharacterId==leg.From)?.Location?.World??leg.Meeting.World:leg.Meeting.World);
        // The World Visit succeeded. Keep local pathfinding and the normal trade
        // range checks in charge. Restart the absence timer if the actor leaves.
        if(partner!=null && DeliveryDetour.LocalApproach(target,WorldName(Player.CurrentWorld.RowId),
           Objects.LocalPlayer?.Position,partner.Position)){
            workflowRecovery.Observe(now,"Delivery meeting",false,"");
            return false;
        }
        var age=workflowRecovery.Observe(now,"Delivery meeting",true,
            $"{s.Id}/{leg.Id}/{leg.Attempt}/{target}/{route?.Blocked.Length}/{Player.CurrentWorld.RowId}/{Client.TerritoryType}",target);
        if(!HasRecentWorldStatus(now))return false;
        // A recipient waiting for the carrier cannot tell if the other client is
        // queueing for DC travel. Let the moving client initiate a slow-route retry.
        var moving=deliveryAccount==(s.Plan.Collection==null?leg.FromAccount:leg.ToAccount);
        if(!moving || string.IsNullOrEmpty(target))return false;
        if(CollectionTeleportPending() || !CollectionTeleportDataReady())return false;
        if(WorldRestriction(target)==null && age.TotalSeconds<(route==null?90:180))return false;
        RetryMeeting(s,leg,target,now,"Meeting unavailable · looking for a shared open World");
        return true;
    }

    private void RetryMeeting(DeliverySession s,DeliveryLeg leg,string world,DateTimeOffset now,string reason)
    {
        StopDeliveryWalk(reason);
        rejectedDeliveryWorld=new(s.Id,s.Index,leg.Id,leg.Attempt,world,now);
        deliveryHeartbeat=default;deliveryDetourOffer=null;deliveryPublicTeleport=null;
        deliveryActionDeadline=now.AddMinutes(15);
        deliveryNotice=reason;
        workflowRecovery.Record(now,"Delivery",reason+" · "+world);
    }

    private void RejectDeliveryWorld(NativeWorldTrip trip,DateTimeOffset now)
    {
        if(trip.CarrierRoute is not {} route || route.Session!=deliveryRun || route.Leg!=activeRoundLeg ||
           route.Slot!=roundServiceSlot || route.Character!=Player.ContentId || trip.Leg!=trip.Destination ||
           trip.TransferCommitted || trip.Owner!="delivery-round" || deliveryTrade.Length!=0 || itemTrade.Running ||
           deliverySessions.FirstOrDefault(s=>s.Id==deliveryRun) is not {Status:"ready",Paused:false} session ||
           session.Index!=route.Leg || session.Plan.Legs.ElementAtOrDefault(session.Index) is not {Started:false} leg ||
           leg.Armed.Count!=0 || leg.Receipts.Count!=0 || WorldName(trip.Leg) is not {Length:>0} world)return;
        if(session.Plan.Collection!=null){
            if(!leg.Checked)return;
            var target=session.Detour?.World??(leg.Venue=="current"?
                session.Members.Values.FirstOrDefault(m=>m.CharacterId==leg.From)?.Location?.World:leg.Meeting.World);
            if(target!=world)return;
        }
        var returned=leg.Baseline.Count==0 ?
            route.RejectedReturn(trip.VisitRejected,trip.Stage,trip.TransferCommitted,trip.Source,trip.Leg) : null;
        rejectedDeliveryWorld=new(session.Id,session.Index,leg.Id,leg.Attempt,world,now,returned);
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
        // A current-location donor may finish moving between the refusal and
        // the heartbeat. Journal accepts a refusal only for its active target.
        bool current=s.Plan.Collection!=null && leg.Venue=="current";
        var origin=current?s.Members.Values.FirstOrDefault(m=>m.CharacterId==leg.From &&
            m.ContentId==leg.FromContentId)?.Location?.World:null;
        return DeliveryDetour.StillBlocked(pending.World,s.Detour?.World,current,origin)?pending:null;
    }

    // Keep status and timer reads side-effect free. Retire an obsolete target
    // only in the verified handoff tick, after consuming any home login proof.
    private void RetireOldRejection(DeliverySession s,DeliveryLeg leg)
    {
        if(rejectedDeliveryWorld==null || PendingRejection(s,leg)!=null)return;
        rejectedDeliveryWorld=null;
        deliveryDetourOffer=null;
        deliveryPublicTeleport=null;
        collectionMarketTrip=false;collectionTeleportAt=default;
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
        if(telepo==null || telepo->ActiveTeleportRequest || !CollectionTeleportDataReady())return null;
        telepo->UpdateAetheryteList();
        var names=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Aetheryte>(Dalamud.Game.ClientLanguage.English);
        var stops=new Dictionary<string,uint>();
        foreach(var e in telepo->TeleportList){
            if(e.SubIndex!=0 || e.HouseId.Id!=0 || e.Ward!=0 || e.Plot!=0 || e.AetheryteId==0 ||
               names.GetRowOrDefault(e.AetheryteId) is not {IsAetheryte:true} place)continue;
            if(DeliveryDetour.PublicStop(e.AetheryteId,place.PlaceName.Value.Name.ToString()) is {} stop)
                stops[stop]=e.AetheryteId;
        }
        foreach(var blocked in deliveryUnavailableStops)
            if(blocked.Value>now)stops.Remove(blocked.Key);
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
        // The heartbeat immediately after a refusal can precede the teleport list.
        // Send the first usable offer without waiting out a second heartbeat interval.
        if(PendingRejection(s,leg)!=null || s.Detour is {World:"",Exhausted:false})deliveryHeartbeat=default;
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
        if(CollectionTeleportPending())return null;
        var blocked=PendingRejection(s,leg)?.World??"";
        bool refresh=s.Detour is {Exhausted:true} retry && now.ToUnixTimeMilliseconds()>=retry.RetryAt;
        if(blocked.Length==0 && !refresh && (s.Detour is not {World:"",Exhausted:false} d || !d.Matches(leg.Id,leg.Attempt)))return null;
        return new{legId=leg.Id,attempt=leg.Attempt,blocked,refresh,worlds=options.Worlds,stops=options.Stops.Keys.ToArray()};
    }

    private bool DeliveryDetourReady(DeliverySession s,DeliveryLeg leg,IPlayerCharacter? partner,bool moving,DateTimeOffset now)
    {
        if(WorkflowTravelActive() || LifestreamBusy() || WorkflowTransitionBusy(now))return false;
        var route=s.Detour;
        if(rejectedDeliveryWorld is {} prior && route?.Blocked.Contains(prior.World)==true)rejectedDeliveryWorld=null;
        var pending=PendingRejection(s,leg);
        if(pending==null && route==null)return false;
        // A changed World Visit restriction cannot prevent a local meeting
        // after both clients have already reached the selected fallback World.
        if(pending==null && partner!=null && route is {Exhausted:false} &&
           route.Matches(leg.Id,leg.Attempt) && !route.Blocked.Contains(route.World) &&
           DeliveryDetour.LocalApproach(route.World,WorldName(Player.CurrentWorld.RowId),
               Objects.LocalPlayer?.Position,partner.Position))
            return DeliveryPartnerReady(partner,moving,now);
        if(route is {Exhausted:true} && now.ToUnixTimeMilliseconds()<route.RetryAt){
            deliveryNotice=$"No shared destination yet · checking again in {(route.RetryAt-now.ToUnixTimeMilliseconds()+999)/1000}s.";
            if(now>=deliveryOfferRefresh){deliveryDetourOffer=null;nextAvailability=now;deliveryOfferRefresh=now.AddSeconds(45);}
            deliveryActionDeadline=now.AddMinutes(15);
            return false;
        }
        if(!HasRecentWorldStatus(now)){deliveryNotice=WorldStatusWait(now);return false;}
        var offer=DeliveryPublicOptions(s,leg,now);
        if(offer==null){deliveryNotice="Checking unlocked public aetherytes for delivery.";return false;}
        if(pending!=null || route==null || route.World==""){
            StopDeliveryWalk("Finding a shared delivery destination.");
            var world=pending?.World??route?.Blocked.LastOrDefault();
            deliveryNotice=world+" unavailable · checking shared Worlds and unlocked aetherytes.";
            if(!AdaptiveDelivery(s) && pending!=null && now-pending.At>TimeSpan.FromSeconds(25))
                deliveryNotice+=" Update Journal and both clients to retry automatically.";
            return false;
        }
        if(!route.Matches(leg.Id,leg.Attempt) || !route.ValidChoice(offer.Worlds,offer.Stops.Keys.ToArray())){
            if(route.Matches(leg.Id,leg.Attempt))
                RetryMeeting(s,leg,route.World,now,"Shared destination changed · checking another World");
            return false;
        }
        var destination=bidWorlds!.FirstOrDefault(w=>w.Name==route.World).Id;
        var stop=offer.Stops[route.Stop];
        var label=route.Stop+" @ "+route.World;
        if(Player.CurrentWorld.RowId!=destination){
            deliveryPublicTeleport=null;
            if(!CollectionWorld(destination,now,true)){
                RetryMeeting(s,leg,route.World,now,"Shared World unavailable · checking alternatives");
                return false;
            }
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
            if(now-last.At>TimeSpan.FromMinutes(2)){
                deliveryUnavailableStops[route.Stop]=now.AddMinutes(3);
                RetryMeeting(s,leg,route.World,now,"Public teleport unconfirmed · looking for another meeting point");
                return false;
            }
            deliveryNotice="Waiting for arrival at "+label;
            return false;
        }
        if(CollectionTeleportPending()){deliveryNotice="Waiting for the current teleport.";return false;}
        if(!RequestNativePublicTeleport(stop)){
            deliveryUnavailableStops[route.Stop]=now.AddMinutes(3);
            RetryMeeting(s,leg,route.World,now,"Teleport to "+label+" unavailable · checking alternatives");
            return false;
        }
        deliveryPublicTeleport=(destination,stop,now);
        deliveryNotice="Congestion fallback · teleporting to "+label;
        RecordTravelPrompt("Shared delivery meeting point",new{leg=s.Index,route.World,route.Stop,route.Blocked});
        return false;
    }
}
