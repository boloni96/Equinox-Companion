using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.Control;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private void ObserveCollectionBellMessage(string message)
    {
        if(collectionBell is not {Step:CollectionBellStep.Open} visit || !Player.IsLoaded ||
           !VentureBellPolicy.MatchesVisit(visit.Owner,Player.ContentId,visit.Territory,Client.TerritoryType,
               visit.Bell,true,VisibleFollowAddon("RetainerList")))return;
        var result=ReadBellNotice(message);
        if(result!=VentureBellResult.Unknown)visit.Notice=result;
    }

    // Both carriers and sources can arrive from a different world. Use Delivery's
    // own route proof so a DC return still requires the correct account and leg.
    private unsafe void ReachCollectionBell(CollectionBellVisit visit,DateTimeOffset now)
    {
        if(WorkflowTravelActive() || Objects.LocalPlayer is not {} player || WorkflowWait(now)!=null)return;
        if(Conditions[ConditionFlag.OccupiedSummoningBell] || VisibleFollowAddon("RetainerList"))
            throw new InvalidOperationException("Close the existing retainer visit before collecting.");
        if(Player.CurrentWorld.RowId!=visit.Home)
        {
            if(visit.Step==CollectionBellStep.Home)throw new InvalidOperationException(nativeTravelStatus);
            CollectionWorld(visit.Home,now);
            if(nativeWorldTrip==null){visit.Status=deliveryNotice;return;}
            visit.Travel=nativeWorldTrip;
            visit.Go(CollectionBellStep.Home,now,"Returning home for retainer access",1900);
            return;
        }

        var position=player.Position;
        var bell=VentureBell(position,visit.Bell);
        if(visit.Step!=CollectionBellStep.Walk)
        {
            var market=Client.TerritoryType==133;
            if(bell==null || !bell.IsTargetable || Vector3.Distance(position,bell.Position)>(market?100:30))
            {
                if(visit.Step==CollectionBellStep.Market)
                {
                    if(!nativeAethernetSucceeded)throw new InvalidOperationException(nativeAethernetStatus);
                    visit.Status="Waiting for the Shaded Bower bell";
                    return;
                }
                if(visit.Step==CollectionBellStep.Estate && now-visit.Started<TimeSpan.FromSeconds(6))return;
                while(visit.Location<2)
                {
                    var dest=EstateTravelCommand.Parse(visit.Location++==0?"ws":"epriv")!.Value;
                    if(AddressOf(EstateDestinationHouse(dest.Property)) is not {Apartment:false} address || address.WorldId!=visit.Home)continue;
                    StartEstateTravelCommand(dest,refreshYard:true);
                    if(estateTrip==null && estateHomeReturn==null)continue;
                    visit.Travel=estateTrip;
                    visit.Go(CollectionBellStep.Estate,now,"Looking for a summoning bell "+dest.Label,600);
                    return;
                }
                if(!visit.Entrust)
                {
                    var unlocked=AethernetUnlocked(26);
                    if(unlocked==null){visit.Status="Waiting for the donor's Shaded Bower unlock data";return;}
                    if(unlocked==false)
                    {
                        var idle=!StorageOperationsPending() && !independentMoving && !WorkflowTravelActive() &&
                            assignedLogin==null && !VisibleFollowAddon("Trade") && !VisibleFollowAddon("SelectYesno");
                        if(!idle){visit.Status="Waiting for the donor to finish the previous action";return;}
                        if(CollectionRetainersPolicy.SkipLockedPublicBell(visit.Entrust,visit.Location,unlocked,
                            idle,visit.Bell,visit.Confirmed,visit.Pending!=null || visit.Crystal!=null || visit.Port!=null))
                        {
                            visit.SkippedPublicBell=true;
                            visit.Go(CollectionBellStep.Leave,now,"Shaded Bower locked · skipping donor retainers");
                            return;
                        }
                        throw new InvalidOperationException("Donor bell state changed. Check the retainer visit before continuing.");
                    }
                }
                if(!RequestUnlockedAethernet(26,out var reason))throw new InvalidOperationException(reason);
                visit.Travel=nativeAethernetTrip;
                visit.Go(CollectionBellStep.Market,now,"Travelling to the public bell in Old Gridania",300);
                return;
            }
            visit.Bell=bell.GameObjectId;
            visit.Travel=null;
            visit.Territory=Client.TerritoryType;
            visit.Approach=VentureBellPolicy.Approach(visit.Territory,position,bell.Position);
            visit.Go(CollectionBellStep.Walk,now,"Approaching the summoning bell",90);
        }
        if(bell==null || !bell.IsTargetable)return;
        if(!TargetWithinInteractionRange(bell))
        {
            visit.Walking=true;
            while(visit.Waypoint<visit.Approach.Length && VentureBellPolicy.Reached(position,visit.Approach[visit.Waypoint]))
            {
                StopIndependentWalk("Reached the market approach");
                visit.Waypoint++;
            }
            if(visit.Waypoint<visit.Approach.Length)
                IndependentWalk(visit.Approach[visit.Waypoint],1.3f,now,allowFlight:false,geometryOnly:true);
            else if(OwnFleetWorkshop())
                IndependentWalk(bell.Position,3,now,allowFlight:false,geometryOnly:true,objectRangeArrival:true);
            else
                IndependentWalk(bell.Position,InteractionLimit(bell),now,allowFlight:false,interactionTarget:bell,useInteractionRegion:true);
            return;
        }
        if(visit.Walking){StopIndependentWalk("Reached the summoning bell");visit.Walking=false;}
        var pause=WorkflowPauses.Check(now);
        if(pause.Error.Length>0)throw new InvalidOperationException(pause.Error);
        if(!pause.Ready){visit.Status=pause.Status;return;}
        visit.Go(CollectionBellStep.Open,now,"Opening the retainer list",25);
        TargetSystem.Instance()->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)bell.Address,false);
    }
}
