using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private sealed record GcTourList(string Content,string Account,string World,GcRequest[] Rows);
    private sealed record GcTour(string Pairing,long Reset,bool Hq,Dictionary<string,GcTourList> Lists,
        string ResumeGarden="",string Service="",GcScanSession? Scan=null);
    private string gcTourMessage="";
    private bool gcTourHq,gcTourRequested;
    private bool GcTourActive=>ventureRequest?.Daily!=null || ventureRun?.Request.Daily!=null;

    private bool GcTourValid(GcTour tour,DateTimeOffset now)=>tour.Pairing==ventureScope &&
        tour.Pairing==config.PairingKey && VoyagesPaired && GcRequestPolicy.NextReset(now.ToUnixTimeSeconds())==tour.Reset;
    private static bool GcTourMember(GcTour tour,SharedCharacter c)=>tour.Lists.TryGetValue(c.Id,out var entry) &&
        !string.IsNullOrEmpty(entry.Content) && entry.Content==c.ContentId && c.AccountId==entry.Account && c.World==entry.World &&
        (tour.Service.Length==0 || c.GameAccountKey==tour.Service);
    private bool GcHandInContext(VRun? route,string characterId)
    {
        if(route==null)return !VentureBusy;
        return ventureRun==route && route.Request.Daily is {Scan:null} tour && GcTourValid(tour,DateTimeOffset.UtcNow) &&
            route.Stage==VStage.Supplies && route.Request.Action==SupplyAction.GcRequests &&
            route.Visit is {Phase:SupplyPhase.List,DailyStarted:true,DailyVerified:false} visit &&
            route.Target.Id==characterId && GcTourMember(tour,route.Target) &&
            visit.Company==SupplyFunds().Company && visit.Npc!=0 && Targets.Target?.GameObjectId==visit.Npc;
    }

    private bool GcDeliveryActive=>deliveryRun.Length!=0 || DeliveryWriting || roundAction.Length!=0 ||
        menuDelivery!=null || itemTrade.DeliveryOwned || TraderRunning;

    private void DrawGcTour(SharedCharacter current,(SharedCharacter Character,GcRequest[] Rows)[] recipients,long reset)
    {
        var person=config.SharedRoster?.People.FirstOrDefault(p=>p.Characters.Any(c=>c.Id==current.Id));
        if(person==null)return;
        var targets=recipients.Where(c=>person.Characters.Any(t=>t.Id==c.Character.Id)).ToArray();
        bool busy=VentureBusy || WorkshopUiBusy || GcCapturePending || GcRequestTurnInBusy || GcDeliveryActive;
        const string dialog="Auto turn-in selected";
        ImGui.BeginDisabled(busy || targets.Length==0);
        if(ImGui.Button("Auto turn-in selected…"))
        {
            gcTourHq=false;
            ImGui.OpenPopup(dialog);
        }
        ImGui.EndDisabled();
        MarketHelp("After delivery, visit the Personnel Officer on each selected character belonging to your logged-in person, then return to this character.");
        if(!BeginVenturePopup(dialog,34))return;
        try
        {
            ImGui.TextWrapped($"{person.Name} · {targets.Length} characters · {targets.Sum(t=>t.Rows.Length)} requests");
            ImGui.TextWrapped($"Visit each Grand Company on its character’s home world. Teleports may cost gil. Return to {current.Name} when finished.");
            if(targets.Length!=recipients.Length)
                ImGui.TextColored(SupplyOrange,$"{recipients.Length-targets.Length} belong to other people. Run those from their own client.");
            ImGui.TextWrapped("Each stop checks live bags and today's requests. Missing or protected items and requests without enough seal room stay pending.");
            ImGui.Checkbox("Use HQ first on this run",ref gcTourHq);
            if(ImGui.TreeNode("Review characters"))
            {
                foreach(var row in targets)
                    ImGui.TextWrapped($"{row.Character.Name} @ {row.Character.World} · {row.Rows.Length} jobs · {GcRequestPolicy.Need(row.Rows).Count} item types short at last check");
                ImGui.TreePop();
            }
            bool close=VisibleFollowAddon("GrandCompanySupplyList") || VisibleFollowAddon("ContentsInfoDetail") ||
                VisibleFollowAddon("Request") || VisibleFollowAddon("GrandCompanySupplyReward");
            if(close)ImGui.TextWrapped("Close the officer or Timers window before starting.");
            if(busy)ImGui.TextWrapped("Finish the active delivery or other work first.");
            ImGui.BeginDisabled(busy || close || targets.Length==0);
            if(ImGui.Button("Start turn-ins"))
            {
                var lists=targets.ToDictionary(t=>t.Character.Id,t=>new GcTourList(t.Character.ContentId,
                    t.Character.AccountId,t.Character.World,t.Rows));
                gcTourMessage="";
                gcTourRequested=true;
                RequestVentures(person,targets.Select(t=>t.Character),action:SupplyAction.GcRequests,
                    daily:new GcTour(ventureScope,reset,gcTourHq,lists));
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndDisabled();
            SameLineIfFits(ButtonWidth("Cancel"));
            if(ImGui.Button("Cancel"))ImGui.CloseCurrentPopup();
        }
        finally{EndVenturePopup();}
    }

    private unsafe void BeginGcTourVisit(VRun run,SharedCharacter current,DateTimeOffset now,bool open)
    {
        var tour=run.Request.Daily!;
        if(open || GcDeliveryActive || GcRequestTurnInBusy)
        {StopVentures("Close the bell or finish the current delivery before starting GC requests.");return;}
        if(!GcTourMember(tour,current) || current.ContentId!=Player.ContentId.ToString())
        {SkipVentureStop(run,now,"Check character or service account");return;}
        if(tour.Scan is {} scan && scan.OfficerFor!=current.Id)
        {
            BeginGcTimerScan(run,current,now,scan);
            return;
        }
        if(Player.HomeWorld.RowId!=Player.CurrentWorld.RowId)
        {
            if(run.GcHomeAttempted || !StartNativeWorldTravel(Player.HomeWorld.RowId,"gc-requests"))
            {SkipVentureStop(run,now,"Could not return home · "+nativeTravelStatus);return;}
            run.GcHomeAttempted=true;
            return;
        }
        if(!GcRequestOwner(out _))
        {
            if(now-run.Started>TimeSpan.FromSeconds(15))SkipVentureStop(run,now,"No Grand Company or bags unavailable");
            return;
        }
        if(tour.Scan!=null)
        {
            var company=SupplyFunds().Company;
            if(company is <1 or >3){SkipVentureStop(run,now,"No Grand Company");return;}
            TravelToGcOfficer(run,company,now);
            return;
        }
        var rows=GcRequestPolicy.Pending(tour.Lists[current.Id].Rows,GcToday(current.Id),tour.Reset,now.ToUnixTimeSeconds());
        if(rows==null || rows.Length==0)
        {SkipVentureStop(run,now,rows==null?"Daily requests changed":"Already complete");return;}
        if(!rows.Any(r=>RetrievalHeld(r.Item,RetrievalQuality.NqOnly)>=r.Quantity ||
            tour.Hq && RetrievalHeld(r.Item,RetrievalQuality.HqOnly)>=r.Quantity))
        {SkipVentureStop(run,now,"No complete NQ"+(tour.Hq?" or HQ":"")+" request in bags");return;}
        var funds=SupplyFunds();
        if(funds.Company is <1 or >3 || funds.Max<=0 || funds.Balance<0 || funds.Balance>=funds.Max)
        {SkipVentureStop(run,now,"Check company and free seal space");return;}
        TravelToGcOfficer(run,funds.Company,now);
    }

    private void TravelToGcOfficer(VRun run,int company,DateTimeOffset now)
    {
        run.Visit=new(company,false,true,default);
        run.Visit.To(SupplyPhase.Reach,now);
        run.Go(VStage.Supplies,now,600);
        ventureStatus=run.Target.Name+" · travelling to the Personnel Officer";
    }

    private void TickGcTourVisit(VRun run,SupplyVisit visit,DateTimeOffset now)
    {
        var tour=run.Request.Daily!;
        string id=run.Target.Id;
        if(!GcTourValid(tour,now) || !GcTourMember(tour,run.Target) || GcDeliveryActive)
        {StopVentures("GC selection, day or active delivery changed. Check the officer window.");return;}
        if(tour.Scan is {} scan)
        {
            ReadGcOfficerOnly(run,visit,scan,now);
            return;
        }
        if(!visit.DailyStarted)
        {
            if(!TryReadGcRequests(out var live))
            {
                if(now-visit.Changed>TimeSpan.FromSeconds(15))StopVentures("Could not verify the Personnel Officer's daily list.");
                return;
            }
            var pending=GcRequestPolicy.Pending(tour.Lists[id].Rows,live,tour.Reset,now.ToUnixTimeSeconds());
            if(pending==null || !GcSave(run.Target,GcRequestPolicy.Save(GcSnapshot(id),now.ToUnixTimeSeconds(),true,live)))
            {StopVentures("The officer list changed. Refresh today's requests.");return;}
            visit.DailyStarted=true;
            if(pending.Length>0)BeginGcRequestTurnIn(id,tour.Reset,pending,tour.Hq,run);
            else {gcRequestTurnInStatus="All selected requests already complete";visit.DailyVerified=true;}
        }
        if(gcHandIn?.Route==run)
        {
            TickGcRequestTurnIn(now);
            ventureStatus=run.Target.Name+" · "+gcRequestTurnInStatus;
            run.Next=now.AddMilliseconds(150);
            return;
        }
        if(!visit.DailyVerified)
        {StopVentures("GC turn-ins paused · "+gcRequestTurnInStatus);return;}
        visit.Asked=false;
        visit.To(SupplyPhase.Exit,now);
    }
}
