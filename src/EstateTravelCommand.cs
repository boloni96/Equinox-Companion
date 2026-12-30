using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed class EstateTrip
    {
        public WorkshopJourney? WorkshopRun;
        public ArtisanReturn? CraftReturn;
        public required Address Destination;
        public required ulong Character;
        public required int Mode;
        public required string Label;
        public required DateTimeOffset Started;
        public int Property;
        public bool RefreshYard;
        public int Stage,EntrySteps,DoorRevealSteps,DoorAttempt;
        public bool TeleportLoading,TeleportCasting,StartedInDestinationWard;
        public uint Aetheryte;public byte SubIndex;public int TeleportAttempts;
        public Vector3? EntryDirection;public OutdoorPlotEntry? Entry;
        public DateTimeOffset ActionAt,DoorMissingSince;
        public Vector3? Forward,RecoveryStep;
        public int MovementRetries;
        public int DoorApproachSide,DoorApproachSteps;
        public bool TryShortApproach, ForwardEntryBlocked, WalkingFromPlot;
        public ulong Door;
        public HouseStep[]? Trail;
        public HouseRouteAttempt? Approach;
        public bool TriedPath;
        public int TrailIndex;
        public bool YardChecked,InteriorChecked,SavedWorkshopEndpoint,WorkshopEndpointLogged;
        public DateTimeOffset TrailProgress,PushUntil;
        public string TrailPairing="";
        public readonly GardenArrivalGate Arrival=new();
    }
    private EstateTrip? estateTrip;
    private string estateTravelStatus="Idle";
    private void StopEstateTravel(string reason)
    {
        estateTravelStatus=reason;
        if(estateHomeReturn!=null){if(nativeWorldTrip?.Owner=="estate")StopNativeWorldTravel(reason);estateHomeReturn=null;RecordTravelPrompt("Estate continuation stopped",new{reason});FollowChatNotice("TRAVEL — "+reason);}
        if(estateTrip==null)return;
        estateTrip=null;StopIndependentWalk("Estate travel: "+reason);
        FollowChatNotice("TRAVEL — "+reason);
    }
    private unsafe Address? ReadEstateInterior(HousingManager* manager)
    {
        if(manager==null)return null;
        if(manager->GetCurrentHousingTerritoryType()==HousingTerritoryType.Workshop){
            if(manager->WorkshopTerritory==null)return null;
            var workshop=AddressOf(manager->WorkshopTerritory->HouseId);
            return workshop is null?null:workshop with { Workshop=true };
        }
        return manager->GetCurrentHousingTerritoryType()==HousingTerritoryType.Indoor
            ?AddressOf(manager->GetCurrentIndoorHouseId()):null;
    }
    private string? workshopEntranceName;
    private bool IsWorkshopDoor(Dalamud.Game.ClientState.Objects.Types.IGameObject obj)
    {
        if(obj.ObjectKind!=ObjectKind.EventObj)return false;
        workshopEntranceName??=EstateTravelCommand.EntranceName(DataManager.GetExcelSheet<Lumina.Excel.Sheets.EObjName>().GetRow(2004353).Singular.ToString());
        return EstateTravelCommand.IsWorkshopDoor(obj.BaseId,obj.Name.TextValue,workshopEntranceName);
    }
    private ulong? ReachablePlotDoor(Address address, Vector3 position)
    {
        var district=NativeHousingPolicy.District(DistrictName(address.TerritoryTypeId) ?? "");
        if(district==null)return null;
        var layout=LoadHousingGeometry(district);
        if(!layout.IsCompletedSuccessfully)return null;
        ulong? match=null;
        foreach(var obj in Objects)
        {
            if(obj.ObjectKind!=ObjectKind.EventObj || !obj.IsTargetable || obj.BaseId is not (2002737 or 2002739) ||
                Vector3.DistanceSquared(position,obj.Position)>16*16 || !DoorMatchesPlot(layout.Result,address.Plot,obj.Position))continue;
            if (!TargetWithinInteractionRange(obj)) continue;
            if(match.HasValue)return null;
            match=obj.GameObjectId;
        }
        return match;
    }

    private static bool DoorMatchesPlot(HousingGeometry layout, int plot, Vector3 door)
    {
        // Room exits anchor the doorstep of each house, including subdivision plots.
        if (layout.InteriorLandings[plot-1] is not {} own) return false;
        var distance = Vector3.DistanceSquared(door, own);
        return !layout.InteriorLandings.Any(other => other is {} point && Vector3.DistanceSquared(door, point) < distance);
    }

    private static bool SameEstate(Address? a,Address b)=>a!=null&&a.WorldId==b.WorldId&&a.TerritoryTypeId==b.TerritoryTypeId&&a.Ward==b.Ward&&a.Plot==b.Plot;

    private unsafe bool CanCheckEstateDoor(HousingManager* manager, Address destination, Address? outside) =>
        manager != null && manager->GetCurrentHousingTerritoryType() == HousingTerritoryType.Outdoor &&
        EstateTravelCommand.CanCheckDoor(destination.Plot, Client.TerritoryType == destination.TerritoryTypeId,
            manager->GetCurrentWard() == destination.Ward - 1, outside != null && !SameEstate(outside, destination));

    // A collection trade can end at the gate, beyond click range. Preserve
    // the bell or chest trip so that cancelling collection also stops the walk.
    private bool TryCollectionDoorApproach(EstateTrip trip, Address? outside, Vector3 position, DateTimeOffset now)
    {
        if (trip.WorkshopRun == null && trip.CraftReturn==null && !ReferenceEquals(collectionBell?.Travel, trip) && !ReferenceEquals(collectionScan?.Trip, trip))
            return false;
        var address = trip.Destination;
        var area = NativeHousingPolicy.District(DistrictName(address.TerritoryTypeId) ?? "");
        if (area == null) return false;
        var geometry = LoadHousingGeometry(area);
        if (!geometry.IsCompleted) return now - trip.Started < TimeSpan.FromSeconds(5);
        if (!geometry.IsCompletedSuccessfully || !NativeHousingPolicy.CanWalkFromPlot(
            address.Plot, outside?.Plot, position, geometry.Result.Placards, geometry.Result.InteriorLandings))
            return false;

        trip.Stage = 2;
        trip.YardChecked = trip.WalkingFromPlot = true;
        estateTravelStatus = trip.CraftReturn!=null ? "Walking back to the estate entrance" :
            trip.WorkshopRun == null ? "Walking from the collection point to the estate entrance" :
            "Walking to the FC door for the workshop";
        RecordTravelPrompt(trip.CraftReturn!=null ? "Artisan walking to estate door" :
            trip.WorkshopRun == null ? "Collection walking to estate door" : "Workshop walking to FC door",
            new { address.Ward, address.Plot, onPlot = outside != null });
        return true;
    }

    private static unsafe HouseId EstateDestinationHouse(int property) => property>=3
        ?HousingManager.GetOwnedHouseId(EstateType.SharedEstate,EstateTravelCommand.SharedSlot(property))
        :HousingManager.GetOwnedHouseId(property==1?EstateType.PersonalEstate:EstateType.FreeCompanyEstate);

    private unsafe void StartEstateTravelCommand((int Property,int Mode,string Label) destination, bool refreshYard = false, bool checkNearbyDoor = true)
    {
        void Refuse(string reason){estateTravelStatus=reason;FollowChatNotice("TRAVEL — "+reason);}
        if(NativeGardenWalking||nativeWorldTrip!=null||nativeHousingTrip!=null||estateTrip!=null||estateHomeReturn!=null){Refuse("Estate travel is running. Use /et stop first.");return;}
        if(!Player.IsLoaded||Conditions[ConditionFlag.BetweenAreas]||Conditions[ConditionFlag.BetweenAreas51]){
            Refuse("Wait until your character has loaded.");return;
        }
        if(Conditions[ConditionFlag.InCombat]||Conditions[ConditionFlag.BoundByDuty]||Conditions[ConditionFlag.Casting]||HelperInCutscene()||QuestConversationVisible()||VisibleFollowAddon("SelectYesno")){
            Refuse("Finish the current combat, duty, cast or conversation first.");return;
        }
        if(followSession.Armed||independentMoving||independentSearch!=null||independentQuestId!=0||assignedLogin!=null||eventAccountActive||gardenTendRoute!=null||shoppingTravel!=null||goSeeHomeTrip!=null||goSeeFriendTrip!=null){
            Refuse("Stop the active follower, routine or journey first.");return;
        }
        try{
            var shared=destination.Property>=3;
            var sharedSlot=EstateTravelCommand.SharedSlot(destination.Property);
            if(shared&&sharedSlot<0)throw new InvalidOperationException("Shared estate "+(destination.Property-2)+" is not available for this character. No tenant estate can be selected in this slot. No travel started.");
            if(Player.CurrentWorld.RowId!=Player.HomeWorld.RowId){BeginEstateHomeReturn(destination,refreshYard);return;}
            var owned=EstateDestinationHouse(destination.Property);
            var address=AddressOf(owned);
            if(address==null||address.WorldId!=Player.HomeWorld.RowId||address.Apartment)throw new InvalidOperationException(shared
                ?"Shared estate "+(sharedSlot+1)+" is not available for this character. Check that you're a tenant there. No travel started."
                :"This character has no verified "+(destination.Property==1?"private":"FC")+" plot.");
            var manager=HousingManager.Instance();var inside=ReadEstateInterior(manager);
            if(checkNearbyDoor && VoyagesPaired && HouseRouteBook.UsesLeg(destination.Mode,false) && routeReadTask==null)
                nextRouteSync=default;
            var trip=new EstateTrip{Destination=address,Character=Player.ContentId,Mode=destination.Mode,Property=destination.Property,RefreshYard=refreshYard,Label=destination.Label,Started=DateTimeOffset.UtcNow};
            if(SameEstate(inside,address)&&destination.Mode!=0){
                if(EstateTravelCommand.InteriorArrived(destination.Mode,true,inside!.Workshop,inside.Room)){FollowChatNotice("TRAVEL — Already "+destination.Label+".");return;}
                if(destination.Mode==3&&!inside!.Workshop&&inside.Room==0){trip.Stage=5;trip.ActionAt=trip.Started;estateTrip=trip;estateTravelStatus="Walking to the FC workshop entrance";FollowChatNotice("TRAVEL — Walking to the FC workshop entrance.");return;}
            }
            if(destination.Mode==3&&manager!=null&&manager->GetCurrentHousingTerritoryType()==HousingTerritoryType.Workshop&&inside==null){
                FollowChatNotice("TRAVEL — Workshop details are still loading. No teleport was started.");return;
            }
            var outside=manager==null?null:AddressOf(manager->GetCurrentHouseId());
            if (checkNearbyDoor && destination.Mode != 0 && CanCheckEstateDoor(manager, address, outside))
            {
                trip.Stage = -1;
                estateTrip = trip;
                estateTravelStatus = "Checking for the estate door before teleporting";
                return;
            }
            // Recheck the actual entrance immediately before committing gil.
            // Route selection happens after landing, independently of this decision.
            var nearbyDoor=destination.Mode!=0 && CanCheckEstateDoor(manager,address,outside) && Objects.LocalPlayer is {} here
                ? ReachablePlotDoor(address,here.Position) : null;
            if(!HouseRouteBook.ResetAtLanding(destination.Mode,nearbyDoor.HasValue)){
                if(nearbyDoor is {} entrance){
                    trip.Door=entrance;trip.Stage=2;estateTrip=trip;
                    estateTravelStatus="Using the nearby estate entrance";
                    return;
                }
                if(destination.Mode==0 && manager!=null && manager->GetCurrentHousingTerritoryType()==HousingTerritoryType.Outdoor &&
                   SameEstate(outside,address)){
                    trip.Stage=2;estateTrip=trip;return;
                }
            }
            var telepo=Telepo.Instance();
            if(telepo==null||telepo->ActiveTeleportRequest)throw new InvalidOperationException("Teleport is not ready.");
            telepo->UpdateAetheryteList();
            foreach(var entry in telepo->TeleportList){
                if(entry.HouseId.Id!=owned.Id||entry.AetheryteId==0)continue;
                if(!telepo->Teleport(entry.AetheryteId,entry.SubIndex)){
                    throw new InvalidOperationException("The game refused the estate teleport.");
                }
                trip.Stage=0;
                trip.StartedInDestinationWard=manager!=null && Client.TerritoryType==address.TerritoryTypeId && manager->GetCurrentWard()==address.Ward-1;
                trip.Aetheryte=entry.AetheryteId;trip.SubIndex=entry.SubIndex;trip.TeleportAttempts=1;trip.ActionAt=trip.Started;estateTrip=trip;estateTravelStatus="Waiting for estate teleport to start";RecordTravelPrompt("Estate teleport requested",new{trip.Label,trip.Aetheryte,trip.SubIndex,trip.TeleportAttempts});FollowChatNotice("TRAVEL — Teleporting to "+destination.Label+". /et stop cancels the remaining route.");return;
            }
            throw new InvalidOperationException(shared
                ?"Shared estate "+(sharedSlot+1)+" teleport is not available. Check your tenant access and the estate teleport settings."
                :"The exact estate teleport is not available on this character.");
        }catch(Exception ex){Refuse(ex.Message);}
    }

    // The straight entry may use either a checked path or a monitored input
    // step. Only give the current estate's own forward segment to recovery.
    private bool RecoverBlockedEstateEntry(string reason)
    {
        if(!independentDirectOnly || estateTrip is not { Stage:1, Trail:null, ForwardEntryBlocked:false, Entry:{} entry } trip ||
            !entry.MatchesForwardStep(independentGoal))return false;
        trip.ForwardEntryBlocked=true;
        NoteHousePath(trip,"Forward entry blocked · tried another approach",true);
        StopIndependentWalk("Forward entry blocked · finding the estate entrance");
        estateTravelStatus="Checking the plot and estate entrance";
        RecordTravelPrompt("Estate forward entry blocked",new{trip.Destination.Plot,reason,goal=FollowTravelPosition.From(independentGoal)});
        return true;
    }

    private unsafe void UpdateEstateTravel(DateTimeOffset now)
    {
        if(estateHomeReturn!=null){
            try{UpdateEstateHomeReturn(now);}
            catch(Exception ex){StopEstateTravel("Home return stopped: "+ex.Message);}
            return;
        }
        if(estateTrip is not {} trip)return;
        try{
            if(followSession.Armed||independentQuestId!=0||eventAccountActive||gardenTendRoute!=null||assignedLogin!=null)throw new InvalidOperationException("Another routine started; estate travel stopped.");
            if(now-trip.Started>TimeSpan.FromMinutes(5))throw new InvalidOperationException("Estate travel timed out.");
            if(Conditions[ConditionFlag.BetweenAreas]||Conditions[ConditionFlag.BetweenAreas51]){trip.TeleportLoading=true;trip.Arrival.Reset();StopIndependentWalk("Loading estate");return;}
            if(!Player.IsLoaded)return;
            if(Player.ContentId!=trip.Character||Player.CurrentWorld.RowId!=trip.Destination.WorldId)throw new InvalidOperationException("Character or world changed; estate travel stopped.");
            if(Conditions[ConditionFlag.InCombat]||Conditions[ConditionFlag.BoundByDuty])throw new InvalidOperationException("Estate travel stopped for combat or duty.");
            if(Conditions[ConditionFlag.Casting]){if(trip.Stage==0)trip.TeleportCasting=true;estateTravelStatus="Casting estate teleport";return;}
            if(HelperInCutscene())return;
            if(Objects.LocalPlayer is not {} self)return;
            if(WatchingFleetMovement && fleetRun is { Step:FleetStep.Workshop } activeFleet && trip.Mode==3 &&
                trip.Stage is (1 or 2 or 5) && !FollowStopTextEntryActive() && FollowMovementKeysHeld()){
                PauseWatchedWorkshop(activeFleet,now);
                return;
            }
            var manager=HousingManager.Instance();if(manager==null)return;
            if(trip.Stage==0&&trip.Aetheryte!=0){
                var atWard=Client.TerritoryType==trip.Destination.TerritoryTypeId&&manager->GetCurrentWard()==trip.Destination.Ward-1;
                if(trip.StartedInDestinationWard && !trip.TeleportLoading)atWard=false;
                var telepo=Telepo.Instance();
                var recovery=EstateTeleportRecovery.Decide(now-trip.ActionAt,atWard,trip.TeleportCasting||trip.TeleportLoading,telepo==null||telepo->ActiveTeleportRequest,trip.TeleportAttempts);
                if(recovery==EstateTeleportAction.Stop)throw new InvalidOperationException("Estate teleport did not complete. Check the game's teleport message, then retry.");
                if(recovery==EstateTeleportAction.Retry){
                    if(QuestConversationVisible()||VisibleFollowAddon("SelectYesno")){estateTravelStatus="Resolve the open game dialogue before estate travel";return;}
                    trip.TeleportAttempts++;trip.ActionAt=now;
                    var accepted=telepo->Teleport(trip.Aetheryte,trip.SubIndex);
                    RecordTravelPrompt("Estate teleport retry",new{trip.Label,trip.Aetheryte,trip.SubIndex,trip.TeleportAttempts,accepted});
                    if(!accepted)throw new InvalidOperationException("The game refused the estate teleport retry.");
                    estateTravelStatus="Retrying estate teleport · waiting for casting or loading";return;
                }
                estateTravelStatus=atWard?"Verifying estate arrival":trip.TeleportCasting||trip.TeleportLoading?"Waiting for estate teleport arrival":"Waiting for estate teleport to start";
                if(trip.StartedInDestinationWard && !trip.TeleportLoading)return;
            }
            var inside=ReadEstateInterior(manager);
            var outside=AddressOf(manager->GetCurrentHouseId());
            if (trip.Stage == -1)
            {
                if (CanCheckEstateDoor(manager, trip.Destination, outside) &&
                    ReachablePlotDoor(trip.Destination, self.Position) is {} doorId)
                {
                    trip.Stage = 2;
                    trip.Door = doorId;
                    estateTravelStatus = "Using the nearby estate entrance";
                    RecordTravelPrompt("Estate door already in range", new { trip.Destination.Plot, doorId });
                    return;
                }
                // Allow object targetability, collision, and plot geometry to settle after login.
                if (now - trip.Started < TimeSpan.FromSeconds(3)) return;
                if(CanCheckEstateDoor(manager,trip.Destination,outside)){
                    var path=ActiveRoutes()?.Read(TrailKey(trip.Destination,false));
                    if(routeReadTask!=null && now-trip.Started<TimeSpan.FromSeconds(5) && path is not {Length:>=2}){
                        estateTravelStatus="Checking paired door route";return;
                    }
                    if(path is {Length:>=2} && JoinHouseTrail(path,self.Position) is var next && next>=0){
                        trip.Stage=2;
                        trip.YardChecked=true;
                        StartHouseTrail(trip,path,next,false,now);
                        return;
                    }
                    if (TryCollectionDoorApproach(trip, outside, self.Position, now)) return;
                }
                if(trip.CraftReturn!=null && !SameEstate(AddressOf(EstateDestinationHouse(trip.Property)),trip.Destination))
                    throw new InvalidOperationException("The original estate is no longer available.");
                estateTrip = null;
                StartEstateTravelCommand((trip.Property, trip.Mode, trip.Label), trip.RefreshYard, checkNearbyDoor: false);
                if (estateTrip is {} replacement)
                {
                    replacement.WorkshopRun = trip.WorkshopRun;
                    replacement.CraftReturn = trip.CraftReturn;
                }
                return;
            }
            var indoors=manager->GetCurrentHousingTerritoryType()!=HousingTerritoryType.Outdoor&&SameEstate(inside,trip.Destination);
            if(EstateTravelCommand.InteriorArrived(trip.Mode,indoors,inside?.Workshop??false,inside?.Room??-1)&&trip.Mode==3){
                ConfirmHousePath(trip,true);
                trip.WorkshopRun?.ConfirmArrival();
                StopEstateTravel("Arrived inside the FC workshop.");return;
            }
            if(indoors&&!inside!.Workshop&&inside.Room==0){
                if(trip.Stage<5)ConfirmHousePath(trip,false);
                if(trip.Mode==2){StopEstateTravel("Arrived "+trip.Label+".");return;}
                if(trip.Mode==3&&trip.Stage<5){trip.Stage=5;trip.Trail=null;trip.Door=0;trip.DoorAttempt=0;trip.ActionAt=now;trip.DoorMissingSince=default;trip.Arrival.Reset();StopIndependentWalk("Loading FC interior");}
            }
            // A submitted workshop entry changes territory before its housing record is ready.
            if(trip.Stage==7){
                if(now-trip.ActionAt>TimeSpan.FromSeconds(30))throw new InvalidOperationException("The game did not confirm entry into the FC workshop.");
                return;
            }
            if(trip.Stage>=5){
                if(!indoors||inside!.Workshop||inside.Room!=0)throw new InvalidOperationException("The expected FC house interior is not confirmed.");
            }else if(trip.Stage<4){
                if(Client.TerritoryType!=trip.Destination.TerritoryTypeId||manager->GetCurrentWard()!=trip.Destination.Ward-1)return;
                if(manager->GetCurrentHousingTerritoryType()!=HousingTerritoryType.Outdoor)return;
            }
            Vector3? yardLanding = null;
            HousingGeometry? plotLayout = null;
            if (trip.Stage == 2 && (trip.Mode == 3 || trip.ForwardEntryBlocked || trip.WalkingFromPlot))
            {
                if((trip.ForwardEntryBlocked || trip.WalkingFromPlot) && outside!=null && !SameEstate(outside,trip.Destination))
                    throw new InvalidOperationException("The entrance approach reached a different plot.");
                var district = NativeHousingPolicy.District(DistrictName(trip.Destination.TerritoryTypeId) ?? "");
                if (district == null || trip.Destination.Plot is < 1 or > 60)
                    throw new InvalidOperationException("Could not identify the requested plot in the housing layout.");
                var layout = LoadHousingGeometry(district);
                if (!layout.IsCompleted) return;
                plotLayout = layout.GetAwaiter().GetResult();
                yardLanding = plotLayout.InteriorLandings[trip.Destination.Plot - 1]
                    ?? throw new InvalidOperationException("The requested plot's yard landing is missing from the housing layout.");
            }
            if(trip.Stage==0){
                if(now-trip.ActionAt<TimeSpan.FromSeconds(3)||!trip.Arrival.Ready(false,self.Position,now))return;
                if(trip.Mode==0){
                    if(outside!=null&&!SameEstate(outside,trip.Destination))throw new InvalidOperationException("Teleport arrived on a different plot.");
                    if(EstateTravelCommand.OutdoorTeleportArrived(trip.Mode,trip.TeleportLoading))
                    {
                        StopEstateTravel("Arrived at the "+trip.Label+" teleport point.");
                    }
                    return;
                }
                if(outside!=null&&!SameEstate(outside,trip.Destination))
                    throw new InvalidOperationException("Teleport arrived on a different plot.");
                trip.EntryDirection=new Vector3(MathF.Sin(self.Rotation),0,MathF.Cos(self.Rotation));
                trip.Entry=new OutdoorPlotEntry(trip.EntryDirection.Value, gardenLanding:self.Position);
                trip.Stage=1;
                estateTravelStatus="Walking 12 yalms forward into the plot";
            }
            if(trip.Stage is 1 or 2 or 5)TrackHousePath(trip);
            if((trip.Stage is 1 or 2 or 5) && WaitForGroundDismount(now)){
                estateTravelStatus=independentWalkStatus;return;
            }
            // If the player opened the verified chambers menu, finish the same trip.
            if(trip.Stage==5 && Targets.Target is {} chambers && IsWorkshopDoor(chambers) &&
                VisibleFollowAddon("SelectString")){
                var workshopText=DataManager.GetExcelSheet<NativeEventQuestText>(name:"custom/001/CmnDefHousingPersonalRoomEntrance_00178").GetRowOrDefault(11)?.Text??"";
                var openMenu=KeyboundAddon("SelectString");
                if(openMenu!=null && openMenu->IsReady && !string.IsNullOrWhiteSpace(workshopText) && HelperChoices(openMenu,"SelectString").Count(text=>NativeEventPolicy.Prompt(workshopText,text))==1){
                    StopIndependentWalk("Workshop entrance menu open");
                    trip.Trail=null;trip.Door=chambers.GameObjectId;trip.Stage=6;trip.ActionAt=now;
                }
            }
            if(trip.Stage is (1 or 2 or 5) && HouseRouteBook.UsesLeg(trip.Mode,trip.Stage==5) &&
                ReplayHouseRoute(trip,self.Position,now))return;
            if(trip.Stage==1){
                if(outside!=null&&!SameEstate(outside,trip.Destination))
                    throw new InvalidOperationException("Forward approach reached a different plot; stopped.");
                bool onPlot = SameEstate(outside, trip.Destination);
                if (onPlot && trip.Mode != 0 && trip.Destination.Plot is >= 1 and <= 60 &&
                    ReachablePlotDoor(trip.Destination, self.Position) is {} knownDoor)
                {
                    StopIndependentWalk("Verified estate door available · ending forward entry");
                    trip.Door=knownDoor;
                    trip.Stage=2;
                    trip.Forward=null;
                    estateTravelStatus="Approaching the estate door";
                    return;
                }
                if (trip.Entry!.ForwardStalled(self.Position, now, independentMoving))
                    RecoverBlockedEstateEntry("Forward movement stalled");
                if (trip.ForwardEntryBlocked && !onPlot && !trip.Entry.GeometryRoute)
                {
                    var landing = NativeGardenInteriorLanding(Client.TerritoryType, trip.Destination.Plot);
                    if (landing == null) return;
                    trip.Entry = new OutdoorPlotEntry(Vector3.UnitZ, landing);
                    estateTravelStatus = "Finding a walkable route into the requested plot";
                }
                if(trip.Entry.Confirm(self.Position,onPlot) || onPlot && trip.ForwardEntryBlocked){
                    StopIndependentWalk("Forward plot entry complete");trip.Forward=null;trip.Stage=2;
                    return;
                }else{
                    trip.TriedPath=true;
                    WalkOutdoorPlotEntry(trip.Entry,now);trip.EntrySteps=trip.Entry.Steps;
                    return;
                }
            }
            if(trip.Stage==2&&trip.Mode==0){StopEstateTravel("Arrived at the "+trip.Label+".");return;}
            if(trip.Stage==4||trip.Stage==7){
                if(now-trip.ActionAt>TimeSpan.FromSeconds(30))throw new InvalidOperationException("The game did not confirm entry into "+trip.Label+".");
                return;
            }
            if(trip.Stage is 3 or 6){
                if(now-trip.ActionAt>TimeSpan.FromSeconds(20))throw new InvalidOperationException("The expected entrance prompt was not available.");
                if(trip.DoorAttempt==0&&now-trip.ActionAt>TimeSpan.FromSeconds(3)&&
                    !VisibleFollowAddon("SelectYesno")&&!VisibleFollowAddon("SelectString")&&!QuestConversationVisible()){
                    trip.DoorAttempt=1;trip.Stage=trip.Stage==3?2:5;
                    RecordTravelPrompt("Estate entrance closer retry",new{trip.Door,trip.DoorAttempt});return;
                }
                if(Targets.Target?.GameObjectId!=trip.Door)return;
                if(trip.Stage==3){
                    var prompt=(AddonSelectYesno*)KeyboundAddon("SelectYesno");
                    var expected=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Warp>().GetRowOrDefault(131148)?.Question.ToString()??"";
                    if(prompt!=null&&prompt->PromptText!=null&&NativeEventPolicy.Prompt(expected,TravelMenuText(prompt->PromptText->NodeText.StringPtr)??"")&&NativeEventButton((AtkUnitBase*)prompt,prompt->YesButton)){
                        RecordTravelPrompt("Estate entrance menu confirmed",new{door=trip.Door});
                        trip.Stage=4;trip.ActionAt=now;
                    }
                }else{
                    var addon=KeyboundAddon("SelectString");if(addon==null||!addon->IsVisible||!addon->IsReady)return;
                    var expected=DataManager.GetExcelSheet<NativeEventQuestText>(name:"custom/001/CmnDefHousingPersonalRoomEntrance_00178").GetRowOrDefault(11)?.Text??"";
                    if(string.IsNullOrWhiteSpace(expected))throw new InvalidOperationException("Workshop menu text could not be verified.");
                    var choices=HelperChoices(addon,"SelectString").ToArray();
                    var matches=choices.Select((text,index)=>(text,index)).Where(x=>NativeEventPolicy.Prompt(expected,x.text)).ToArray();
                    var enabled=retainerAdventure is { Step:RetainerStep.Travel, UsePrivate:false } && matches.Length==1?FleetChoiceEnabled(addon,matches[0].index):null;
                    if(retainerAdventure is { Step:RetainerStep.Travel, UsePrivate:false } run && run.Owner==trip.Character &&
                       AdventurePolicy.MissingWorkshopOption(choices.Length,matches.Length,enabled,now-trip.ActionAt)){
                        run.WorkshopUnavailable=true;
                        CloseSellerAddon("SelectString");
                        StopEstateTravel("Workshop unavailable at the FC entrance.");
                        return;
                    }
                    if(matches.Length==1 && enabled!=false){SelectTravelChoice(addon,matches[0].index);trip.Stage=7;trip.ActionAt=now;}
                }
                return;
            }
            if(QuestConversationVisible()||VisibleFollowAddon("SelectYesno"))return;
            var workshop=trip.Stage==5;
            // Housing identity can arrive before its targetable entrances.
            if(workshop&&now-trip.ActionAt<TimeSpan.FromSeconds(3))return;
            var ids=workshop?Array.Empty<uint>():new uint[]{2002737,2002739};
            var names=ids.Select(id=>DataManager.GetExcelSheet<Lumina.Excel.Sheets.EObjName>().GetRowOrDefault(id)?.Singular.ToString()??"").Select(EstateTravelCommand.EntranceName).Where(n=>n.Length>0).ToArray();
            var entranceOrigin = yardLanding ?? self.Position;
            var doors=Objects.Where(o=>o.ObjectKind==ObjectKind.EventObj&&o.IsTargetable&&(workshop?IsWorkshopDoor(o):ids.Contains(o.BaseId)||names.Contains(EstateTravelCommand.EntranceName(o.Name.ToString()),StringComparer.OrdinalIgnoreCase)))
                .Where(o=>Vector3.Distance(o.Position,self.Position)<40)
                .Where(o=>plotLayout == null || DoorMatchesPlot(plotLayout, trip.Destination.Plot, o.Position))
                .OrderBy(o=>Vector3.DistanceSquared(o.Position,entranceOrigin)).ToArray();
            var door=trip.Door==0?doors.FirstOrDefault():doors.FirstOrDefault(o=>o.GameObjectId==trip.Door);
            if(door==null){
                if (yardLanding is {} landing && (trip.WalkingFromPlot || SameEstate(outside,trip.Destination)) && trip.Door==0)
                {
                    if (Vector3.DistanceSquared(self.Position,landing)>1f)
                    {
                        if (!IndependentWalk(landing,.6f,now,allowFlight:false,geometryOnly:true)) return;
                    }
                }
                else if(trip.Entry == null && yardLanding == null && !workshop&&SameEstate(outside,trip.Destination)&&trip.Door==0){
                    // Some entrances only become targetable farther inside the yard.
                    // Scan again every frame and hand off immediately when the door appears.
                    if(trip.Forward!=null||EstateTravelCommand.CanExtendEntry(true,trip.EntrySteps,trip.DoorRevealSteps)){
                        if(trip.Forward==null){
                            trip.EntryDirection??=new Vector3(MathF.Sin(self.Rotation),0,MathF.Cos(self.Rotation));
                            trip.DoorRevealSteps++;trip.Forward=self.Position+trip.EntryDirection.Value*3;
                        }
                        if(!IndependentWalk(trip.Forward.Value,.3f,now,allowFlight:false,directOnly:true))return;
                        StopIndependentWalk("Extra approach complete · checking house entrance");
                        trip.Forward=null;trip.DoorMissingSince=now;return;
                    }
                }
                if(!workshop&&trip.Forward!=null&&!SameEstate(outside,trip.Destination))
                    throw new InvalidOperationException("The forward approach left the requested plot; stopped.");
                if(trip.DoorMissingSince==default)trip.DoorMissingSince=now;
                if(EstateTravelCommand.WaitForEntrance(now-trip.DoorMissingSince)){
                    independentWalkStatus="Waiting for the "+(workshop?"additional chambers":"house")+" entrance to load";return;
                }
                if(workshop && retainerAdventure is { Step:RetainerStep.Travel, UsePrivate:false } pending && pending.Owner==trip.Character)
                    pending.WorkshopUnavailable=true;
                throw new InvalidOperationException("No "+(workshop?"additional chambers / workshop":"house")+" entrance became available nearby after waiting for loading.");
            }
            trip.DoorMissingSince=default;
            if(trip.Forward!=null){StopIndependentWalk("House entrance available");trip.Forward=null;}
            if(trip.Door==0&&doors.Length>1&&Vector3.Distance(doors[1].Position,entranceOrigin)-Vector3.Distance(door.Position,entranceOrigin)<3)
                throw new InvalidOperationException("Multiple entrances are equally close. Move nearer the correct door and retry.");
            trip.Door=door.GameObjectId;
            // At the recorded interaction spot, let the game decide whether this door can be used.
            // A furniture raycast can fail even when its nameplate is clickable.
            bool useSavedEndpoint=workshop && trip.SavedWorkshopEndpoint && trip.DoorAttempt==0 &&
                InteractionApproachPolicy.WithinDistance(self.Position,door.Position,InteractionLimit(door));
            if(workshop && trip.SavedWorkshopEndpoint && !trip.WorkshopEndpointLogged){
                trip.WorkshopEndpointLogged=true;
                RecordTravelPrompt("Saved workshop endpoint door check",new{door=door.GameObjectId,dataId=door.BaseId,name=door.Name.TextValue,distance=Vector3.Distance(self.Position,door.Position),limit=InteractionLimit(door),trip.DoorAttempt,useSavedEndpoint});
            }
            if(!useSavedEndpoint && !TargetWithinInteractionRange(door)){
            if(workshop && ActiveRoutes()?.Read(TrailKey(trip.Destination,true)).Length==0)trip.TriedPath=true;
            if(trip.Stage==2 && trip.DoorApproachSide<3 && trip.DoorApproachSteps<6){
                if(!SameEstate(outside,trip.Destination)){
                    if(trip.RecoveryStep!=null)StopIndependentWalk("Left the door approach plot");
                    trip.RecoveryStep=null;
                }else{
                    if(!GameWalkingCollision.Available())return;
                    if(trip.RecoveryStep==null){
                        var next=EntranceForwardProgress.NearDoorStep(self.Position,door.Position,trip.DoorApproachSide);
                        if(next is {} point && (independentCollision.Ground(point,out var floor) ||
                            independentCollision.Ground(point+Vector3.UnitY*.45f,out floor)) &&
                            MathF.Abs(floor.Y-self.Position.Y)<=.75f){
                            trip.RecoveryStep=point;
                            RecordTravelPrompt("Estate short door approach",new{trip.DoorApproachSide,trip.DoorApproachSteps,
                                start=FollowTravelPosition.From(self.Position),step=FollowTravelPosition.From(point)});
                        }else if(next!=null){trip.DoorApproachSide++;return;}
                    }
                    if(trip.RecoveryStep is {} probe){
                        if(independentWalkFailure.StartsWith("Entrance forward step stopped:",StringComparison.Ordinal)){
                            NoteHousePath(trip,"Door approach blocked · tried another angle",true);
                            StopIndependentWalk("Door approach blocked · trying a different angle");
                            trip.DoorApproachSide++;
                        }else{
                            if(!IndependentWalk(probe,.3f,now,allowFlight:false,directOnly:true))return;
                            StopIndependentWalk("Door approach advanced · checking interaction range");
                            trip.DoorApproachSteps++;
                        }
                        trip.RecoveryStep=null;return;
                    }
                }
            }
            if(!GameWalkingCollision.Available())return;
            if (!IndependentWalk(door.Position, InteractionLimit(door), now, allowFlight:false,
                    directDistance:!workshop && Vector3.DistanceSquared(self.Position,door.Position)<=81 ? 8 : 4,
                    interactionTarget:door, useInteractionRegion:true)) return;
            if (!TargetWithinInteractionRange(door)) return;
            }
            StopIndependentWalk("At estate door");
            if(houseEntryRun is { Phase: HouseEntryPhase.Entering } entries && !HouseEntryDoorReady(entries,trip,now))return;
            if(!InteractionApproachPolicy.WithinDistance(self.Position,door.Position,InteractionLimit(door)))throw new InvalidOperationException("Door approach finished outside interaction distance; no entrance interaction sent.");
            var targetSystem=TargetSystem.Instance();if(targetSystem==null)return;
            Targets.Target=door;
            RecordTravelPrompt("Estate entrance interaction requested",new{door=door.GameObjectId,dataId=door.BaseId,distance=Vector3.Distance(self.Position,door.Position),limit=InteractionLimit(door),useSavedEndpoint,trip.DoorAttempt,player=FollowTravelPosition.From(self.Position),target=FollowTravelPosition.From(door.Position)});
            targetSystem->InteractWithObject((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)door.Address,false);
            trip.Stage=workshop?6:3;trip.ActionAt=now;
            if(workshop)estateTravelStatus="Opening the additional chambers menu";
        }catch(InvalidOperationException ex) when (trip.Stage is (1 or 2 or 5) &&
            (ex is CollisionGeometryLoadingException || ex.Message==CollisionGeometryLoadingException.LoadingMessage)){
            // IndependentWalk can relay a previous frame's exception as plain text.
            StopIndependentWalk(ex.Message);
            trip.RecoveryStep=null;
            estateTravelStatus=ex.Message;
        }catch(InvalidOperationException ex) when (fleetRun?.Step==FleetStep.Workshop && trip.Stage is (1 or 2 or 5)
            && trip.MovementRetries<3 && (ex.Message.StartsWith("Ground support remained unavailable",StringComparison.Ordinal)
            || ex.Message.StartsWith("No walkable ground beneath",StringComparison.Ordinal)
            || ex.Message.StartsWith("No clear standing point",StringComparison.Ordinal)
            || ex.Message.Contains("No connected walkable route",StringComparison.Ordinal))){
            NoteHousePath(trip,HouseRouteBook.PathProblem(ex.Message)??"Walking route blocked · retried the approach",true);
            trip.MovementRetries++;trip.TryShortApproach=true;trip.RecoveryStep=null;
            StopIndependentWalk("Retrying the existing workshop approach");
            estateTravelStatus=$"Retrying the workshop entrance ({trip.MovementRetries}/3)";
        }catch(InvalidOperationException ex) when(WatchingFleetMovement && trip.Mode==3 &&
            fleetRun?.Step==FleetStep.Workshop && SubmarineVoyagePolicy.InterruptedApproach(ex.Message)){
            PauseWatchedWorkshop(fleetRun!,now);
        }catch(Exception ex){
            if(HouseRouteBook.PathProblem(ex.Message) is {} reason)NoteHousePath(trip,reason,false);
            var leg = trip.Stage switch { 1 => "plot entry", 2 => "FC house entrance", 5 => "workshop entrance", _ => "estate travel" };
            StopEstateTravel(fleetRun?.Step == FleetStep.Workshop ? $"{leg} · {ex.Message}" : ex.Message);
        }
    }
}
