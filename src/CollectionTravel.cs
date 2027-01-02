using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private bool collectionMarketTrip;
    private DateTimeOffset collectionTeleportAt;

    private unsafe CollectionLocation? CollectionPosition()
    {
        if(!Player.IsLoaded || Objects.LocalPlayer is not {} actor || WorkflowTravelActive() ||
           Client.TerritoryType==0 || WorldName(Player.CurrentWorld.RowId) is not {Length:>0} world)return null;
        var housing=FFXIVClientStructs.FFXIV.Client.Game.HousingManager.Instance();
        if(atOutdoorEstate || housing!=null && (housing->IsInside() ||
            housing->GetCurrentHousingTerritoryType()==FFXIVClientStructs.FFXIV.Client.Game.HousingTerritoryType.Workshop))return null;
        var p=actor.Position;
        return float.IsFinite(p.X)&&float.IsFinite(p.Y)&&float.IsFinite(p.Z)?
            new(world,Client.TerritoryType,p.X,p.Y,p.Z):null;
    }

    private bool CollectionWorld(uint world,DateTimeOffset now,bool allowRetry=false)
    {
        StopDeliveryWalk("Changing world for collection.");
        if(world==0)throw new InvalidOperationException("The collection world is unknown.");
        if(!HasRecentWorldStatus(now)){deliveryNotice=WorldStatusWait(now);return true;}
        roundCarrierArrival=null;
        if(!StartNativeWorldTravel(world,"delivery-round")){
            if(allowRetry && nativeWorldTrip==null && !WorkflowTravelActive() && !LifestreamBusy() &&
                !WorkflowTransitionBusy(now) && !deliveryMustReconcile && deliveryTrade.Length==0 &&
                !itemTrade.Running)return false;
            throw new InvalidOperationException(nativeTravelStatus);
        }
        if(nativeWorldTrip is {Owner:"delivery-round"} trip && trip.Service==roundServiceSlot){
            var session=deliverySessions.FirstOrDefault(s=>s.Id==deliveryRun && s.Index==activeRoundLeg);
            trip.CarrierRoute=new(deliveryRun,activeRoundLeg,trip.Service,trip.Character,trip.Home,trip.Destination){
                Departure=session==null?null:RecoveryTarget(session)
            };
            if(trip.Home==trip.Destination && session?.Plan.Collection!=null &&
               session.Plan.Legs.ElementAtOrDefault(session.Index) is {Checked:false,Offered:null} stop &&
               stop.FromAccount==deliveryAccount && collectionWork is {} work && work.Session==session.Id &&
               work.Leg==stop.Id)work.HomeVisit=trip;
        }
        deliveryNotice="Travelling to "+WorldName(world);
        return true;
    }

    private bool CollectionTeleport(uint zone,bool begin)=>CollectionTeleport(zone,begin,out _);
    private unsafe bool CollectionTeleport(uint zone,bool begin,out bool waiting)
    {
        var telepo=Telepo.Instance();
        waiting=true;
        if(telepo==null || telepo->ActiveTeleportRequest || !CollectionTeleportDataReady())return false;
        telepo->UpdateAetheryteList();
        foreach(var entry in telepo->TeleportList){
            if(entry.AetheryteId==0)continue;
            waiting=false;
            if(entry.SubIndex!=0 || entry.HouseId.Id!=0 || entry.TerritoryId!=zone)continue;
            return !begin || telepo->Teleport(entry.AetheryteId,entry.SubIndex);
        }
        return false;
    }

    // Only the two participants agree the destination, after withdrawals and
    // retainer deposits have finished. The remote position never authorizes trade.
    private string CollectionVenue(DeliveryLeg leg,DeliverySession s)
    {
        var m=s.Members.Values.FirstOrDefault(x=>x.CharacterId==leg.From && x.ContentId==leg.FromContentId);
        if(m?.Location is {} loc &&
           (loc.Zone==133 || Client.TerritoryType==loc.Zone && Player.CurrentWorld.RowId!=0 &&
             WorldName(Player.CurrentWorld.RowId)==loc.World && !atOutdoorEstate || CollectionTeleport(loc.Zone,false)))return "current";
        return leg.Estate?"estate":"market";
    }

    private unsafe bool CollectionTeleportDataReady()
    {
        var state=UIState.Instance();
        return Player.IsLoaded && state!=null && state->PlayerState.IsLoaded;
    }

    private static unsafe bool CollectionTeleportPending()
    {
        var telepo=Telepo.Instance();
        return telepo==null || telepo->ActiveTeleportRequest;
    }

    private bool UnavailableCollectionVenue(DeliverySession s,DeliveryLeg route,string world,DateTimeOffset now,string reason)
    {
        // Only a checked, idle handoff can change its meeting. Never renegotiate
        // after a trade is armed or during another journey or inventory action.
        if(string.IsNullOrWhiteSpace(world) || !DeliveryDetour.MayChangeVenue(s.Status=="ready",route.Checked,
           s.Paused || deliveryMustReconcile,route.Started,route.Armed.Count,route.Baseline.Count,route.Receipts.Count,
           deliveryTrade.Length!=0 || itemTrade.Running || TraderRunning || VisibleFollowAddon("Trade")))
            throw new InvalidOperationException(reason);
        if(WorkflowTravelActive() || LifestreamBusy() || WorkflowTransitionBusy(now) || StorageOperationsPending()){
            deliveryNotice="Waiting for the current action before checking another meeting point.";
            return true;
        }
        collectionMarketTrip=false;collectionTeleportAt=default;
        RetryMeeting(s,route,world,now,reason+" · checking shared meeting points");
        return true;
    }

    // 'route' is the walking direction (carrier -> donor), not the direction
    // of the items. Normal delivery's estate navigation handles estate stops.
    private bool CollectionRendezvous(DeliverySession s,DeliveryLeg route,SharedCharacter donor,bool visitor,DateTimeOffset now)
    {
        if(WorkflowTravelActive())return true;
        var location=s.Members.Values.FirstOrDefault(m=>m.CharacterId==donor.Id && m.ContentId==donor.ContentId &&
            now-m.Seen<TimeSpan.FromSeconds(12))?.Location;
        if(route.Venue=="current" && location==null){
            StopDeliveryWalk("Waiting for the donor's current position.");
            deliveryNotice="Waiting for "+donor.Name+" to finish travelling.";return true;
        }
        var destination=route.Venue=="current"?location!.World:donor.World;
        var world=bidWorlds!.FirstOrDefault(w=>w.Name==destination).Id;
        if(Player.CurrentWorld.RowId!=world){
            if(route.Venue=="current" && !visitor)return true;
            if(!CollectionWorld(world,now,!route.Started && route.Armed.Count==0 &&
                route.Baseline.Count==0 && route.Receipts.Count==0))
                RetryMeeting(s,route,destination,now,"Collection world unavailable · checking alternatives");
            return true;
        }
        if(route.Venue=="estate")return false;
        if(route.Venue=="market" && Client.TerritoryType!=133 ||
           route.Venue=="current" && visitor && location?.Zone==133 && Client.TerritoryType!=133){
            if(collectionMarketTrip)return UnavailableCollectionVenue(s,route,destination,now,"Old Gridania arrival was not confirmed. "+nativeAethernetStatus);
            var shard=CollectionTravelPolicy.Ready(AethernetUnlocked(26),CollectionTeleportPending());
            if(shard==CollectionTravelPolicy.TeleportReadiness.Wait){
                deliveryNotice="Waiting for the current teleport and the Shaded Bower unlock check.";return true;
            }
            if(shard==CollectionTravelPolicy.TeleportReadiness.Locked)
                return UnavailableCollectionVenue(s,route,destination,now,"Shaded Bower is locked");
            if(!RequestUnlockedAethernet(26,out var reason))return UnavailableCollectionVenue(s,route,destination,now,reason);
            collectionMarketTrip=true;
            deliveryNotice="Travelling to the Shaded Bower in Old Gridania.";
            return true;
        }
        if(!visitor){
            deliveryNotice="Waiting for the carrier at the collection point.";
            return true;
        }
        if(location==null || location.World!=destination || route.Venue=="market" && location.Zone!=133){
            StopDeliveryWalk("Waiting for the donor to arrive.");
            deliveryNotice="Waiting for "+donor.Name+" to arrive.";return true;
        }
        if(Client.TerritoryType!=location.Zone){
            if(collectionTeleportAt!=default){
                if(now-collectionTeleportAt>TimeSpan.FromMinutes(2))return UnavailableCollectionVenue(s,route,destination,now,"Collection teleport was not confirmed");
                return true;
            }
            if(!CollectionTeleport(location.Zone,true,out var waiting)){
                if(waiting){deliveryNotice="Waiting for the teleport list to finish loading.";return true;}
                return UnavailableCollectionVenue(s,route,destination,now,"Cannot teleport to the donor’s current zone");
            }
            collectionTeleportAt=now;deliveryNotice="Travelling to "+donor.Name+"’s location.";return true;
        }
        var target=new Vector3(location.X,location.Y,location.Z);
        if(Objects.LocalPlayer is {} self && Vector3.Distance(self.Position,target)>4)
            WalkToDeliveryPartner(target,3f,now);
        else StopDeliveryWalk("Verifying the collection partner.");
        deliveryNotice="Looking for "+donor.Name+" at their last confirmed position.";
        return true;
    }
}
