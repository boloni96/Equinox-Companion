using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // This session starts with identities only. No rows are ever approved for
    // submission. Track successful reads even when a snapshot hasn't changed.
    private sealed class GcScanSession(bool officerFallback,bool parkAtFc)
    {
        public readonly bool OfficerFallback=officerFallback;
        public readonly bool ParkAtFc=parkAtFc;
        public readonly GcScanJobs Jobs=new();
        public readonly HashSet<string> AtFc=[];
        public readonly Dictionary<string,string> ParkingSkipped=[];
        public NativeHousingTrip? ParkingTrip;
        public readonly Dictionary<string,GcDailyList> Saved=[];
        public string OfficerFor="";
        public GcScanWindows? Windows;
    }
    private sealed class GcScanWindows(ulong owner)
    {
        public readonly ulong Owner=owner;
        public uint Timers,Detail;
        public bool Closing;
    }
    private bool GcScanActive=>ventureRequest?.Daily?.Scan!=null || ventureRun?.Request.Daily?.Scan!=null;
    private readonly HashSet<string> gcScanExcluded=[];
    private bool gcScanFallback=true,gcParkAtFc=true;
    private string gcScanOwner="";

    private void DrawGcScan(SharedPerson person,SharedCharacter current,long reset)
    {
        const string dialog="Scan daily requests";
        if(gcQueuedScan is {} queued)
        {
            ImGui.TextWrapped($"Daily scan queued · {queued.Targets.Length} characters · start and finish on {queued.Origin.Name}");
            ImGui.TextWrapped(gcScanWait);
            if(ImGui.SmallButton("Cancel queued scan")){gcQueuedScan=null;gcTourMessage="Daily scan cancelled.";}
            return;
        }
        if(ImGui.Button("Scan daily requests…"))
        {
            gcScanOwner=current.Id;
            ImGui.OpenPopup(dialog);
        }
        MarketHelp("Choose characters to visit, copy their requests and return here with a combined materials list.");
        if(!BeginVenturePopup(dialog,40))return;
        try
        {
            if(current.Id!=gcScanOwner){ImGui.CloseCurrentPopup();return;}
            var all=OrderedSharedCharacters(person).DistinctBy(c=>c.Id).OrderByDescending(c=>c.Id==current.Id).ToArray();
            bool Available(SharedCharacter c)=>GcScanAvailable(c,current);
            ImGui.TextWrapped($"Scan {person.Name}’s characters and return to {current.Name} @ {current.World}. No items will be submitted.");
            if(ImGui.SmallButton("Select all"))gcScanExcluded.Clear();
            SameLineIfFits(120);
            if(ImGui.SmallButton("This account"))
            {
                gcScanExcluded.Clear();
                foreach(var c in all.Where(c=>c.AccountId!=current.AccountId))gcScanExcluded.Add(c.Id);
            }
            SameLineIfFits(65);
            if(ImGui.SmallButton("None"))foreach(var c in all)gcScanExcluded.Add(c.Id);
            SameLineIfFits(112);
            if(ImGui.SmallButton("Missing lists"))
            {
                gcScanExcluded.Clear();
                foreach(var c in all.Where(c=>GcRequestPolicy.Today(GcSnapshot(c.Id),DateTimeOffset.UtcNow.ToUnixTimeSeconds())))
                    gcScanExcluded.Add(c.Id);
            }
            bool includeHome=Available(current) && !gcScanExcluded.Contains(current.Id);
            ImGui.BeginDisabled(!Available(current));
            if(VenturePopupCheck("gc-include-start",$"Scan {current.Name}’s own list before leaving",ref includeHome))
            {
                if(includeHome)gcScanExcluded.Remove(current.Id);else gcScanExcluded.Add(current.Id);
            }
            ImGui.EndDisabled();
            if(!includeHome)ImGui.TextWrapped($"Return to {current.Name} at the end without scanning this character.");
            if(ImGui.BeginChild("##gc-scan-list",new Vector2(0,ImGui.GetFrameHeightWithSpacing()*Math.Clamp(all.Length-1,2,9)+6)))
            {
                foreach(var c in all)
                {
                    if(c.Id==current.Id)continue;
                    bool available=Available(c);
                    bool take=available && !gcScanExcluded.Contains(c.Id);
                    string state=!available?"verify account":GcRequestPolicy.Today(GcSnapshot(c.Id),DateTimeOffset.UtcNow.ToUnixTimeSeconds())?"copied today":"";
                    ImGui.BeginDisabled(!available);
                    if(VenturePopupCheck("gc-scan-"+c.Id,$"{c.Name} @ {c.World} · {c.Account}"+(state==""?"":" · "+state),ref take))
                    {
                        if(take)gcScanExcluded.Remove(c.Id);else gcScanExcluded.Add(c.Id);
                    }
                    ImGui.EndDisabled();
                }
            }
            ImGui.EndChild();
            var targets=all.Where(c=>Available(c) && !gcScanExcluded.Contains(c.Id)).ToArray();
            if(targets.Any(c=>c.AccountId!=current.AccountId))
                ImGui.TextWrapped("Use This account if your other account is already logged in on another client.");
            VenturePopupCheck("gc-officer-fallback","Visit the Personnel Officer if Timers is incomplete",ref gcScanFallback);
            VenturePopupCheck("gc-return-fc","Return each character to their FC for delivery",ref gcParkAtFc);
            if(gcParkAtFc){
                ImGui.TextWrapped("Stay at the FC house, workshop or yard. Otherwise travel to the FC meeting point.");
                SameLineIfFits(32);
                WorkshopInfoHint("The request list is kept even if travel fails.");
            }
            if(gcScanFallback || gcParkAtFc)ImGui.TextDisabled("Travel may cost gil.");
            var now=DateTimeOffset.UtcNow;
            string? wait=GcScanBlocker(now);
            bool duplicates=targets.Select(c=>c.ContentId).Distinct().Count()!=targets.Length;
            if(wait!=null)ImGui.TextWrapped(wait);
            if(wait!=null && gcRoundDraft==null)ImGui.TextWrapped($"Queue this scan to start when {current.Name} is free. It expires at the daily reset.");
            if(duplicates)ImGui.TextWrapped("Check duplicate characters in the paired roster.");
            ImGui.BeginDisabled(gcRoundDraft!=null || duplicates || targets.Length==0);
            if(ImGui.Button((wait==null?"Start scan":"Scan when free")+$" ({targets.Length})"))
            {
                var plan=new GcScanPlan(ventureScope,reset,person.Id,current,targets,gcScanFallback,gcParkAtFc);
                if(wait==null)StartGcScan(plan,person,current,now);
                else
                {
                    gcQueuedScan=plan;
                    gcQueuedCheck=default;
                    gcTourMessage="";
                    gcScanWait=wait;
                }
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndDisabled();
            SameLineIfFits(85);
            if(ImGui.Button("Cancel"))ImGui.CloseCurrentPopup();
        }
        finally{EndVenturePopup();}
    }

    private unsafe void BeginGcTimerScan(VRun run,SharedCharacter current,DateTimeOffset now,GcScanSession scan)
    {
        if(gcRequestsOwner!=Player.ContentId || GcPanelDay()!=run.Request.Daily!.Reset || !GcRequestOwner(out var state))
        {
            if(now-run.Started>TimeSpan.FromSeconds(20))SkipVentureStop(run,now,"No Grand Company or inventory unavailable");
            return;
        }
        int jobs=0;
        for(int job=8;job<=18;job++)if(state->GetClassJobLevel(job,false)>0)jobs|=1<<job;
        if(!scan.Jobs.Ready(Player.ContentId,jobs,VS.Owners.GetValueOrDefault(current.Id)?.Levels,now))
        {
            ventureStatus=current.Name+" · verifying crafting and gathering jobs";
            if(now-run.Started>TimeSpan.FromSeconds(20))SkipVentureStop(run,now,"Job levels could not be verified");
            return;
        }
        if(jobs==0){SkipVentureStop(run,now,"No crafting or gathering jobs unlocked");return;}
        if(SellerAddon("ContentsInfo")!=null || SellerAddon("ContentsInfoDetail")!=null ||
            SellerAddon("GrandCompanySupplyList")!=null || GcCapturePending)
        {StopVentures("Close the open mission window and restart the scan.");return;}
        gcTimerPanel=default;
        if(!OpenGcTimers()){GcScanFallback(run,scan,now);return;}
        scan.Windows=new(Player.ContentId);
        run.Go(VStage.ReadGcTimers,now,20);
        ventureStatus=current.Name+" · reading Supply and Provisioning in Timers";
    }

    private bool SaveGcScan(VRun run,GcScanSession scan,GcRequest[] rows,bool officer,DateTimeOffset now)
    {
        var tour=run.Request.Daily!;
        if(!GcTourValid(tour,now) || !GcTourMember(tour,run.Target) || tour.Reset!=GcPanelDay() ||
            !GcRequestPolicy.CoversJobs(scan.Jobs.Expected,rows))return false;
        string id=run.Target.Id;
        try
        {
            var data=GcRequestPolicy.Save(GcSnapshot(id),now.ToUnixTimeSeconds(),officer,rows)
                with{Captured=now.ToUnixTimeSeconds()};
            if(!GcSave(run.Target,data))return false;
            scan.Saved[id]=data;
            return true;
        }
        catch(InvalidOperationException){return false;}
    }

    private unsafe void TickGcTimerScan(VRun run,SharedCharacter current,DateTimeOffset now)
    {
        if(run.Request.Daily?.Scan is not {} scan || scan.Windows is not {} w || w.Owner!=Player.ContentId ||
            current.Id!=run.Target.Id || !GcTourMember(run.Request.Daily,current) || GcDeliveryActive ||
            GcRequestTurnInBusy || SellerAddon("GrandCompanySupplyList")!=null)
        {StopVentures("Daily scan interrupted · character, delivery or window changed.");return;}
        if(!w.Closing)
        {
            ObserveGcPanels();
            var timers=SellerAddon("ContentsInfo");
            var detail=SellerAddon("ContentsInfoDetail");
            if(timers!=null && w.Timers==0)w.Timers=timers->Id;
            if(detail!=null && (w.Detail==0 && gcTimerOpen.Step!=2 || w.Detail!=0 && w.Detail!=detail->Id) ||
                timers!=null && timers->Id!=w.Timers)
            {StopVentures("Timers changed during the scan. Check the open window.");return;}
            if(detail!=null)w.Detail=detail->Id;
            if(gcTimerOpen.Step==2 && TryReadGcTimers(out var rows))
                SaveGcScan(run,scan,rows,false,now);
            if(GcCapturePending)return;
            w.Closing=true;
        }
        if(!CloseGcScanWindows(w))return;
        scan.Windows=null;
        gcCaptureNotice="";
        if(!scan.Saved.TryGetValue(current.Id,out var copy))
        {GcScanFallback(run,scan,now);return;}
        VentureNote(current.Name,$"Timers · {GcRequestPolicy.Sections(copy.Rows)} · {copy.Rows.Count(r=>!r.Done)} outstanding");
        run.Go(VStage.Leave,now,40);
    }

    private unsafe bool CloseGcScanWindows(GcScanWindows w,bool stopping=false)
    {
        if(w.Owner!=Player.ContentId || !Player.IsLoaded)return true;
        var detail=SellerAddon("ContentsInfoDetail");
        if(detail!=null)
        {
            if(detail->Id!=w.Detail)return false;
            CloseSellerAddon("ContentsInfoDetail");
            if(!stopping)return false;
        }
        var timers=SellerAddon("ContentsInfo");
        if(timers!=null && timers->Id==w.Timers){CloseSellerAddon("ContentsInfo");return false;}
        return true;
    }

    private void ReleaseGcTimers(GcScanSession scan)
    {
        if(scan.Windows is not {} w)return;
        scan.Windows=null;
        if(gcTimerOpen.Owner==w.Owner)gcTimerOpen=default;
        gcCaptureNotice="";
        CloseGcScanWindows(w,stopping:true);
    }

    private void GcScanFallback(VRun run,GcScanSession scan,DateTimeOffset now)
    {
        gcCaptureNotice="";
        if(!scan.OfficerFallback)
        {SkipVentureStop(run,now,"Incomplete Timers list · officer fallback off");return;}
        scan.OfficerFor=run.Target.Id;
        VentureNote(run.Target.Name,"Timers incomplete · checking the Personnel Officer");
        run.Go(VStage.Prepare,now,120);
    }

    private void ReadGcOfficerOnly(VRun run,SupplyVisit visit,GcScanSession scan,DateTimeOffset now)
    {
        if(VisibleFollowAddon("Request") || VisibleFollowAddon("GrandCompanySupplyReward") || VisibleFollowAddon("SelectYesno"))
        {StopVentures("Unexpected request during the daily scan. Check the Personnel Officer window.");return;}
        if(TryReadGcRequests(out var live))
            visit.DailyVerified=SaveGcScan(run,scan,live,true,now);
        if(!visit.DailyVerified && now-visit.Changed<TimeSpan.FromSeconds(15))return;
        gcRequestTurnInStatus=visit.DailyVerified?$"Officer · {GcRequestPolicy.Sections(live)} · {live.Count(r=>!r.Done)} outstanding":
            "Could not verify today's list at the Personnel Officer.";
        visit.Asked=false;
        visit.To(SupplyPhase.Exit,now);
    }

    private string FinishGcScan(VRun run,GcScanSession scan,DateTimeOffset now)
    {
        var tour=run.Request.Daily!;
        if(!GcTourValid(tour,now) || GcPanelDay()!=tour.Reset || run.Origin.ContentId!=Player.ContentId.ToString())
            return "Daily scan ended after the character or day changed. Scan the new requests before preparing materials.";
        var verified=scan.Saved.Where(s=>GcRequestPolicy.ConfirmedScan(s.Value,GcSnapshot(s.Key),now.ToUnixTimeSeconds()))
            .Select(s=>s.Key).ToHashSet();
        gcLastCompletedScan=scan;
        gcLists=new();
        gcExclude.Clear();
        foreach(var (_,c) in DeliveryCharacters())if(!verified.Contains(c.Id))gcExclude.Add(c.Id);
        gcSkipJobs.Clear();
        gcFilter=0;
        gcPage=verified.Count>0?1:0;
        gcPlan=null;gcMaterialsRefresh=0;gcPlanError="";
        gcRequestTurnInStatus=gcRequestsMessage=gcCaptureNotice="";
        venturePoll=default;
        gcOpenRequests=true;
        OpenRetriever();
        int missing=tour.Lists.Count-verified.Count;
        return $"Back on {run.Origin.Name} · {verified.Count}/{tour.Lists.Count} lists verified"+
            " · "+GcRequestPolicy.Sections(verified.SelectMany(id=>scan.Saved[id].Rows))+
            (scan.ParkAtFc?$" · {verified.Count(scan.AtFc.Contains)} at their FC":"")+
            (scan.ParkingSkipped.Count==0?"":$" · {scan.ParkingSkipped.Count} FC stops skipped · see character lists")+
            (missing==0?"":$" · {missing} excluded · see Auto Ventures → Activity");
    }
}
