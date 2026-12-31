using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.Game.Control;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Lives only on the pause that took control of Artisan. A second character or
    // another due routine cannot replace the original position during the handoff.
    private sealed class ArtisanReturn(ArtisanOrigin? origin):ArtisanReturnPlan(origin)
    {
        internal bool Active;
        internal NativeHousingTrip? WardTrip;
        internal NativeAethernetTrip? ShardTrip;
        internal string Walk="";
        internal bool OwnsWalk(string run,Vector3 goal)=>Walk.Length>0 && Walk==run && Origin?.Position==goal;
    }

    private bool ArtisanReturnActive=>artisanPause?.Return is {Active:true};
    private bool ArtisanReturnBusy=>independentMoving || independentSearch!=null || independentPath!=null ||
        independentRetryAt!=default || independentEntranceForward!=null || FlightActive;
    private bool ArtisanMovementBusy=>ArtisanReturnBusy || followSession.Armed || independentQuestId!=0 ||
        NativeGardenWalking || nativeEventActive || shoppingTravel!=null || sellerRun.Running;

    private unsafe ArtisanOrigin? ReadArtisanOrigin()
    {
        if(!Player.IsLoaded || Player.CurrentWorld.RowId==0 || Client.TerritoryType==0 || Objects.LocalPlayer is not {} player ||
            Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] || Conditions[ConditionFlag.LoggingOut])
            return null;
        var manager=HousingManager.Instance();
        if(manager==null || !float.IsFinite(player.Position.LengthSquared()))return null;
        var area=manager->GetCurrentHousingTerritoryType();
        var inside=ReadEstateInterior(manager);
        if(area is HousingTerritoryType.Workshop or HousingTerritoryType.Indoor && inside==null)return null;
        int ward=0;
        if(area==HousingTerritoryType.Outdoor)
        {
            ward=manager->GetCurrentWard()+1;
            if(ward is <1 or >60)return null;
        }
        return new(Player.CurrentWorld.RowId,Client.TerritoryType,player.Position,inside,ward);
    }

    private void EndArtisanMovement(ArtisanPause pause,string reason)
    {
        if(pause.Return is not {Active:true} trip)return;
        trip.Active=false;
        if(estateTrip?.CraftReturn==trip)StopEstateTravel(reason);
        if(trip.WardTrip!=null && nativeHousingTrip==trip.WardTrip)StopNativeHousing(reason);
        if(trip.ShardTrip!=null && nativeAethernetTrip==trip.ShardTrip)StopNativeAethernet(reason);
        if(trip.OwnsWalk(independentNavigationRun,independentGoal))StopIndependentWalk(reason);
    }

    private void StopArtisanReturn(string reason)
    {
        if(artisanPause is not {Return:{Active:true}} pause)return;
        pause.KeepPaused=true;
        pause.StopReason=reason;
        EndArtisanMovement(pause,reason);
        if(workshopCycle is {ListId:>0} cycle && pause.Owner==cycle.Character && SameWorkshopArtisanList(cycle.ListId))
            StopWorkshop(reason);
        artisanRestoreAt=default;
    }

    private void SkipArtisanReturn(ArtisanPause pause,string reason,DateTimeOffset now)
    {
        // Only retry a route we still own. A different walk or a player stop
        // must not be taken over. The next poll rechecks the exact list/index.
        var trip=pause.Return!;
        bool displaced=trip.Walk.Length>0 && !trip.OwnsWalk(independentNavigationRun,independentGoal);
        EndArtisanMovement(pause,reason);
        if(trip.Origin is {} spot && Player.IsLoaded &&
            FleetReturnRetry.CanRetryCraft(pause.ReturnRetries,pause.Owner,Player.ContentId,
                spot.World,Player.CurrentWorld.RowId,pause.KeepPaused,displaced))
        {
            pause.ReturnRetries++;
            pause.Return=new(spot);
            artisanRestoreAt=now.AddSeconds(5);
            artisanStatus="Rechecking the route to the crafting spot";
            RecordTravelPrompt("Retrying Artisan return",new{reason});
            return;
        }
        trip.ResumeInPlace();
        artisanRestoreAt=now.AddSeconds(1);
        artisanStatus="Waiting to resume Artisan here";
        RecordTravelPrompt("Artisan return skipped",new{reason});
    }

    private bool ReadyToCraftHere(DateTimeOffset now)
    {
        if(Objects.LocalPlayer==null || ArtisanMovementBusy || Conditions[ConditionFlag.Casting] ||
            Conditions[ConditionFlag.MountOrOrnamentTransition] || Conditions[ConditionFlag.InFlight] ||
            Conditions[ConditionFlag.Diving] || Conditions[ConditionFlag.OccupiedInEvent] ||
            Conditions[ConditionFlag.OccupiedInQuestEvent] || NavigationArrivalPending(now))return false;
        if(WorkflowWait(now) is {} wait){artisanStatus=wait;return false;}
        return !WaitForGroundDismount(now);
    }

    private unsafe void StartArtisanJourney(ArtisanReturn trip,ArtisanOrigin spot,DateTimeOffset now)
    {
        trip.Attempted=true;
        if(spot.Interior!=null)
        {
            string? command=spot.EstateCommand(i=>AddressOf(EstateDestinationHouse(i)));
            if(command==null || Player.HomeWorld.RowId!=spot.World)
                throw new InvalidOperationException("The original house is unavailable to this character.");
            var dest=EstateTravelCommand.Parse(command)!.Value;
            StartEstateTravelCommand(dest,refreshYard:true);
            if(estateTrip==null)throw new InvalidOperationException(estateTravelStatus);
            estateTrip.CraftReturn=trip;
            ArtisanNotice("Returning "+dest.Label+" before resuming Artisan.");
            return;
        }
        if(spot.Ward!=0)
        {
            // Ward-only travel never selects a plot. The final walk uses the saved point.
            StartNativeHousing(spot.World,DistrictName(spot.Territory)??"",spot.Ward,1,wardOnly:true);
            trip.WardTrip=nativeHousingTrip??throw new InvalidOperationException(bidTravelMessage);
            ArtisanNotice("Returning to the original housing ward before resuming Artisan.");
            return;
        }

        // Public areas only. Use a known, unlocked crystal on the exact map, or
        // a city shard on that map whose main aetheryte is unlocked.
        var telepo=Telepo.Instance();
        if(telepo==null || telepo->ActiveTeleportRequest)throw new InvalidOperationException("Teleport is unavailable.");
        telepo->UpdateAetheryteList();
        var unlocked=new HashSet<uint>();
        foreach(var entry in telepo->TeleportList)
            if(entry.SubIndex==0 && entry.AetheryteId!=0)unlocked.Add(entry.AetheryteId);
        var sheet=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Aetheryte>();
        var groups=sheet.Where(x=>x.IsAetheryte && x.AethernetGroup!=0 && unlocked.Contains(x.RowId))
            .Select(x=>x.AethernetGroup).ToHashSet();
        var target=sheet.Where(x=>x.Territory.RowId==spot.Territory &&
                (x.IsAetheryte ? unlocked.Contains(x.RowId) : groups.Contains(x.AethernetGroup)))
            .OrderByDescending(x=>x.IsAetheryte)
            .ThenBy(x=>IndependentCrystalPosition(x.RowId) is {} p?Vector3.DistanceSquared(p,spot.Position):float.MaxValue)
            .FirstOrDefault();
        if(target.RowId==0)throw new InvalidOperationException("No available teleport to the original area.");
        if(target.IsAetheryte)
        {
            if(!RequestNativePublicTeleport(target.RowId))throw new InvalidOperationException("Return teleport unavailable.");
            trip.TeleportUntil=now.AddSeconds(45);
        }
        else
        {
            if(!BeginNativeAethernet(target.RowId,out var why))throw new InvalidOperationException(why);
            trip.ShardTrip=nativeAethernetTrip;
        }
        ArtisanNotice("Returning to the original crafting area.");
    }

    private bool BackAtArtisanSpot(ArtisanReturn trip,ArtisanOrigin spot,DateTimeOffset now)
    {
        if(!trip.Active)
        {
            if(ArtisanMovementBusy)return false;
            trip.Active=true;
            trip.Deadline=now.AddSeconds(30);
        }
        if(Conditions[ConditionFlag.Casting] || NavigationArrivalPending(now))return false;
        var next=trip.Next(ReadArtisanOrigin(),now);
        if(next==ArtisanReturnStep.Wait)return false;
        if(trip.Walk.Length!=0 && !trip.OwnsWalk(independentNavigationRun,independentGoal))
            throw new InvalidOperationException("Another walk took over.");
        if(trip.Walk.Length==0 && ArtisanReturnBusy)return false;
        if(next==ArtisanReturnStep.Arrived)
        {
            if(trip.Walk.Length>0 && ArtisanReturnBusy)
            {
                StopIndependentWalk("Back at the crafting spot");
                return false; // Verify again with movement released.
            }
            return true;
        }
        if(next==ArtisanReturnStep.Blocked)
        {
            throw new InvalidOperationException("Could not confirm the original crafting area or room.");
        }
        if(trip.Walk.Length>0)
        {
            if(!ArtisanReturnBusy)throw new InvalidOperationException("The walk ended before reaching the crafting spot.");
            return false;
        }
        // Once the correct area is loaded, allow a short time for collision
        // data to become usable even if a long travel deadline was pending.
        if(next==ArtisanReturnStep.Walk && trip.Deadline>now.AddSeconds(30))trip.Deadline=now.AddSeconds(30);
        if(WorkflowWait(now) is {} wait){artisanStatus=wait;return false;}
        if(next==ArtisanReturnStep.Travel)
        {
            trip.Deadline=now.AddMinutes(7);
            StartArtisanJourney(trip,spot,now);
            return false;
        }
        var previous=independentNavigationRun;
        try{IndependentWalk(spot.Position,ArtisanOrigin.Range,now,allowFlight:false,geometryOnly:true);}
        finally
        {
            if(previous!=independentNavigationRun)trip.Walk=independentNavigationRun;
        }
        if(trip.Walk.Length>0)
        {
            trip.Deadline=now.AddMinutes(2);
            ArtisanNotice("Walking back to the original crafting spot.");
        }
        return false;
    }
}
