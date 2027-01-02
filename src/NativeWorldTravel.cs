using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Component.GUI;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private sealed class NativeWorldTrip
    {
        public string Id=Guid.NewGuid().ToString("N");public string Owner="command";
        public required ulong Character;public required string Name;public required uint Home,Source,Destination,Leg;
        public required int Service;public required DateTimeOffset Started;
        public DateTimeOffset Deadline=>Started.AddMinutes(30);
        public WorldAvailability? VerifiedWorldStatus;
        public DeliveryCarrierRoute? CarrierRoute;
        public bool VisitRejected,SelectingVisit,VisitRetried,VisitRetryPending,HomeVisitDeclined;
        public NativeTravelStage Stage;public DateTimeOffset Next,StageAt;
        public bool NoLogin,Arrived;
        public WorkflowLogoutGate LogoutGate=new();
        public bool PartyLeaveSent,PartyLeaveConfirmed,LogoutCommandSent,HomeReturnAcknowledged;public DateTimeOffset PartyLeaveAt;
        public bool ReturnHome,DcSelected,ContextSent,LoginSent,LoginConfirmed,GatewaySent,TransferCommitted;
        public LoginNetworkRecovery LoginRecovery = new();
        public readonly TravelLoginListGate LoginList = new();
        public DateTimeOffset LoginRequestedAt, NextWorldSelection;
        public int StaleLoginRetries;
        public readonly TravelContextRecovery ContextRecovery=new();
        public readonly HomeReturnRetry HomeRetry=new();
        public bool WorldDcRequested;public DateTimeOffset WorldDcRequestedAt;
        public uint Gateway,PreferredGateway;public bool ServiceSent,LogoutConfirmed,IntroSent;public int ApproachAttempt;public Vector3? ApproachGoal;
    }
    private NativeWorldTrip? nativeWorldTrip;
    private string nativeTravelStatus="Choose a map, aetheryte or world.";
    private Lumina.Excel.Sheets.WorldDCGroupType? TravelWorldDc(uint world)
    {
        // Lobby world zero is an unready list, not the World sheet's Dev row.
        if(world==0)return null;
        var row=DataManager.GetExcelSheet<Lumina.Excel.Sheets.World>().GetRowOrDefault(world);
        return row is {} value&&value.IsPublic&&value.TryLogicalDc(out var dc)?dc:null;
    }
    private uint TravelDc(uint world)=>TravelWorldDc(world)?.RowId??0;
    private uint TravelRegion(uint world)=>TravelWorldDc(world)?.Region.RowId??0;
    private bool UsesWorldVisit(uint source,uint destination)=>NativeTravelPolicy.UsesWorldVisit(TravelDc(source),TravelDc(destination),TravelRegion(source),TravelRegion(destination));
    private string TravelDcName(uint world)=>TravelWorldDc(world)?.Name.ToString()??"";
    private bool CanRequestWorldTravel(uint destination,out string reason)
    {
        reason="";
        var worlds=DataManager.GetExcelSheet<Lumina.Excel.Sheets.World>();
        var target=worlds.GetRowOrDefault(destination);
        var home=worlds.GetRowOrDefault(Player.HomeWorld.RowId);
        if(!Player.IsLoaded||home==null||target==null||!target.Value.IsTravelWorld()||!home.Value.TryLogicalDc(out _)){reason="Wait for your character to load and choose a public world.";return false;}
        var homeRegion=home.Value.LogicalDc().Region.RowId;
        var targetRegion=target.Value.LogicalDc().Region.RowId;
        if(NativeTravelPolicy.RegionReachable(homeRegion,targetRegion))return true;
        reason=$"Travel unavailable: a character from {home.Value.Name} cannot visit {target.Value.Name} under the supported regional travel rules. No journey started.";
        RecordTravelPrompt("Travel request rejected",new{home=Player.HomeWorld.RowId,current=Player.CurrentWorld.RowId,destination,homeRegion,targetRegion,reason});
        return false;
    }
    private void SetNativeTravelStage(NativeWorldTrip trip,NativeTravelStage stage,string message)
    {
        trip.Stage=stage;trip.StageAt=DateTimeOffset.UtcNow;trip.Next=trip.StageAt.AddMilliseconds(500);nativeTravelStatus=message;
        RecordTravelPrompt("Travel step",new{stage=stage.ToString(),message,trip.Character,trip.Service,trip.Source,trip.Destination,trip.Leg});
    }
    private void StopNativeWorldTravel(string reason,bool arrived=false)
    {
        if(nativeWorldTrip is not {} trip)return;
        trip.Arrived=arrived;
        RecordTravelPrompt("Travel stopped",new{reason,trip.TransferCommitted});nativeWorldTrip=null;
        StopIndependentWalk("Travel: "+reason);nativeTravelStatus=reason+(trip.TransferCommitted&&!arrived?" An accepted game transfer may still finish.":"");
        if(!arrived && trip.Owner=="estate"){
            estateHomeReturn=null;estateTravelStatus=nativeTravelStatus;
            if(goSeeHomeTrip is {} home && home.Actor==trip.Character && home.World==trip.Destination)
                EndGoSeeHome(nativeTravelStatus);
        }
        if(trip.Owner=="login-menu")loginTravelMessage=nativeTravelStatus;
        FollowChatNotice("TRAVEL — "+nativeTravelStatus);
        if(!arrived&&trip.Owner=="bring"&&bringTrip!=null)EndBring(nativeTravelStatus);
    }
    private unsafe bool StartNativeWorldTravel(uint destination,string owner="command")
    {
        if(nativeWorldTrip!=null||NativeGardenWalking||nativeAethernetTrip!=null||nativeHousingTrip!=null&&owner!="housing"){nativeTravelStatus="A trip is already running. Use /et stop first.";return false;}
        if(!Player.IsLoaded||Player.ContentId==0||TravelDc(destination)==0){nativeTravelStatus="Wait for your character to load and choose a public world.";return false;}
        if(!CanRequestWorldTravel(destination,out var rejection)){nativeTravelStatus=rejection;return false;}
        if(destination==Player.CurrentWorld.RowId){nativeTravelStatus="Already on "+WorldName(destination)+".";return true;}
        if(Conditions[ConditionFlag.InCombat]||Conditions[ConditionFlag.BoundByDuty]||Conditions[ConditionFlag.Casting]||Conditions[ConditionFlag.BetweenAreas]||Conditions[ConditionFlag.BetweenAreas51]||HelperInCutscene()||(QuestConversationVisible()&&!VisibleFollowAddon("SelectString"))||VisibleFollowAddon("SelectYesno")){
            nativeTravelStatus="Finish combat, duty, casting, loading or the current conversation first.";return false;
        }
        if(LifestreamBusy()||estateTrip!=null||estateHomeReturn!=null||assignedLogin!=null||titleLoginProbe.Active||loginMenuReturn.Active||independentMoving||independentSearch!=null||owner=="command"&&(QuestToolsOtherOperation()||independentQuestId!=0||eventAccountActive||gardenTendRoute!=null||shoppingTravel!=null||goSeeHomeTrip!=null||goSeeFriendTrip!=null)){nativeTravelStatus="Stop the active routine or journey before starting world travel.";return false;}
        var source=Player.CurrentWorld.RowId;var home=Player.HomeWorld.RowId;var cross=!UsesWorldVisit(source,destination);var slot=CurrentLoginServiceAccount();
        if(cross&&slot is <0 or >15){nativeTravelStatus="Identify this client's service account before DC travel (log in once with Companion).";return false;}
        var returning=cross&&NativeTravelPolicy.ReturnFirst(source,home,TravelDc(source),TravelDc(destination));
        var trip=new NativeWorldTrip{PreferredGateway=TravelCityPolicy.Preferred(config.TravelCity,config.ShoppingCity,owner=="shopping"),Owner=owner,Character=Player.ContentId,Name=Player.CharacterName,Home=home,Source=source,Destination=destination,Leg=returning?home:destination,Service=slot,Started=DateTimeOffset.UtcNow,ReturnHome=returning};
        if(TripRestriction(trip) is {} blocked){nativeTravelStatus=blocked;return false;}
        nativeWorldTrip=trip;StopIndependentWalk("Starting native travel",resetFailure:true);
        WorkflowPauses.Update(true,trip.Started);
        RecordTravelPrompt("Travel requested",new{trip.Character,trip.Name,trip.Home,trip.Source,trip.Destination,trip.Service,trip.Owner,trip.PreferredGateway});
        if(cross)BeginNativeTravelLogout(trip);else SetNativeTravelStage(trip,NativeTravelStage.Gateway,"Reaching a World Visit aetheryte");
        return true;
    }
    private static void PrepareNativeFinalLeg(NativeWorldTrip trip)
    {
        trip.Source=trip.Leg;trip.Leg=trip.Destination;trip.ReturnHome=false;
        trip.ContextRecovery.Reset();
        trip.LogoutGate=new();
        trip.LoginRecovery=new();
        trip.DcSelected=trip.ContextSent=trip.LoginSent=trip.LoginConfirmed=trip.TransferCommitted=trip.IntroSent=trip.LogoutConfirmed=trip.ServiceSent=false;
        trip.NextWorldSelection=default;trip.HomeReturnAcknowledged=false;trip.PartyLeaveSent=trip.PartyLeaveConfirmed=trip.LogoutCommandSent=false;
    }
    private unsafe void BeginNativeTravelLogout(NativeWorldTrip trip)
    {
        var ui=UIModule.Instance();if(ui==null){StopNativeWorldTravel("Game menu unavailable.");return;}
        if(trip.Stage!=NativeTravelStage.Logout)SetNativeTravelStage(trip,NativeTravelStage.Logout,trip.ReturnHome?"Returning home before the next destination":"Logging out for data-center travel");
        if(!NativeTravelPartyReady(trip,DateTimeOffset.UtcNow,true))return;
        var now=DateTimeOffset.UtcNow;
        if(!trip.LogoutGate.Ready(now,WorkflowTransitionBusy(now)))return;
        trip.LogoutGate.Sent(now);
        trip.LogoutCommandSent=true;
        using var command=new Utf8String();command.SetString("/logout");ui->ProcessChatBoxEntry(&command,0,false);
    }
    private unsafe void UpdateNativeWorldTravel(DateTimeOffset now)
    {
        if(nativeWorldTrip is not {} trip||now<trip.Next)return;
        trip.Next=now.AddMilliseconds(500);
        var started=System.Diagnostics.Stopwatch.GetTimestamp();
        try{
            if(now>=trip.Deadline)throw new InvalidOperationException("Travel exceeded 30 minutes. Check the game queue before retrying.");
            if(!trip.LoginConfirmed && TripRestriction(trip) is {} blocked)throw new InvalidOperationException(blocked);
            var loading=Conditions[ConditionFlag.BetweenAreas]||Conditions[ConditionFlag.BetweenAreas51];
            if(Player.IsLoaded&&Player.ContentId!=trip.Character)throw new InvalidOperationException("A different character loaded; no further travel was requested.");
            if(Player.IsLoaded&&NativeTravelPolicy.Arrival(trip.Character,Player.ContentId,trip.Leg,Player.CurrentWorld.RowId,loading)){
                if(trip.Owner=="delivery-round" && trip.CarrierRoute is {} route){
                    trip.CarrierRoute=route.Arrive(Player.ContentId,Player.HomeWorld.RowId,Player.CurrentWorld.RowId,
                        trip.Stage,trip.TransferCommitted,trip.LoginConfirmed);
                    if(trip.Leg==trip.Destination && deliveryRun==route.Session && activeRoundLeg==route.Leg)
                        roundCarrierArrival=trip.CarrierRoute;
                }
                if(trip.Leg==trip.Destination){var following=trip.Owner=="follow";StopNativeWorldTravel("Arrived at "+WorldName(trip.Destination)+".",arrived:true);if(following)ResumeAfterConfirmedTravel();return;}
                PrepareNativeFinalLeg(trip);
                if(UsesWorldVisit(trip.Source,trip.Destination))SetNativeTravelStage(trip,NativeTravelStage.Gateway,"Home return complete; continuing to the requested world");
                else BeginNativeTravelLogout(trip);
                return;
            }
            if(trip.Stage is not (NativeTravelStage.WorldQueue or NativeTravelStage.TransferWait or NativeTravelStage.Login)&&now-trip.StageAt>TimeSpan.FromMinutes(3))throw new InvalidOperationException("Timed out during "+trip.Stage+". Export diagnostics to include the prompts and last action.");
            if(loading){StopIndependentWalk("Waiting for travel loading");return;}
            if(trip.Stage==NativeTravelStage.Logout&&!trip.LogoutCommandSent&&Player.IsLoaded){BeginNativeTravelLogout(trip);return;}
            if(trip.Stage<=NativeTravelStage.WorldQueue){if(Player.IsLoaded)UpdateNativeSameDc(trip,now);return;}
            UpdateNativeDc(trip,now);
        }catch(Exception ex){StopNativeWorldTravel(ex.Message);}
        finally{RecordPerformanceElapsed("Travel: native world step",started);}
    }
    private unsafe void UpdateNativeSameDc(NativeWorldTrip trip,DateTimeOffset now)
    {
        if(Conditions[ConditionFlag.InCombat])throw new InvalidOperationException("Combat interrupted world travel.");
        if(trip.VisitRetryPending){
            if(!Player.IsLoaded || !NativeTravelPolicy.RetryFixedVisit(trip.Owner,trip.VisitRejected,trip.VisitRetried,
                trip.TransferCommitted,trip.Source,Player.CurrentWorld.RowId,trip.Character,Player.ContentId,
                trip.Service,CurrentLoginServiceAccount(),trip.Home==trip.Leg)){
                StopNativeWorldTravel("World Visit retry cancelled because the character, account or World changed.");
                return;
            }
            if(SellerAddon("SelectYesno")!=null || SellerAddon("WorldTravelSelect")!=null ||
               Conditions[ConditionFlag.Casting] || Conditions[ConditionFlag.BoundByDuty] || Conditions[ConditionFlag.LoggingOut] ||
               HelperInCutscene() || LifestreamBusy() || TraderRunning || StorageOperationsPending() ||
               VisibleFollowAddon("Trade") || assignedLogin!=null || independentUserPaused){
                nativeTravelStatus="Waiting for the current interaction before retrying World Visit.";
                return;
            }
            trip.VisitRetried=true;
            trip.VisitRetryPending=trip.VisitRejected=false;
            // A new list defaults to the local DC. The previous selector and
            // its timestamp belonged to the window that the game just closed.
            trip.WorldDcRequested=false;trip.WorldDcRequestedAt=default;
            trip.ApproachAttempt=0;trip.ApproachGoal=null;
            SetNativeTravelStage(trip,NativeTravelStage.Gateway,"Retrying World Visit to "+WorldName(trip.Leg));
            return;
        }
        if(trip.VisitRejected && !trip.TransferCommitted && trip.Stage==NativeTravelStage.WorldConfirm){
            if(SellerAddon("SelectYesno")!=null){
                nativeTravelStatus="World Visit rejected · check the open confirmation.";
                return;
            }
            if(!Player.IsLoaded || Player.CurrentWorld.RowId!=trip.Source)return;
            var listWindow=SellerAddon("WorldTravelSelect");
            if(listWindow!=null)listWindow->Close(true);
            // A visitor refusal belongs to this route. It never makes the
            // character's own home unavailable for storage, housing or login.
            bool visiting=NativeTravelPolicy.VisitingAnotherWorld(trip.Home,trip.Leg);
            var refusal=visiting?WorldName(trip.Leg)+" is congested":"Return to "+WorldName(trip.Leg)+" was declined";
            if(trip.Owner=="delivery-round" && visiting){
                RejectDeliveryWorld(trip,now);
                StopNativeWorldTravel(refusal+" · checking a shared meeting point.");
                return;
            }
            if(NativeTravelPolicy.RetryFixedVisit(trip.Owner,trip.VisitRejected,trip.VisitRetried,trip.TransferCommitted,
                trip.Source,Player.CurrentWorld.RowId,trip.Character,Player.ContentId,trip.Service,CurrentLoginServiceAccount(),trip.Home==trip.Leg)){
                trip.VisitRetryPending=true;
                trip.Next=now.AddSeconds(15);
                nativeTravelStatus=refusal+" · retrying the same destination in 15 seconds.";
                workflowRecovery.Record(now,"World travel",nativeTravelStatus);
                return;
            }
            // A checked meeting may move after both attempts. Unchecked donor
            // storage keeps its own final refusal, with no reassignment of home.
            if(trip.Owner=="delivery-round" && trip.VisitRetried && trip.Home==trip.Leg){
                trip.HomeVisitDeclined=true;
                RejectDeliveryWorld(trip,now);
            }
            StopNativeWorldTravel(refusal+" · World Visit was refused before the queue.");
            return;
        }
        if(trip.Stage is NativeTravelStage.Gateway or NativeTravelStage.WorldList or NativeTravelStage.WorldConfirm)
            if(!NativeTravelPartyReady(trip,now,false))return;
        if(trip.Stage==NativeTravelStage.Gateway){
            // A menu may already be open (manual interaction or a delayed game
            // response). Adopt it before movement's conversation pause gate.
            var openMenu=(AddonSelectString*)SellerAddon("SelectString");
            var selected=Targets.Target;var player=Objects.LocalPlayer;
            if(openMenu!=null&&selected!=null&&player!=null&&!Conditions[ConditionFlag.Casting]){
                var visitLabel=DataManager.GetExcelSheet<NativeEventQuestText>(name:"transport/Aetheryte").GetRowOrDefault(3)?.Text??"";
                var matches=TransportChoices((AtkUnitBase*)openMenu).Count(x=>NativeEventPolicy.Prompt(visitLabel,x));
                if(NativeTravelPolicy.AdoptAetheryteMenu(trip.Stage,selected.ObjectKind==ObjectKind.Aetheryte,selected.BaseId,
                    Vector3.Distance(player.Position,selected.Position),matches)){
                    StopIndependentWalk("World Visit aetheryte menu is open");
                    SetNativeTravelStage(trip,NativeTravelStage.AetheryteMenu,"Aetheryte menu recognized · opening World Visit");return;
                }
            }
            if(WorkflowTransitionBusy(now)||!NativeTravelMovementReady())return;
            if(Conditions[ConditionFlag.Casting])return;
            var self=Objects.LocalPlayer;if(self==null)return;
            var crystal=Objects.Where(x=>x.ObjectKind==ObjectKind.Aetheryte&&x.IsTargetable&&x.BaseId is 2 or 8 or 9).MinBy(x=>Vector3.DistanceSquared(x.Position,self.Position));
            if(crystal==null||Vector3.Distance(crystal.Position,self.Position)>100){
                if(trip.GatewaySent)return;
                var telepo=Telepo.Instance();if(telepo==null)return;telepo->UpdateAetheryteList();
                var unlocked=new List<uint>();
                foreach(var t in telepo->TeleportList)if(t.AetheryteId is 2 or 8 or 9&&t.SubIndex==0)unlocked.Add(t.AetheryteId);
                var gateway=TravelCityPolicy.Select(unlocked,trip.PreferredGateway);
                if(gateway!=0){
                    if(!telepo->Teleport(gateway,0))throw new InvalidOperationException("The game refused the city teleport.");
                    trip.GatewaySent=true;trip.Gateway=gateway;nativeTravelStatus="Teleporting to the World Visit aetheryte";
                    RecordTravelPrompt("City teleport requested",new{aetheryteId=gateway,trip.PreferredGateway,trip.Owner,fallback=trip.PreferredGateway!=0&&trip.PreferredGateway!=gateway});return;
                }
                throw new InvalidOperationException("Unlock a main aetheryte in Gridania, Limsa Lominsa or Ul'dah first.");
            }
            if(!TargetWithinInteractionRange(crystal)){
                IndependentWalk(crystal.Position,InteractionLimit(crystal),now,allowFlight:false,interactionTarget:crystal,useInteractionRegion:true);
                nativeTravelStatus="Approaching aetheryte · "+independentWalkStatus;return;
            }
            StopIndependentWalk("At World Visit aetheryte");
            if(Targets.Target?.Address!=crystal.Address){Targets.Target=crystal;return;}
            RecordTravelPrompt("Aetheryte interaction",new{crystal=crystal.BaseId,distance=Vector3.Distance(self.Position,crystal.Position),trip.ApproachAttempt});
            var system=TargetSystem.Instance();if(system==null)return;
            SetNativeTravelStage(trip,NativeTravelStage.AetheryteMenu,"Opening World Visit");
            usingSharedTravel=true;try{system->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)crystal.Address,false);}finally{usingSharedTravel=false;}return;
        }
        if(trip.Stage==NativeTravelStage.AetheryteMenu){
            var menu=(AddonSelectString*)SellerAddon("SelectString");
            if(menu==null){
                if(now-trip.StageAt<TimeSpan.FromSeconds(trip.ApproachAttempt==0?2:5))return;
                if(trip.ApproachAttempt>=2)throw new InvalidOperationException("The aetheryte menu did not open after the closer approach.");
                trip.ApproachAttempt++;trip.ApproachGoal=null;SetNativeTravelStage(trip,NativeTravelStage.Gateway,"Aetheryte did not respond; moving a little closer");return;
            }
            var label=DataManager.GetExcelSheet<NativeEventQuestText>(name:"transport/Aetheryte").GetRowOrDefault(3)?.Text??"";
            var choices=TransportChoices((AtkUnitBase*)menu);var index=choices.FindIndex(x=>NativeEventPolicy.Prompt(label,x));
            if(index<0)throw new InvalidOperationException("World Visit is not available in this aetheryte menu.");
            var list=menu->PopupMenu.PopupMenu.List;if(list==null||list->GetItemDisabledState(index))throw new InvalidOperationException("World Visit is currently disabled.");
            SetNativeTravelStage(trip,NativeTravelStage.WorldList,"Selecting "+WorldName(trip.Leg));list->DispatchItemEvent(index,AtkEventType.ListItemClick);return;
        }
        if(trip.Stage==NativeTravelStage.WorldList){
            var dialog=(AddonSelectYesno*)SellerAddon("SelectYesno");
            if(dialog!=null&&dialog->PromptText!=null&&NativeTravelPolicy.WorldPrompt(TravelMenuText(dialog->PromptText->NodeText.StringPtr)??"",WorldName(trip.Leg)??"")){
                SetNativeTravelStage(trip,NativeTravelStage.WorldConfirm,"Confirming destination "+WorldName(trip.Leg));return;
            }
            var menu=SellerAddon("WorldTravelSelect");if(menu==null)return;
            // The visible destination row is stronger evidence than a stale dropdown selection index.
            // It also handles the native return-home row while visiting another data center.
            // The game may report a rejection inside the row callback.
            trip.SelectingVisit=true;
            bool selected;
            try{selected=TrySelectWorldVisitWorld(menu,WorldName(trip.Leg)??"",trip.Leg);}
            finally{trip.SelectingVisit=false;}
            if(selected || trip.VisitRejected){
                SetNativeTravelStage(trip,NativeTravelStage.WorldConfirm,"Confirming destination "+WorldName(trip.Leg));return;
            }
            trip.VisitRejected=false;
            if(!SelectWorldVisitDc(menu,trip,now))return;
            nativeTravelStatus="Waiting for an enabled "+WorldName(trip.Leg)+" row in "+TravelDcName(trip.Leg)+" · you can select it manually";return;
        }
        if(trip.Stage==NativeTravelStage.WorldConfirm){
            var dialog=(AddonSelectYesno*)SellerAddon("SelectYesno");if(dialog==null||dialog->PromptText==null)return;
            var prompt=TravelMenuText(dialog->PromptText->NodeText.StringPtr)??"";
            if(!NativeTravelPolicy.WorldPrompt(prompt,WorldName(trip.Leg)??"")){nativeTravelStatus="Unrecognized World Visit confirmation: "+prompt+" · Review the destination and confirm manually";return;}
            if(NativeEventButton((AtkUnitBase*)dialog,dialog->YesButton)){trip.TransferCommitted=true;SetNativeTravelStage(trip,NativeTravelStage.WorldQueue,"Waiting for World Visit queue and arrival");}return;
        }
    }
    private unsafe bool NativeTravelPartyReady(NativeWorldTrip trip,DateTimeOffset now,bool changingDc)
    {
        var cross=Conditions[ConditionFlag.ParticipatingInCrossWorldPartyOrAlliance];
        var blocked=NativeTravelPolicy.PartyBlocksTravel(FollowParty.Length,FollowParty.PartyId!=0,cross,changingDc);
        if(!blocked)return true;
        StopIndependentWalk("Leaving party for world travel");
        if(Conditions[ConditionFlag.BoundByDuty]||Conditions[ConditionFlag.InCombat])throw new InvalidOperationException("Cannot leave the party for travel during combat or a duty.");
        var dialog=(AddonSelectYesno*)SellerAddon("SelectYesno");
        var prompt=dialog==null||dialog->PromptText==null?"":TravelMenuText(dialog->PromptText->NodeText.StringPtr)??"";
        if(!trip.PartyLeaveSent){
            if(dialog!=null){
                // Only dismiss this trip's destination prompt, never an unrelated dialog.
                if(trip.Stage==NativeTravelStage.WorldConfirm&&NativeTravelPolicy.WorldPrompt(prompt,WorldName(trip.Leg)??"")){
                    if(NativeEventButton((AtkUnitBase*)dialog,dialog->NoButton))SetNativeTravelStage(trip,NativeTravelStage.WorldList,"Leaving party before World Visit");
                    return false;
                }
                nativeTravelStatus="Waiting to leave party; another confirmation is open: "+(string.IsNullOrWhiteSpace(prompt)?"[prompt text unavailable]":prompt)+" · Review and close it in game";return false;
            }
            var ui=UIModule.Instance();if(ui==null)return false;
            trip.PartyLeaveSent=true;trip.PartyLeaveAt=now;
            RecordTravelPrompt("Travel party leave requested",new{changingDc,cross,members=FollowParty.Length,trip.Leg});
            using var command=new Utf8String();command.SetString("/leave");ui->ProcessChatBoxEntry(&command,0,false);
        }else{
            if(now-trip.PartyLeaveAt>TimeSpan.FromSeconds(15))throw new InvalidOperationException("Party did not clear after the leave request; travel was not submitted.");
            if(!trip.PartyLeaveConfirmed&&dialog!=null&&NativeTravelPolicy.LeavePartyPrompt(prompt)){
                if(NativeEventButton((AtkUnitBase*)dialog,dialog->YesButton))trip.PartyLeaveConfirmed=true;
            }
        }
        nativeTravelStatus="Leaving party · waiting for party membership to clear";return false;
    }
    private unsafe void NativeTravelCallback(AtkUnitBase* addon,params int[] args)
    {
        RecordTravelPrompt("Companion action",new{addon=addon->NameString,args});usingSharedTravel=true;try{LoginCallback(addon,args);}finally{usingSharedTravel=false;}
    }
}
