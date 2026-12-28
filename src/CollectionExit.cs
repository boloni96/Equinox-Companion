using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed class CollectionExitTrip(string session,string leg,int attempt,ulong actor,Address estate,
        CollectionExitArea area,DateTimeOffset now)
    {
        internal readonly string Session=session,Leg=leg;
        internal readonly int Attempt=attempt;
        internal readonly ulong Actor=actor;
        internal readonly Address Estate=estate;
        internal readonly CollectionExitPolicy Route=new(area);
        internal readonly DateTimeOffset Deadline=now.AddMinutes(3);
        internal DateTimeOffset Next,MissingSince;
        internal bool Walking;
    }
    private CollectionExitTrip? collectionExit;

    private void StopCollectionExit()
    {
        if(collectionExit is {Walking:true})StopIndependentWalk("Collection exit ended");
        collectionExit=null;
    }

    private unsafe CollectionExitArea CollectionInterior(Address estate)
    {
        var manager=HousingManager.Instance();
        if(manager==null || manager->GetCurrentHousingTerritoryType() is not
            (HousingTerritoryType.Indoor or HousingTerritoryType.Workshop))return CollectionExitArea.Other;
        var inside=ReadEstateInterior(manager);
        if(inside==null)return CollectionExitArea.Unknown;
        if(!SameEstate(inside,estate) || inside.Apartment)return CollectionExitArea.Other;
        if(inside.Workshop)return CollectionExitArea.Workshop;
        return inside.Room==0?CollectionExitArea.Hall:CollectionExitArea.Other;
    }

    private bool CollectionExitEligible(DeliverySession session,DeliveryLeg leg) =>
        session.Plan.Collection!=null && session.Id==deliveryRun && !session.Paused && !session.Stopped &&
        CollectionExitPolicy.Eligible(deliveryAccount==leg.FromAccount && leg.FromContentId==Player.ContentId.ToString(),
            leg.Checked,leg.Venue,leg.Items.Length,leg.Started,leg.Armed.ContainsKey(deliveryClientId));

    private bool StartCollectionExit(DeliverySession session,DateTimeOffset now)
    {
        var leg=session.Plan.Legs[session.Index];
        if(!CollectionExitEligible(session,leg) || RecipientFcAddress() is not {} estate ||
           Player.CurrentWorld.RowId!=estate.WorldId || Player.HomeWorld.RowId!=estate.WorldId)return false;
        var area=CollectionInterior(estate);
        if(area==CollectionExitArea.Other)return false;
        if(area==CollectionExitArea.Unknown){deliveryNotice="Checking the FC interior.";return true;}
        StopDeliveryWalk("Walking outside for collection.");
        collectionExit=new(session.Id,leg.Id,leg.Attempt,Player.ContentId,estate,area,now);
        RecordTravelPrompt("Collection leaving FC on foot",new{estate.Ward,estate.Plot,area=area.ToString()});
        deliveryNotice="Walking outside to meet the carrier.";
        return true;
    }

    private unsafe void UpdateCollectionExit(CollectionExitTrip trip,DeliverySession session,DeliveryLeg leg,DateTimeOffset now)
    {
        if(now<trip.Next)return;
        if(now>=trip.Deadline)throw new InvalidOperationException("Could not reach the FC yard. Walk outside and resume the collection.");
        if(!Player.IsLoaded || Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] ||
           Objects.LocalPlayer is not {} self || Client.TerritoryType==0)return;
        if(!CollectionExitEligible(session,leg) || session.Id!=trip.Session || leg.Id!=trip.Leg ||
           leg.Attempt!=trip.Attempt || Player.ContentId!=trip.Actor || Player.CurrentWorld.RowId!=trip.Estate.WorldId ||
           !SameEstate(RecipientFcAddress(),trip.Estate))
            throw new InvalidOperationException("The donor, handoff or FC estate changed while walking outside.");
        if(TraderRunning || collectionBell!=null || collectionScan!=null || followSession.Armed ||
           Conditions[ConditionFlag.InCombat] || Conditions[ConditionFlag.BoundByDuty] || WorkflowTravelActive())
            throw new InvalidOperationException("Another activity interrupted the walk out of the FC.");
        if(Conditions[ConditionFlag.Casting] || HelperInCutscene() || StorageOperationsPending())return;

        var area=CollectionInterior(trip.Estate);
        if(area==CollectionExitArea.Other && Client.TerritoryType==trip.Estate.TerritoryTypeId){
            area=AtReceiverEstate(trip.Estate) switch {
                true=>CollectionExitArea.Yard, null=>CollectionExitArea.Unknown, _=>CollectionExitArea.Other
            };
        }
        var route=trip.Route;
        var workshop=route.Area==CollectionExitArea.Workshop;
        switch(route.Next(area,now)){
            case CollectionExitAction.Arrived:
                StopCollectionExit();
                RecordTravelPrompt("Collection reached FC yard on foot",new{trip.Estate.Ward,trip.Estate.Plot});
                deliveryNotice="Outside the FC · checking the trade partner.";
                return;
            case CollectionExitAction.NextDoor:
                if(trip.Walking)StopIndependentWalk("Reached the main hall");
                trip.Walking=false;trip.MissingSince=default;trip.Next=now.AddSeconds(1);
                deliveryNotice="In the FC hall · looking for the front door.";
                return;
            case CollectionExitAction.Stop:
                throw new InvalidOperationException("FC exit could not be verified. Walk outside and resume the collection.");
            case CollectionExitAction.Wait:
                deliveryNotice=workshop?"Waiting for the FC main hall.":"Waiting for the FC yard.";
                return;
            case CollectionExitAction.Confirm:
                var prompt=(AddonSelectYesno*)KeyboundAddon("SelectYesno");
                if(prompt==null || !prompt->IsReady || !prompt->IsVisible || prompt->PromptText==null)return;
                var expected=workshop
                    ? DataManager.GetExcelSheet<NativeEventQuestText>(name:"custom/002/CmnDefHousingWorkshopExit_00225")
                        .GetRowOrDefault(0)?.Text??""
                    : DataManager.GetExcelSheet<Lumina.Excel.Sheets.Warp>().GetRowOrDefault(131149)?.Question.ToString()??"";
                var actual=TravelMenuText(prompt->PromptText->NodeText.StringPtr)??"";
                var target=Objects.FirstOrDefault(o=>o.GameObjectId==route.Door && o.ObjectKind==ObjectKind.EventObj);
                if(target==null || Targets.Target is {} selected && selected.GameObjectId!=route.Door ||
                   !InteractionApproachPolicy.WithinDistance(self.Position,target.Position,InteractionLimit(target)) ||
                   !route.CanConfirm(target.GameObjectId,target.BaseId,expected,actual,now))
                    throw new InvalidOperationException("The FC exit prompt or target changed. Check the open dialog.");
                if(NativeEventButton((AtkUnitBase*)prompt,prompt->YesButton)){
                    route.Confirm(now);
                    RecordTravelPrompt("Collection exit confirmed",new{route.ExitId,route.Door});
                }
                return;
        }
        if(VisibleFollowAddon("SelectYesno") || QuestConversationVisible() || VisibleFollowAddon("Trade") ||
           VisibleFollowAddon("RetainerList") || Conditions[ConditionFlag.OccupiedSummoningBell])
            throw new InvalidOperationException("Finish the open conversation before leaving the FC.");
        if(!trip.Walking && WorkflowWait(now) is {} wait){deliveryNotice=wait;return;}
        var exits=Objects.Where(o=>o.ObjectKind==ObjectKind.EventObj && o.IsTargetable && o.BaseId==route.ExitId)
            .Take(2).ToArray();
        if(exits.Length!=1){
            if(trip.Walking){StopIndependentWalk("Waiting for the FC exit");trip.Walking=false;}
            if(trip.MissingSince==default)trip.MissingSince=now;
            if(now-trip.MissingSince>TimeSpan.FromSeconds(15))
                throw new InvalidOperationException("Could not identify a unique FC exit. Walk outside and resume the collection.");
            deliveryNotice=workshop?"Looking for the stairs to the main hall.":"Looking for the FC front door.";
            return;
        }
        trip.MissingSince=default;
        var door=exits[0];
        deliveryNotice=workshop?"Walking to the stairs to the main hall.":"Walking to the FC front door.";
        if(!TargetWithinInteractionRange(door)){
            trip.Walking=true;
            try{
                IndependentWalk(door.Position,InteractionLimit(door),now,allowFlight:false,
                    interactionTarget:door,geometryOnly:true,useInteractionRegion:true);
            }catch(InvalidOperationException ex) when(ex is CollisionGeometryLoadingException ||
                ex.Message==CollisionGeometryLoadingException.LoadingMessage){
                StopIndependentWalk(ex.Message);trip.Walking=false;
            }
            return;
        }
        if(trip.Walking){StopIndependentWalk("Reached the FC exit");trip.Walking=false;}
        var system=TargetSystem.Instance();
        if(system==null || !route.Interacted(door.GameObjectId,door.BaseId,now))return;
        Targets.Target=door;
        RecordTravelPrompt("Collection exit interaction",new{route.ExitId,route.Door,territory=Client.TerritoryType});
        system->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)door.Address,false);
        deliveryNotice=workshop?"Leaving the company workshop.":"Leaving the FC hall.";
    }
}
