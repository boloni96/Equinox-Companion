using System.Numerics;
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

    private bool AtReceiverEstate(Address? address) =>
        address is { DistrictName: { Length: > 0 } district } && atOutdoorEstate &&
        CharacterTravelPolicy.MatchesEstate(currentAddress,address.WorldId,district,address.Ward,address.Plot);

    private bool ReceiverAtMeeting(DateTimeOffset now)
    {
        var estate=RecipientFcAddress();
        if(AtReceiverEstate(estate))return true;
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
            roundReceiverTravel=nativeHousingTrip!=null;
            roundEstateRetry=now.AddSeconds(15);
            deliveryNotice="Recipient travelling to "+district+" W"+estate.Ward+" P"+estate.Plot+".";
        }
        return false;
    }

    private bool roundReceiverTravel;
    private bool roundWalking;
    private DateTimeOffset roundEstateRetry;
    private void ResetRoundApproach()
    {
        if(roundReceiverTravel && nativeHousingTrip!=null)StopNativeHousing("Delivery meeting ended.");
        roundReceiverTravel=false;
        if(roundWalking)StopIndependentWalk("Delivery approach ended.");
        roundWalking=false;
        if(goSeeFriendTrip?.Round==true)goSeeFriendTrip=null;
        if(nativeWorldTrip?.Owner=="delivery-round")StopNativeWorldTravel("Delivery travel ended.");
        roundEstateRetry=roundFcNegativeAt=roundFcProbe=default;
    }

    private bool RoundPartnersReady(DeliverySession session,DeliveryLeg leg,bool sending,DateTimeOffset now)
    {
        var recipient=DeliveryCharacter(leg.To)??throw new InvalidOperationException("Recipient missing from the paired roster.");
        if(!session.Members.Values.Any(m=>m.AccountKey==leg.ToAccount && m.CharacterId==leg.To))
        {
            deliveryNotice="Waiting for "+recipient.Name+" to log in.";
            return false;
        }
        if(!sending && !ReceiverAtMeeting(now))return false;
        var nearby=GilTradePartner();
        if(nearby!=null && Objects.LocalPlayer is {} self)
        {
            if(Vector3.Distance(self.Position,nearby.Position)<=5)
            {
                if(roundWalking)StopIndependentWalk("Trade partner reached.");
                roundWalking=false;
                return true;
            }
            if(sending && nativeHousingTrip==null && nativeWorldTrip==null && goSeeFriendTrip==null && !LifestreamBusy())
            {
                roundWalking=true;
                IndependentWalk(nearby.Position,3,now,allowFlight:false,interactionTarget:nearby,objectRangeArrival:true);
                deliveryNotice="Approaching "+recipient.Name;
                return false;
            }
        }
        if(!sending){deliveryActionDeadline=now.AddMinutes(15);deliveryNotice="Waiting for the carrier at "+recipient.Name+"’s FC estate.";return false;}
        if(roundWalking){StopIndependentWalk("Trade partner moved out of sight.");roundWalking=false;}
        if(nativeHousingTrip!=null || nativeWorldTrip!=null || goSeeFriendTrip!=null || LifestreamBusy())return false;
        if(now<roundEstateRetry)return false;
        var world=bidWorlds!.FirstOrDefault(w=>w.Name==recipient.World);
        if(world.Id==0)throw new InvalidOperationException("Recipient world unavailable.");
        if(Player.CurrentWorld.RowId!=world.Id)
        {
            if(!HasRecentWorldStatus(now)){deliveryNotice=WorldStatusWait(now);return false;}
            roundCarrierArrival=null;
            if(!StartNativeWorldTravel(world.Id,"delivery-round"))throw new InvalidOperationException(nativeTravelStatus);
            if(nativeWorldTrip is {Owner:"delivery-round"} trip && trip.Service==roundServiceSlot &&
               leg.From==session.Plan.Source && deliveryAccount==leg.FromAccount)
                trip.CarrierRoute=new(session.Id,session.Index,trip.Service,trip.Character,trip.Home,trip.Destination);
            deliveryNotice="Travelling to "+recipient.World;return false;
        }
        var roster=DeliveryCharacters().Select(x=>x.Character).Where(c=>c.World==recipient.World).ToArray();
        bool SameFc(SharedCharacter c)=>recipient.FcId.Length>0 && recipient.FcId!="0" && recipient.FcId==c.FcId && c.FcMember!=false;
        var fcHouses=recipient.Houses.Concat(roster.Where(SameFc).SelectMany(c=>c.Houses))
            .Where(h=>h.Type=="Free Company house" && h.World==recipient.World && FriendEstateTravelPolicy.CanInspectFc(recipient.FcMember,recipient.FcId,h.FcId)
                && h.Ward is >=1 and <=30 && h.Plot is >=1 and <=60 && h.District.Length>0)
            .DistinctBy(h=>(h.World,h.District,h.Ward,h.Plot)).Take(2).ToArray();
        var house=fcHouses.Length==1?fcHouses[0]:null;
        if(house!=null && atOutdoorEstate && currentAddress!=null &&
           CharacterTravelPolicy.MatchesEstate(currentAddress,world.Id,house.District,house.Ward,house.Plot))
        {
            deliveryNotice="At the FC estate · waiting for "+recipient.Name+" to be within sight.";
            deliveryActionDeadline=now.AddMinutes(15);
            roundEstateRetry=now.AddSeconds(3);return false;
        }
        var candidates=roster.Where(c=>c.Id==recipient.Id||SameFc(c)||house!=null && c.Name==house.OwnerName && c.FcMember!=false && (c.FcId=="" || c.FcId==recipient.FcId))
            .OrderBy(c=>c.Id==recipient.Id?0:c.FcMaster||c.Name==house?.OwnerName?1:2)
            .Select(c=>new GoSeeFriendCandidate(ulong.TryParse(c.ContentId,out var id)?id:0,c.Name,"Free Company Estate")).ToArray();
        var started=StartGoSeeFriend(world.Id,house?.District??"",house?.Ward??0,house?.Plot??0,candidates);
        if(!started && house!=null)GoSeeAddress(world.Id,house.District,house.Ward,house.Plot);
        deliveryTrip=session.Id+":"+session.Index;
        deliveryNotice=house==null?"Checking FC friends · waiting for a verified FC address.":$"{recipient.World} · {house.District} W{house.Ward} P{house.Plot}";
        if(house==null)deliveryActionDeadline=now.AddMinutes(15);
        roundEstateRetry=now.AddSeconds(45);
        return false;
    }
}
