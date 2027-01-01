namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private readonly object standaloneEventReconnect=new();
    private sealed record FollowReconnect(long Started,string Name,uint World);
    private FollowReconnect? followReconnect;

    // A live /follow has a specific leader. Merely enabling a helper,
    // waiting for a party invite, or observing a leader is not active work.
    private FollowReconnect? ActiveFollowReconnect()
    {
        var settings=config.FollowThem;
        var pin=followReconnect;
        if(!AutomationReconnectPolicy.Following(config.EnableFollowThem && followSession.Armed,
            nativeFollowRequested && followSession.MovementRequested,HelperPaused || followFault ||
            followStopPending || followStopUnconfirmed || followManualInputSeen,
            HelperTravelBusy || purchasePending!=null || helperExchangePending!=null || helperDutyPending!=0,
            followArmedAt,pin?.Started??followArmedAt,settings.TargetName,pin?.Name??settings.TargetName,
            settings.HomeWorld,pin?.World??settings.HomeWorld))
        {followReconnect=null;return null;}
        return followReconnect??=new(followArmedAt,settings.TargetName,settings.HomeWorld);
    }

    private void ResumeActiveFollow(FollowReconnect pin,DateTimeOffset now)
    {
        if(followLogin!=Player.ContentId || !ReferenceEquals(ActiveFollowReconnect(),pin))
            throw new InvalidOperationException("Follower or leader changed.");
        // No cached interaction, offer or teleport belongs to a new login.
        ClearHelperActions();
        followArmedAt=now.ToUnixTimeMilliseconds();
        relayGeneration++;
        followReconnect=null;
        followSession.Pause();
        nativeFollowRequested=false;
        followReady.Reset();followFlight.Reset();followStuck.Reset();followRecovery.Reset();
        lastLeaderSeen=default;lastLeaderEntity="";mountAttempts=0;
        followRetryAt=now.AddSeconds(1);
        followStatus="Reconnected · looking for "+pin.Name+" nearby";
    }

    // Cross-DC transfers own the lobby, including their final login. A normal
    // world visit begins in game and can be interrupted before reaching it.
    private bool TravelReconnectMayOwnLogin()=>nativeWorldTrip==null ||
        nativeWorldTrip.Owner is not ("follow" or "login-menu") && nativeWorldTrip.Stage<=NativeTravelStage.WorldQueue;

    private bool KeyboundReconnectActive=>keyboundEnabled &&
        (config.KeyboundAutoRepeat || eventAccountActive || keyboundSeen || keyboundQueueOwned || keyboundRegistrarOwned);

    // Outer queues outlive their transient walks, conversations and shop menus.
    // Do not inspect Player here: this also runs between the error and login.
    private object? TravelReconnectOwner()
    {
        if(!TravelReconnectMayOwnLogin() || independentUserPaused)return null;
        if(houseEntryRun is {} houses)return houses;
        if(gardenTendRoute!=null)return gardenTendRoute;
        if(gardenHousePlant!=null)return gardenHousePlant;
        if(gardenHouseHarvest!=null)return gardenHouseHarvest;
        if(gardenAutoPlantPlan!=null)return gardenAutoPlantPlan;
        if(gardenCareRun is {Running:true} care)return care;
        if(rewardRun!=null)return rewardRun;
        if(eventAccountActive)return eventAccountCharacters;
        if(questChainActive)return questChainVisited;
        if(nativeEventActive)return standaloneEventReconnect;
        if(independentQuestId!=0)return independentQuestRun;
        if(keyboundBuying)return keyboundBuyerRun;
        if(KeyboundReconnectActive)return keyboundTypingRun;
        if(followSession.Armed)return ActiveFollowReconnect();
        if(helperPermission.Active || questRecorderActive)return null;
        if(bringTrip!=null)return bringTrip;
        if(shoppingTravel!=null)return shoppingTravel;
        if(goSeeHomeTrip!=null)return goSeeHomeTrip;
        if(goSeeFriendTrip!=null)return goSeeFriendTrip;
        if(estateHomeReturn!=null)return estateHomeReturn;
        if(estateTrip!=null)return estateTrip;
        if(nativeHousingTrip!=null)return nativeHousingTrip;
        if(nativeAethernetTrip!=null)return nativeAethernetTrip;
        if(nativeWorldTrip!=null)return nativeWorldTrip;
        if(nativeGardenMove!=null)return nativeGardenMove;
        if((FlightActive || independentPath!=null || independentSearch!=null) && independentNavigationRun.Length>0)
            return independentNavigationRun;
        return null;
    }

    private void StopDisconnectedTravel(object owner,string reason)
    {
        if(!ReferenceEquals(owner,TravelReconnectOwner()))return;
        if(owner is FollowReconnect){followReconnect=null;StopFollowThem(reason);return;}
        if(houseEntryRun!=null)StopHouseEntries(reason);
        else if(gardenTendRoute!=null)StopTendAdventure(reason);
        else if(gardenHouseHarvest!=null || gardenHousePlant!=null || gardenAutoPlantPlan!=null || gardenCareRun?.Running==true)
        {
            gardenHouseHarvest=null;
            StopHousePlant(reason);
        }
        else if(rewardRun!=null)EndRewardRun(reason);
        else if(eventAccountActive)StopEventAccount(reason);
        else if(questChainActive)StopQuestChain(reason);
        else if(nativeEventActive)StopNativeEventQuest(reason);
        else if(independentQuestId!=0)StopIndependentQuest(reason);
        else if(keyboundBuying)StopKeyboundBuying(reason);
        else if(KeyboundReconnectActive)StopKeybound(reason);
        else if(bringTrip!=null)EndBring(reason);
        else if(shoppingTravel!=null)EndShoppingTravel(reason);
        goSeeFriendTrip=null;
        if(goSeeHomeTrip!=null)EndGoSeeHome(reason);
        if(nativeWorldTrip!=null)StopNativeWorldTravel(reason);
        if(nativeHousingTrip!=null)StopNativeHousing(reason);
        if(nativeAethernetTrip!=null)StopNativeAethernet(reason);
        if(estateTrip!=null || estateHomeReturn!=null)StopEstateTravel(reason);
        StopNativeGardenMove(reason);
        StopIndependentWalk(reason);
    }

    private void ResumeDisconnectedTravel(object owner,DateTimeOffset now)
    {
        if(!ReferenceEquals(owner,TravelReconnectOwner()))throw new InvalidOperationException("Travel or Adventure changed while offline.");
        if(owner is FollowReconnect follower){ResumeActiveFollow(follower,now);return;}
        var cid=Player.ContentId;
        if(houseEntryRun is {} houses && houses.Actor!=cid && houses.Phase!=HouseEntryPhase.Login ||
            nativeWorldTrip is {} world && world.Character!=cid ||
            nativeHousingTrip is {} housing && housing.Character!=cid ||
            estateTrip is {} estate && estate.Character!=cid ||
            nativeAethernetTrip is {} shard && shard.Character!=cid ||
            questChainActive && questChainCharacter!=cid ||
            rewardRun is {} rewards && rewards.Character!=cid ||
            independentQuestId!=0 && independentQuestCharacter!=cid ||
            nativeEventActive && nativeEventCharacter!=cid)
            throw new InvalidOperationException("The interrupted task belongs to a different character.");

        // Capture only a plain destination. A route to an NPC or workshop is
        // recomputed by its parent, which can identify the current object.
        bool direct=ReferenceEquals(owner,independentNavigationRun);
        bool flight=FlightActive;
        var goal=flight?flightGoal:independentGoal;
        float range=flight?flightRange:independentRange;
        bool same=flight?flightCharacter==cid && flightTerritory==Client.TerritoryType:
            independentCharacter==cid && independentTerritory==Client.TerritoryType && independentInteractionTarget==0;
        StopIndependentWalk("Reconnected · checking travel from current position",resetFailure:true);

        RecheckTravelAfterLogin(now);
        if(houseEntryRun is {} visit)
        {
            visit.Connection.Reset();
            visit.Deadline=now.AddMinutes(6);
            visit.Next=now.AddSeconds(2);
            visit.DoorCheck=visit.MissingSince=default;
            // A confirmed visit must still come from a real interior record.
            if(visit.Phase==HouseEntryPhase.Confirm)visit.Sent=now;
            nextRosterRead=adventureNext=default;
            houseEntryStatus="Reconnected · rechecking current house";
        }
        if(gardenTendRoute!=null || gardenHouseHarvest!=null || gardenHousePlant!=null ||
            gardenAutoPlantPlan!=null || gardenCareRun?.Running==true)
        {
            StopNativeGardenMove("Rechecking garden after login");
            gardenCareRun?.Reconnected(now);
            gardenCareNext=now.AddSeconds(3);
            gardenTendDeadline=now.AddMinutes(10);
            gardenAdventureNext=gardenCareNext;
            gardenPlotApproaching=gardenPlotApproachAttempted=false;
            gardenArrival.Reset();gardenConnection.Reset();
            gardenEstateLanding=null;
            if(!gardenTendStarted && !HouseRouteTravelActive)gardenTendTravelSent=false;
            nextRosterRead=adventureNext=default;
            RequestStorageRefresh();
        }
        else if(nativeGardenMove is {} move)
        {
            if(move.Target!=0 || move.Plot!=null)StopNativeGardenMove("Recheck the garden entrance after reconnecting.");
            else {move.Deadline=now.AddSeconds(90);move.HardDeadline=now.AddMinutes(3);}
        }
        if(eventAccountActive || questChainActive || nativeEventActive || independentQuestId!=0 || rewardRun!=null ||
            keyboundBuying || KeyboundReconnectActive)RecheckAdventureAfterLogin(now);
        if(direct)
        {
            if(!same)throw new InvalidOperationException("The interrupted route's target or territory changed.");
            IndependentWalk(goal,range,now,allowFlight:flight,preferFlight:flight);
        }
    }

    private void RecheckTravelAfterLogin(DateTimeOffset now)
    {
        if(nativeWorldTrip is {} world)
        {
            // An accepted transfer has one result. Let the arrival detector
            // settle it and do not submit a second World Visit request.
            world.Started=world.StageAt=now;
            world.Next=now.AddSeconds(1);
            if(!world.TransferCommitted && Player.CurrentWorld.RowId!=world.Leg)
            {
                if(Player.CurrentWorld.RowId!=world.Source)
                    throw new InvalidOperationException("World changed outside the interrupted journey.");
                world.GatewaySent=world.SelectingVisit=world.VisitRejected=false;
                world.ApproachGoal=null;world.ApproachAttempt=0;
                world.PartyLeaveSent=world.PartyLeaveConfirmed=false;
                SetNativeTravelStage(world,NativeTravelStage.Gateway,"Reconnected · checking World Visit destination");
            }
        }
        if(nativeHousingTrip is {} h)
        {
            nativeHousingTrip=new NativeHousingTrip{Character=h.Character,World=h.World,District=h.District,
                Ward=h.Ward,Plot=h.Plot,WardOnly=h.WardOnly,ShardOnly=h.ShardOnly,Geometry=h.Geometry,
                Started=now,StageAt=now,Next=now.AddSeconds(1),WorldSent=h.WorldSent};
        }
        if(nativeAethernetTrip is {} shard)
        {
            // Existing arrival verification runs before a new interaction.
            shard.Started=now;shard.Next=now.AddSeconds(1);shard.Stage=0;
            shard.ApproachAttempt=0;shard.ApproachGoal=null;shard.CrystalObject=0;
            shard.InteractionAt=default;shard.Teleported=false;
        }
        if(estateHomeReturn is {} home)
        {
            home.ReadinessDeadline=default;home.Arrival.Reset();home.Next=now.AddSeconds(1);
        }
        if(estateTrip is {} trip)
        {
            // Never follow a stored door object across a login. Check that the
            // same estate is still owned before using its current entry route.
            var address=AddressOf(EstateDestinationHouse(trip.Property));
            if(address==null || !SameEstate(address,trip.Destination))
                throw new InvalidOperationException("Could not confirm the original estate after login.");
            estateTrip=null;
            StartEstateTravelCommand((trip.Property,trip.Mode,trip.Label),trip.RefreshYard);
            if(estateTrip!=null)
            {
                estateTrip.WorkshopRun=trip.WorkshopRun;
                estateTrip.CraftReturn=trip.CraftReturn;
            }
        }
        if(bringTrip is {} bring)bringTrip=bring with{Deadline=now.AddMinutes(10),NotBefore=now.AddSeconds(2)};
        if(shoppingTravel is {} shopping)
        {
            shoppingTravelGate.Reset();
            shoppingTravel=shopping with{Deadline=now.AddMinutes(10),NotBefore=now.AddSeconds(2)};
        }
        if(goSeeHomeTrip is {} go)goSeeHomeTrip=go with{Started=now};
        if(goSeeFriendTrip is {} friend)
        {
            friend.Started=now;friend.Next=now.AddSeconds(1);
            if(friend.Friend is {} previous)friend.Tried.Remove((previous.Id,previous.Kind));
            friend.Friend=null;friend.MenuSeen=false;friend.Opened=default;
        }
    }
}
