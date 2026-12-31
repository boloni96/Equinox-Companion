using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private string gcRequestsMessage="",gcRequestsPair="";
    private bool gcOpenRequests,gcUseHq,gcCopyPending;
    private long gcPoll,gcNextReset;
    private ulong gcRequestsOwner;
    private readonly HashSet<string> gcExclude=[];
    private readonly HashSet<(string Id,int Job)> gcSkipJobs=[];
    private int gcFilter,gcPage;
    private GcDailyList? GcSnapshot(string id)=>VentureRead<VentureRoster>("c/"+id)?.GcRequests;
    private GcRequest[] GcToday(string id)
    {
        var list=GcSnapshot(id);
        return GcRequestPolicy.Today(list,DateTimeOffset.UtcNow.ToUnixTimeSeconds())?list!.Rows:[];
    }

    private bool GcSave(SharedCharacter character,GcDailyList list)
    {
        if(ventureScope!=config.PairingKey || !VoyagesPaired || character.ContentId!=Player.ContentId.ToString() ||
            CurrentSharedCharacter()?.Id!=character.Id)return false;
        var key="c/"+character.Id;
        // This is a separate observation on the paired character. Preserve bell
        // timers and the time they were recorded, even for a never-hired character.
        var roster=VentureRead<VentureRoster>(key)??new VentureRoster(VentureTokens(),VentureSpace(),list.Captured,[]);
        if(!VentureSyncPolicy.ValidRoster(roster))return false;
        if(roster.GcRequests!=list)VentureSet(key,roster with{GcRequests=list});
        return true;
    }

    private void RequestGcCopy()
    {
        gcRequestsMessage="";
        gcCopyPending=OpenGcTimers();
        gcPoll=0;
    }

    private unsafe void TickGcRequests(DateTimeOffset now)
    {
        long utc=now.ToUnixTimeSeconds();
        if(gcRequestsPair!=ventureScope || gcRequestsOwner!=Player.ContentId || gcNextReset<=utc)
        {
            if(GcRequestTurnInBusy)CancelGcRequestTurnIn();
            if(gcRequestsPair!=ventureScope || gcNextReset<=utc)
            {
                gcExclude.Clear();gcSkipJobs.Clear();gcRoundDraft=null;
                gcLastCompletedScan=null;
                gcTourMessage="";
                gcScanExcluded.Clear();
            }
            gcTimerOpen=default;gcCopyPending=false;gcUseHq=false;
            gcCaptureNotice=gcRequestsMessage=gcRequestTurnInStatus="";
            gcNextReset=GcRequestPolicy.NextReset(utc);
            gcRequestsPair=ventureScope;gcRequestsOwner=Player.ContentId;gcPoll=0;
            gcPlan=null;
        }
        if(gcQueuedScan!=null)TickQueuedGcScan(now);
        if(!VoyagesPaired || !Player.IsLoaded || ventureScope!=config.PairingKey)return;
        ObserveGcPanels();
        if(GcScanActive)return; // The scan owns the read and records its result, even for unchanged lists.
        if(gcHandIn is {Route:null})TickGcRequestTurnIn(now);
        long tick=Environment.TickCount64;
        if(tick<gcPoll)return;
        gcPoll=tick+(gcCopyPending || GcRequestTurnInBusy?250:1500);
        if(!GcCapturePending)gcCopyPending=false;
        if(CurrentSharedCharacter() is not {} character || character.ContentId!=Player.ContentId.ToString())return;
        var old=GcSnapshot(character.Id);
        bool saved=GcRequestPolicy.Today(old,utc);
        if(!gcCopyPending && !saved)return;
        if(!GcRequestOwner(out _) || GcPanelDay()!=gcNextReset)return;
        bool officer=TryReadGcRequests(out var rows);
        if(!officer && (!gcCopyPending || !TryReadGcTimers(out rows)))
        {
            if(!saved || gcCopyPending || GcRequestTurnInBusy)return;
            // Stock can arrive by trade while the officer is closed. Refresh only
            // this character's bag observations, never infer completion from a loss.
            var high=new Dictionary<uint,int>();
            var held=RetrievalBagTotals(high);
            rows=old!.Rows.Select(r=>r with{Owned=held.GetValueOrDefault(r.Item),HqOwned=high.GetValueOrDefault(r.Item)}).ToArray();
            if(rows.SequenceEqual(old.Rows))return;
            GcSave(character,old with{Rows=rows});
            return;
        }
        try
        {
            var list=GcRequestPolicy.Save(old,utc,officer,rows);
            if(!GcSave(character,list)){gcRequestsMessage="Waiting for verified character and inventory.";return;}
            if(gcCopyPending)
            {
                gcRequestsMessage=$"Saved {list.Rows.Length} requests for {character.Name} · {list.Rows.Count(r=>!r.Done)} outstanding";
                gcPage=0;
                gcExclude.Remove(character.Id);
                gcPlan=null;
            }
        }
        catch(Exception e){gcRequestsMessage=e.Message;}
        finally{gcCopyPending=false;}
    }

    private unsafe void DrawGcRequestToolbar()
    {
        if(!config.EnableRetriever || !VoyagesPaired || !Player.IsLoaded || VentureBusy ||
            VisibleFollowAddon("GrandCompanySupplyReward") || VisibleFollowAddon("Request"))return;
        var board=SellerAddon("GrandCompanySupplyList");
        if(board==null || !board->IsReady)return;
        var view=ImGui.GetMainViewport();
        float height=ImGui.GetFrameHeight()+12;
        float y=board->Y+board->GetScaledHeight(true)+3;
        if(y+height>view.Size.Y)y=board->Y-height-3;
        var anchor=new Vector2(Math.Clamp((float)board->X,0,Math.Max(0,view.Size.X-360)),Math.Max(0,y));
        ImGui.SetNextWindowPos(view.Pos+anchor,ImGuiCond.Always);
        PushRetainerToolbarStyle();
        try
        {
            if(ImGui.Begin("GC requests###eq-gc-copy",ImGuiWindowFlags.NoDecoration|ImGuiWindowFlags.NoSavedSettings|
                ImGuiWindowFlags.AlwaysAutoResize|ImGuiWindowFlags.NoFocusOnAppearing|ImGuiWindowFlags.NoMove))
            {
                ImGui.BeginDisabled(GcCapturePending || GcRequestTurnInBusy);
                if(ImGui.Button("Copy list"))RequestGcCopy();
                ImGui.EndDisabled();
                MarketHelp("Save both daily tabs to this character’s paired list. Recopying replaces the same day’s requests.");
                ImGui.SameLine();
                if(ImGui.Button("Organizer · GC requests")){gcOpenRequests=true;gcPage=0;OpenRetriever();}
                if(GcRequestTurnInBusy){ImGui.SameLine();if(ImGui.Button("Stop"))CancelGcRequestTurnIn();}
                else if(gcCaptureNotice!="" || gcRequestsMessage!="")
                {
                    ImGui.SameLine();
                    ImGui.TextUnformatted(GcCapturePending?"Reading…":gcCaptureNotice!=""?"Check list":"Info");
                    if(ImGui.IsItemHovered())ImGui.SetTooltip(gcCaptureNotice!=""?gcCaptureNotice:gcRequestsMessage);
                }
            }
            ImGui.End();
        }
        finally{ImGui.PopStyleVar(2);ImGui.PopStyleColor(7);}
    }
}
