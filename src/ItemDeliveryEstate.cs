using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private DateTimeOffset roundFcNegativeAt,roundFcProbe;
    private unsafe bool? RoundFcTeleport(DateTimeOffset now)
    {
        if(now<roundFcProbe)return null;
        roundFcProbe=now.AddSeconds(1);
        var unlocked=ReadCurrentTeleport();
        if(unlocked==null)return null;
        if(Player.CurrentWorld.RowId!=Player.HomeWorld.RowId)return false;
        if(unlocked==false)return false;
        var telepo=FFXIVClientStructs.FFXIV.Client.Game.UI.Telepo.Instance();
        if(telepo==null||telepo->ActiveTeleportRequest)return null;
        telepo->UpdateAetheryteList();
        var owned=EstateDestinationHouse(2);
        var hasEstate=AddressOf(owned)!=null;
        bool populated=false;
        foreach(var entry in telepo->TeleportList){
            if(entry.AetheryteId==0)continue;
            populated=true;
            if(hasEstate && entry.HouseId.Id==owned.Id)return true;
        }
        if(!populated){roundFcNegativeAt=default;return null;}
        if(roundFcNegativeAt==default)roundFcNegativeAt=now;
        return now-roundFcNegativeAt>=TimeSpan.FromSeconds(3)?false:null;
    }
    private unsafe Address? RecipientFcAddress() => AddressOf(EstateDestinationHouse(2));

    private bool? AtReceiverEstate(Address? address) =>
        address is { DistrictName: { Length: > 0 } district }
            ? AtDeliveryEstate(address.WorldId,district,address.Ward,address.Plot) : false;

    // Delivery runs before the garden address is refreshed. Read the current
    // outdoor ward directly. Unknown while loading must never buy a teleport.
    private unsafe bool? AtDeliveryEstate(uint world,string district,int ward,int plot)
    {
        if(!Player.IsLoaded || Objects.LocalPlayer is not {} self || Player.CurrentWorld.RowId==0 ||
            Client.TerritoryType==0 || Player.ContentId==0)return null;
        if(world!=Player.CurrentWorld.RowId || !NativeHousingPolicy.Address(ward,plot) ||
           NativeHousingPolicy.District(district) is not {} area || Client.TerritoryType!=area.Territory)return false;
        var manager=HousingManager.Instance();
        if(manager==null || manager->CurrentTerritory==null || !manager->CurrentTerritory->IsLoaded())return null;
        if(manager->GetCurrentHousingTerritoryType()!=HousingTerritoryType.Outdoor)return false;
        var liveWard=manager->GetCurrentWard()+1;
        if(liveWard is <1 or >30)return null;
        if(liveWard!=ward)return false;
        var address=AddressOf(manager->GetCurrentHouseId());
        if(address!=null)return address.TerritoryTypeId==area.Territory &&
            CharacterTravelPolicy.MatchesEstate(address,world,district,ward,plot);

        // Streets can have no plot ID. A verified landing survives handoffs
        // and the partner's retainer trip, but never overrides another plot.
        var position=self.Position;
        if(!NativeHousingPolicy.Position(position))return null;
        if(lastEstateLanding?.Matches(Player.ContentId,world,area.Territory,ward,plot,position)==true)return true;
        var geometry=LoadHousingGeometry(area);
        if(!geometry.IsCompleted)return null;
        if(!geometry.IsCompletedSuccessfully)
            throw new InvalidOperationException("Cannot verify the delivery entrance in this ward. Check the housing layout before retrying.");
        return NativeHousingPolicy.CanWalkFromPlot(plot,null,position,geometry.Result.Placards,geometry.Result.InteriorLandings);
    }

    private bool ReceiverAtMeeting(DateTimeOffset now)
    {
        var estate=RecipientFcAddress();
        var atEstate=AtReceiverEstate(estate);
        if(!atEstate.HasValue){deliveryNotice="Checking the FC meeting point.";return false;}
        if(atEstate.Value)return true;
        if(estate?.DistrictName is not { Length: > 0 } district)
        {
            deliveryNotice="Waiting for the recipient’s FC estate address.";
            return false;
        }
        if(nativeHousingTrip!=null || LifestreamBusy() || now<roundEstateRetry)return false;
        var available=RoundFcTeleport(now);
        if(available!=true)
        {
            deliveryNotice=available==false?"Recipient cannot teleport to the FC estate. Meet outside the FC house to continue.":"Checking the recipient’s FC estate teleport.";
            return false;
        }
        if(followSession.Armed || estateTrip!=null || nativeWorldTrip!=null)return false;
        if(TryGoSeeEstateTeleport(estate.WorldId,district,estate.Ward,estate.Plot))
        {
            roundMeetingTrip=nativeHousingTrip;
            roundEstateRetry=now.AddSeconds(15);
            deliveryNotice="Recipient travelling to "+district+" W"+estate.Ward+" P"+estate.Plot+".";
        }
        return false;
    }

    private NativeHousingTrip? roundMeetingTrip;
    private bool roundLowerStreetRequested;
    private unsafe bool TryLowerDeliveryStreet(Vector3 self,Vector3 partner)
    {
        // A visible partner can bypass normal estate routing after a resume.
        // Change streets just once, within this ward, then follow the live actor.
        if(roundWalking || roundLowerStreetRequested || !Player.IsLoaded ||
            !NavigationStreetCorridors.OnUpperTerrace(Client.TerritoryType,self,partner))return false;
        var housing=HousingManager.Instance();
        if(housing==null || housing->GetCurrentHousingTerritoryType()!=HousingTerritoryType.Outdoor)return false;
        var ward=housing->GetCurrentWard()+1;
        if(ward is <1 or >30 || nativeHousingTrip!=null)return false;
        roundLowerStreetRequested=true;
        StartNativeHousing(Player.CurrentWorld.RowId,"Mist",ward,51,shardOnly:NavigationStreetCorridors.MistLowerShard);
        if(nativeHousingTrip==null)return false;
        roundMeetingTrip=nativeHousingTrip;
        deliveryNotice="Taking the lower Mist shard to reach "+gilPartnerName+".";
        return true;
    }
    private bool roundWalking;
    private DateTimeOffset roundEstateRetry;
    private void StopDeliveryWalk(string reason)
    {
        if(roundWalking)StopIndependentWalk(reason);
        roundWalking=false;
    }
    private DeliveryTradePosition? DeliveryPosition(IPlayerCharacter partner)
    {
        if(Objects.LocalPlayer is not {} self || !GameWalkingCollision.Available())return null;
        var from=self.Position;
        var to=partner.Position;
        var distance=Vector3.DistanceSquared(from,to);
        if(!float.IsFinite(distance))return null;
        return new(from,to,distance<=DeliveryTradePosition.Reach*DeliveryTradePosition.Reach &&
            independentCollision.InteractionVisible(from,to));
    }
    private void WalkToDeliveryPartner(Vector3 target,float reach,DateTimeOffset now)
    {
        // Route to the live position. Passing the player as an interaction target
        // would let the generic interaction check end this walk at 3.2 yalms.
        roundWalking=true;
        bool local=Objects.LocalPlayer is {} player && DeliveryDetour.ShortApproach(player.Position,target);
        IndependentWalk(target,reach-.25f,now,allowFlight:false,geometryOnly:local,objectRangeArrival:true);
    }
    private bool DeliveryPartnerReady(IPlayerCharacter? partner,bool sending,DateTimeOffset now)
    {
        if(partner==null || WorkflowTravelActive() || DeliveryPosition(partner) is not {} position){
            StopDeliveryWalk("Waiting for the delivery partner.");
            deliveryNotice="Waiting for "+gilPartnerName+" at the meeting point.";
            return false;
        }
        if(position.InRange(DeliveryTradePosition.Reach)){
            StopDeliveryWalk("Trade partner reached.");
            deliveryNotice="In range · waiting for "+gilPartnerName+" to be ready.";
            return true;
        }
        if(sending){
            if(TryLowerDeliveryStreet(position.Self,position.Partner))return false;
            WalkToDeliveryPartner(position.Partner,DeliveryTradePosition.Reach,now);
            deliveryNotice=$"Approaching {gilPartnerName} · {Vector3.Distance(position.Self,position.Partner):0.0} yalms";
        }else{
            deliveryNotice="Waiting for "+gilPartnerName+" to walk closer.";
        }
        return false;
    }
    private void ResetRoundApproach()
    {
        ResetEarlyCollectionTravel();
        workflowRecovery.Observe(DateTimeOffset.UtcNow,"Delivery meeting",false,"");
        deliveryOfferRefresh=default;
        deliveryUnavailableStops.Clear();
        rejectedDeliveryWorld=null;
        deliveryDetourOffer=null;
        deliveryPublicTeleport=null;
        StopCollectionExit();
        if(roundMeetingTrip!=null && nativeHousingTrip==roundMeetingTrip)StopNativeHousing("Delivery meeting ended.");
        if(collectionMarketTrip && nativeAethernetTrip!=null)StopNativeAethernet("Collection route ended.");
        collectionMarketTrip=false;collectionTeleportAt=default;
        roundMeetingTrip=null;
        roundLowerStreetRequested=false;
        StopDeliveryWalk("Delivery approach ended.");
        if(goSeeFriendTrip?.Round==true)goSeeFriendTrip=null;
        if(nativeWorldTrip?.Owner=="delivery-round")StopNativeWorldTravel("Delivery travel ended.");
        roundEstateRetry=roundFcNegativeAt=roundFcProbe=default;
    }

    private bool RoundPartnersReady(DeliverySession session,DeliveryLeg leg,IPlayerCharacter? partner,bool sending,DateTimeOffset now)
    {
        var recipient=DeliveryCharacter(leg.To)??throw new InvalidOperationException("Recipient missing from the paired roster.");
        if(!session.Members.Values.Any(m=>m.AccountKey==leg.ToAccount && m.CharacterId==leg.To))
        {
            StopDeliveryWalk("Waiting for the assigned recipient.");
            deliveryNotice="Waiting for "+recipient.Name+" to log in.";
            return false;
        }
        if(session.Plan.Collection!=null && partner!=null)return DeliveryPartnerReady(partner,sending,now);
        if(session.Plan.Collection!=null && CollectionRendezvous(session,leg,recipient,sending,now))return false;
        // Collection reverses the walking roles. The stationary donor is the
        // one who needs to get from the workshop to the outdoor meeting point.
        if(session.Plan.Collection!=null && !sending && StartCollectionExit(session,now))return false;
        if(!sending && !ReceiverAtMeeting(now))return false;
        if(partner!=null)return DeliveryPartnerReady(partner,sending,now);
        if(!sending){deliveryNotice="Waiting for the carrier at "+recipient.Name+"’s FC estate.";return false;}
        StopDeliveryWalk("Trade partner moved out of sight.");
        if(nativeHousingTrip!=null || nativeWorldTrip!=null || goSeeFriendTrip!=null || LifestreamBusy())return false;
        if(now<roundEstateRetry)return false;
        var world=bidWorlds!.FirstOrDefault(w=>w.Name==recipient.World);
        if(world.Id==0)throw new InvalidOperationException("Recipient world unavailable.");
        if(Player.CurrentWorld.RowId!=world.Id)
        {
            if(!HasRecentWorldStatus(now)){deliveryNotice=WorldStatusWait(now);return false;}
            roundCarrierArrival=null;
            if(!StartNativeWorldTravel(world.Id,"delivery-round")){
                if(!leg.Started && leg.Armed.Count==0 && leg.Receipts.Count==0 && leg.Baseline.Count==0 &&
                    !deliveryMustReconcile && !itemTrade.Running && deliveryTrade.Length==0 && !WorkflowTravelActive()){
                    RetryMeeting(session,leg,recipient.World,now,"World travel unavailable · checking alternatives");
                    return false;
                }
                throw new InvalidOperationException(nativeTravelStatus);
            }
            if(nativeWorldTrip is {Owner:"delivery-round"} trip && trip.Service==roundServiceSlot &&
               (session.Plan.Collection!=null || leg.From==session.Plan.Carrier(session.Index)) && deliveryAccount==leg.FromAccount)
                trip.CarrierRoute=new(session.Id,session.Index,trip.Service,trip.Character,trip.Home,trip.Destination){
                    Departure=RecoveryTarget(session)
                };
            deliveryNotice="Travelling to "+recipient.World;return false;
        }
        var roster=DeliveryCharacters().Select(x=>x.Character).Where(c=>c.World==recipient.World).ToArray();
        bool SameFc(SharedCharacter c)=>recipient.FcId.Length>0 && recipient.FcId!="0" && recipient.FcId==c.FcId && c.FcMember!=false;
        var fcHouses=recipient.Houses.Concat(roster.Where(SameFc).SelectMany(c=>c.Houses))
            .Where(h=>h.Type=="Free Company house" && h.World==recipient.World && FriendEstateTravelPolicy.CanInspectFc(recipient.FcMember,recipient.FcId,h.FcId)
                && h.Ward is >=1 and <=30 && h.Plot is >=1 and <=60 && h.District.Length>0)
            .DistinctBy(h=>(h.World,h.District,h.Ward,h.Plot)).Take(2).ToArray();
        var house=fcHouses.Length==1?fcHouses[0]:null;
        var atHouse=house==null?false:AtDeliveryEstate(world.Id,house.District,house.Ward,house.Plot);
        if(!atHouse.HasValue){deliveryNotice="Checking the FC meeting point.";return false;}
        if(atHouse.Value)
        {
            deliveryNotice="At the FC estate · waiting for "+recipient.Name+" to be within sight.";
            roundEstateRetry=now.AddSeconds(3);return false;
        }
        var candidates=roster.Where(c=>c.Id==recipient.Id||SameFc(c)||house!=null && c.Name==house.OwnerName && c.FcMember!=false && (c.FcId=="" || c.FcId==recipient.FcId))
            .OrderBy(c=>c.Id==recipient.Id?0:c.FcMaster||c.Name==house?.OwnerName?1:2)
            .Select(c=>new GoSeeFriendCandidate(ulong.TryParse(c.ContentId,out var id)?id:0,c.Name,"Free Company Estate")).ToArray();
        var started=StartGoSeeFriend(world.Id,house?.District??"",house?.Ward??0,house?.Plot??0,candidates);
        if(!started && house!=null)GoSeeAddress(world.Id,house.District,house.Ward,house.Plot);
        deliveryTrip=session.Id+":"+session.Index;
        deliveryNotice=house==null?"Checking FC friends · waiting for a verified FC address.":$"{recipient.World} · {house.District} W{house.Ward} P{house.Plot}";
        roundEstateRetry=now.AddSeconds(45);
        return false;
    }
}
