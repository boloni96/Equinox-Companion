namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private GcScanSession? gcLastCompletedScan;
    private GcScanPlan? gcQueuedScan;
    private string gcScanWait="";
    private DateTimeOffset gcQueuedCheck;

    private bool GcScanAvailable(SharedCharacter c,SharedCharacter current)=>
        ulong.TryParse(c.ContentId,out var id) && id!=0 && !string.IsNullOrEmpty(c.AccountId) &&
        (c.Id==current.Id || GardenServiceAccount(c)>=0);

    private string? GcScanBlocker(DateTimeOffset now)
    {
        if(gcRoundDraft!=null)return "In Item Delivery, choose Back to deliveries to close the daily draft.";
        if(gcAfterTrade!=null || GcRequestTurnInBusy)return "Waiting for GC turn-ins to finish.";
        if(GcDeliveryActive)return "Waiting for Item Delivery or trading to finish.";
        if(GcCapturePending)return "Waiting for the current list to finish copying.";
        if(VentureBusy)return (ventureRun?.Title??"Auto Ventures")+" · "+VentureLiveStatus;
        if(WorkshopUiBusy)return "Waiting for FC Workshop or Organizer to finish.";
        if(fleetRun!=null || fleetTour!=null || voyageStart!=null || fleetWatch?.Preparing==true)
            return "Waiting for the submarine run to finish.";
        if(WorkflowTravelActive() || assignedLogin!=null || NavigationArrivalPending(now))
            return "Waiting for travel to finish.";
        if(VentureDuty(true))return "Waiting for combat, a duty, trade or crafting to finish.";
        if(VisibleFollowAddon("GrandCompanySupplyList") || VisibleFollowAddon("ContentsInfo") ||
            VisibleFollowAddon("ContentsInfoDetail") || VisibleFollowAddon("Request") ||
            VisibleFollowAddon("GrandCompanySupplyReward") || VisibleFollowAddon("SelectYesno"))
            return "Close Timers, the Personnel Officer or the open prompt first.";
        return VentureStartBlocker(false,false,now,out _);
    }

    private void StartGcScan(GcScanPlan plan,SharedPerson person,SharedCharacter current,DateTimeOffset now)
    {
        if(!plan.Current(config.PairingKey,now.ToUnixTimeSeconds()) || !plan.CanStart(person,current,Player.ContentId) ||
            plan.Targets.Any(c=>!GcScanAvailable(c,current)))
        {
            gcTourMessage="Scan cancelled · check the day, starting character and selected service accounts.";
            return;
        }
        var lists=plan.Targets.ToDictionary(c=>c.Id,c=>new GcTourList(c.ContentId,c.AccountId,c.World,[]));
        var tour=new GcTour(ventureScope,plan.Reset,false,lists,Scan:new GcScanSession(plan.OfficerFallback,plan.ParkAtFc));
        gcTourMessage="";
        gcTourRequested=true;
        gcCopyPending=false;
        RequestVentures(person,plan.Targets,action:SupplyAction.GcRequests,daily:tour);
    }

    // The opt-in queue never interrupts another task or switches to the
    // starting character itself. Revalidate the entire selection before launch.
    private void TickQueuedGcScan(DateTimeOffset now)
    {
        if(gcQueuedScan is not {} plan || now<gcQueuedCheck)return;
        gcQueuedCheck=now.AddMilliseconds(500);
        void Cancel(string why){gcQueuedScan=null;gcTourMessage="Daily scan cancelled · "+why;}
        if(!VoyagesPaired || ventureScope!=config.PairingKey || !plan.Current(config.PairingKey,now.ToUnixTimeSeconds()))
        {Cancel("pairing or day changed.");return;}
        if(VentureBusy || fleetTour!=null || assignedLogin!=null || GcDeliveryActive)
        {gcScanWait=GcScanBlocker(now)??"Waiting for the current run.";return;}
        if(!Player.IsLoaded || Player.ContentId.ToString()!=plan.Origin.ContentId)
        {Cancel("the starting character changed.");return;}
        if(character!=Player.ContentId || now<characterReadyAt || CurrentSharedCharacter() is not {} current)return;
        if(GcScanBlocker(now) is {} wait){gcScanWait=wait;return;}
        if(config.SharedRoster?.People.FirstOrDefault(p=>p.Id==plan.Person) is not {} person)
        {Cancel("paired roster changed.");return;}
        gcQueuedScan=null;
        StartGcScan(plan,person,current,now);
    }
}
