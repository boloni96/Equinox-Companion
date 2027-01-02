using Dalamud.Game.ClientState.Conditions;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private string? earlyCollectionVisit;
    private bool earlyCollectionLocal;
    private DateTimeOffset earlyCollectionProbe;
    private NativeAethernetTrip? earlyCollectionMarket;

    private void ResetEarlyCollectionTravel()
    {
        if(earlyCollectionMarket!=null && earlyCollectionMarket==nativeAethernetTrip)
            StopNativeAethernet("Collection approach ended.");
        earlyCollectionMarket=null;
        earlyCollectionVisit=null;
        earlyCollectionLocal=false;
        earlyCollectionProbe=default;
    }

    // TickItemDelivery has already verified this login and both characters.
    // Only an idle receiver may move. Do not arm, negotiate or access storage.
    private void TravelWhilePreparing(DeliverySession s,DeliveryLeg leg,DateTimeOffset now)
    {
        if(earlyCollectionLocal || now<earlyCollectionProbe || s.Id!=deliveryRun || s.Index!=activeRoundLeg ||
           s.Status!="ready" || s.Paused || s.Stopped || s.Plan.Collection==null || s.Members.Count!=2 ||
           deliveryAccount!=leg.ToAccount || deliveryMustReconcile || deliveryReconcile!=null ||
           deliveryTrade.Length!=0 || TraderRunning ||
           leg.Checked || leg.Started || leg.Offered!=null || leg.Armed.Count!=0 || leg.Baseline.Count!=0 ||
           leg.Receipts.Count!=0 || leg.Reconciliation is {Count:>0} || s.Detour!=null ||
           PendingRejection(s,leg)!=null || !Player.IsLoaded || Player.ContentId==0 ||
           Player.ContentId.ToString()!=leg.ToContentId || !s.Members.TryGetValue(deliveryClientId,out var self) ||
           self.AccountKey!=leg.ToAccount || self.CharacterId!=leg.To || self.ContentId!=leg.ToContentId)return;
        var peer=s.Members.Values.FirstOrDefault(m=>m.AccountKey==leg.FromAccount &&
            m.CharacterId==leg.From && m.ContentId==leg.FromContentId);
        if(peer?.Preparing is not {} hint ||
           CollectionTravelPolicy.Resolve(leg.Id,leg.Attempt,hint.Leg,hint.Attempt,hint.Venue,peer.Seen,now,
               leg.Meeting.World,peer.Location?.World,peer.Location?.Zone??0) is not {} target)return;
        if(assignedLogin!=null || titleLoginProbe.Active || deliverySwitchRequested || followSession.Armed ||
           collectionBell!=null || collectionScan!=null || collectionExit!=null || roundWalking ||
           WorkflowTravelActive() || WorkflowTransitionBusy(now) || StorageOperationsPending() ||
           LifestreamBusy() || WorkflowWait(now)!=null || Conditions[ConditionFlag.LoggingOut] ||
           Conditions[ConditionFlag.InCombat] || Conditions[ConditionFlag.BoundByDuty] ||
           Conditions[ConditionFlag.Casting] || VisibleFollowAddon("Trade") || VisibleFollowAddon("SelectYesno"))return;

        earlyCollectionProbe=now.AddSeconds(2);
        EnsureBidWorlds();
        var world=bidWorlds!.FirstOrDefault(w=>w.Name==target.World).Id;
        var current=Player.CurrentWorld.RowId;
        if(world==0 || current==0)return;
        bool visit=current!=world && UsesWorldVisit(current,world) &&
            HasRecentWorldStatus(now) && WorldRestriction(target.World)==null &&
            !NativeTravelPolicy.PartyBlocksTravel(FollowParty.Length,FollowParty.PartyId!=0,
                Conditions[ConditionFlag.ParticipatingInCrossWorldPartyOrAlliance],false);
        var step=CollectionTravelPolicy.Next(target,WorldName(current)??"",Client.TerritoryType,
            visit,earlyCollectionVisit,earlyCollectionLocal);
        if(step==CollectionTravelPolicy.Step.Wait)return;
        try{
            // Do not take a full Main away from its bell or a full Alt away from a possible unload.
            if(!ReadItemTradeBags().Any(slot=>slot.Container<=3 && slot.Item==0))return;
            if(step==CollectionTravelPolicy.Step.Visit){
                earlyCollectionVisit=target.World;
                // Keep the normal arrival proof, leaving detours to the checked offer.
                if(CollectionWorld(world,now,true) && nativeWorldTrip?.Owner=="delivery-round")
                    deliveryNotice="Visiting "+target.World+" while the donor prepares items.";
                return;
            }
            if(step==CollectionTravelPolicy.Step.Estate){
                if(DeliveryCharacter(leg.From) is not {} donor || donor.FcMember==false ||
                   donor.World!=target.World || donor.ContentId!=leg.FromContentId)return;
                var houses=DeliveryCharacters().SelectMany(x=>x.Character.Houses)
                    .Concat(config.SharedRoster?.GardenHouses??[]);
                var house=CollectionTravelPolicy.Estate(target.World,donor.FcId,houses);
                if(house==null || NativeHousingPolicy.District(house.District)==null ||
                   AtDeliveryEstate(world,house.District,house.Ward,house.Plot)!=false)return;
                earlyCollectionLocal=true;
                if(!TryGoSeeEstateTeleport(world,house.District,house.Ward,house.Plot))
                    StartNativeHousing(world,house.District,house.Ward,house.Plot);
                if(nativeHousingTrip==null)return;
                roundMeetingTrip=nativeHousingTrip;
                deliveryNotice="Travelling to "+donor.Name+"’s FC estate while they prepare items.";
                return;
            }
            earlyCollectionLocal=true;
            if(step==CollectionTravelPolicy.Step.Market){
                if(!RequestUnlockedAethernet(26,out _))return;
                earlyCollectionMarket=nativeAethernetTrip;
            }else if(!CollectionTeleport(target.Zone,true))return;
            deliveryNotice="Travelling to the donor’s area while they prepare items.";
        }catch(InvalidOperationException error){
            earlyCollectionLocal=true;
            Log.Information("Deferring collection travel until the offer is ready. {Reason}",error.Message);
        }
    }
}
