using FFXIVClientStructs.FFXIV.Client.Game;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private bool BeginGcParking(VRun run,DateTimeOffset now)
    {
        if(run.Request.Daily?.Scan is not {ParkAtFc:true} scan || !scan.Saved.ContainsKey(run.Target.Id) ||
            scan.AtFc.Contains(run.Target.Id) || scan.ParkingSkipped.ContainsKey(run.Target.Id))return false;
        roundFcNegativeAt=roundFcProbe=default;
        ventureStatus=run.Target.Name+" · checking the FC meeting point";
        run.Go(VStage.ParkGc,now,60);
        return true;
    }

    private void ReleaseGcParking(GcScanSession scan)
    {
        if(scan.ParkingTrip!=null && scan.ParkingTrip==nativeHousingTrip)
            StopNativeHousing("Daily scan FC travel ended.");
        scan.ParkingTrip=null;
    }

    private void FinishGcParking(VRun run,DateTimeOffset now,string? reason=null)
    {
        var scan=run.Request.Daily!.Scan!;
        ReleaseGcParking(scan);
        if(reason==null)scan.AtFc.Add(run.Target.Id);
        else scan.ParkingSkipped[run.Target.Id]=reason;
        ventureStatus=reason==null?"At the FC estate":"FC stop skipped · "+reason;
        VentureNote(run.Target.Name,ventureStatus);
        run.Go(VStage.Leave,now,40);
    }

    private unsafe void TickGcParking(VRun run,SharedCharacter current,DateTimeOffset now)
    {
        var tour=run.Request.Daily!;
        var scan=tour.Scan!;
        if(!GcScanPlan.Matches(run.Target,current) || !GcTourMember(tour,current) ||
            GcDeliveryActive || GcRequestTurnInBusy)
        {StopVentures("Daily scan stopped · character or delivery changed during FC travel.");return;}
        if(scan.ParkingTrip!=null && scan.ParkingTrip==nativeHousingTrip)
        {
            ventureStatus=current.Name+" · "+nativeHousingStatus;
            return;
        }
        if(now<characterReadyAt || WorkflowTravelActive() || WorkflowWait(now)!=null || LifestreamBusy() ||
            Player.CurrentWorld.RowId==0 || Player.HomeWorld.RowId==0)return;
        if(current.FcMember==false || run.Target.FcId.Length>0 && run.Target.FcId!="0" && current.FcId!=run.Target.FcId)
        {FinishGcParking(run,now,"No FC or membership changed");return;}
        if(Player.CurrentWorld.RowId!=Player.HomeWorld.RowId)
        {
            if(run.GcHomeAttempted || scan.ParkingTrip!=null ||
                !StartNativeWorldTravel(Player.HomeWorld.RowId,"gc-requests"))
            {FinishGcParking(run,now,"Cannot return home · "+nativeTravelStatus);return;}
            run.GcHomeAttempted=true;
            return;
        }

        // A scan can leave a character inside their own FC. Item Delivery
        // still uses its outdoor meeting point when the carrier arrives.
        var address=RecipientFcAddress();
        if(address==null || address.WorldId!=Player.HomeWorld.RowId || address.Apartment)
        {
            if(now-run.Started>TimeSpan.FromSeconds(10))FinishGcParking(run,now,"FC estate unavailable");
            return;
        }
        var housing=HousingManager.Instance();
        if(housing==null)return;
        if(housing->CurrentTerritory!=null && !housing->CurrentTerritory->IsLoaded())return;
        if(housing->CurrentTerritory!=null &&
            housing->GetCurrentHousingTerritoryType() is (HousingTerritoryType.Indoor or HousingTerritoryType.Workshop))
        {
            var inside=GcAtFcInterior(address,ReadEstateInterior(housing),Player.CurrentWorld.RowId);
            if(inside==null)return;
            if(inside==true){FinishGcParking(run,now);return;}
        }
        if(address.DistrictName is not {Length:>0} district)
        {FinishGcParking(run,now,"FC district unavailable");return;}
        // Use the delivery check for the yard and verified street landing.
        bool? here;
        try{here=AtReceiverEstate(address);}
        catch(InvalidOperationException e){FinishGcParking(run,now,e.Message);return;}
        bool attempted=scan.ParkingTrip!=null;
        bool? available=here==false && !attempted ? RoundFcTeleport(now) : null;
        switch(GcParkingDecision(here,attempted,available))
        {
            case GcParkingStep.Wait:return;
            case GcParkingStep.Arrived:FinishGcParking(run,now);return;
            case GcParkingStep.Unavailable:
                FinishGcParking(run,now,attempted?"FC arrival unconfirmed · "+nativeHousingStatus:"No available FC teleport");
                return;
        }
        if(!TryGoSeeEstateTeleport(address.WorldId,district,address.Ward,address.Plot) || nativeHousingTrip==null)
        {FinishGcParking(run,now,"FC teleport could not start");return;}
        scan.ParkingTrip=nativeHousingTrip;
        ventureStatus=$"{current.Name} · returning to {district} W{address.Ward} P{address.Plot}";
        run.Deadline=now.AddMinutes(4);
    }
}
