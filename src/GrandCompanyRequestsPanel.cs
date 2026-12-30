using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private bool GcMatches(GcRequest row)=>gcFilter switch
    {
        1=>row.Job<16,2=>row.Job>=16,3=>row.Bonus,_=>true
    };

    private void DrawGcRequests()
    {
        if(!VoyagesPaired || ventureScope!=config.PairingKey || config.SharedRoster is not {} roster)
        {
            ImGui.TextWrapped("Pair with Journal to share daily requests.");
            return;
        }
        var current=CurrentSharedCharacter();
        if(!Player.IsLoaded || current==null || current.ContentId!=Player.ContentId.ToString())
        {
            ImGui.TextWrapped("Log in on a paired character.");
            return;
        }
        var now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long reset=GcRequestPolicy.NextReset(now);
        var copies=roster.People.SelectMany(p=>p.Characters.Select(c=>(Person:p,Character:c,List:GcSnapshot(c.Id))))
            .Where(x=>GcRequestPolicy.Today(x.List,now)).DistinctBy(x=>x.Character.Id)
            .OrderByDescending(x=>x.Character.Id==current.Id).ThenBy(x=>x.Person.Name).ThenBy(x=>x.Character.Name).ToArray();
        if(GcTourActive)
        {
            bool scanning=GcScanActive;
            if(ImGui.Button(scanning?"Stop daily scan":"Stop GC turn-ins"))
                StopVentures(scanning?"Daily scan stopped. Saved lists are still available.":"GC turn-ins stopped. Check any open hand-in.");
            ImGui.TextWrapped((ventureRun?.Progress??"")+" · "+VentureLiveStatus);
            return;
        }
        if(gcTourRequested)
        {
            gcTourRequested=false;
            if(gcTourMessage=="")gcTourMessage=ventureStatus;
        }
        if(gcTourMessage!="")ImGui.TextWrapped(gcTourMessage);
        if(roster.People.FirstOrDefault(p=>p.Characters.Any(c=>c.Id==current.Id)) is {} person)
        {
            DrawGcScan(person,current,reset);
            if(GcTourActive)return;
            SameLineIfFits(ButtonWidth("Copy my list"));
        }
        ImGui.BeginDisabled(GcRequestTurnInBusy || GcCapturePending || VentureBusy);
        if(ImGui.Button("Copy my list"))RequestGcCopy();
        ImGui.EndDisabled();
        MarketHelp("Save the Personnel Officer's Supply and Provisioning tabs together. Away from the officer, Companion tries Timers → Next Mission Allowance.");
        SameLineIfFits(92);
        if(ImGui.SmallButton("Sync now"))venturePoll=default;
        MarketHelp(ventureSyncStatus);
        SameLineIfFits(180);
        ImGui.TextDisabled($"{copies.Length} lists · reset in {(reset-now)/3600}h {(reset-now)/60%60:D2}m");
        if(gcCaptureNotice!="")ImGui.TextWrapped(gcCaptureNotice);
        if(gcRequestsMessage!="")ImGui.TextWrapped(gcRequestsMessage);
        if(gcRequestTurnInStatus!="")ImGui.TextWrapped(gcRequestTurnInStatus);
        if(GcRequestTurnInBusy && ImGui.Button("Stop turn-ins"))CancelGcRequestTurnIn();
        if(copies.Length==0)
        {
            ImGui.TextWrapped("No lists for today. Start a daily scan on your crafter to collect requests and return here with a combined materials list.");
            return;
        }
        ImGui.SetNextItemWidth(150);
        ImGui.Combo("##gc-filter",ref gcFilter,"All requests\0Supply · crafters\0Provisioning · gatherers\0Starred only\0");
        SameLineIfFits(200);
        ImGui.SetNextItemWidth(194);
        ImGui.Combo("##gc-page",ref gcPage,"Character lists\0Materials / Artisan / GBR\0");
        if(gcPage==0)
        {
            SameLineIfFits(104);
            if(ImGui.SmallButton("Select all")){gcExclude.Clear();gcSkipJobs.Clear();}
            SameLineIfFits(60);
            if(ImGui.SmallButton("None"))foreach(var x in copies)gcExclude.Add(x.Character.Id);
        }
        var recipients=copies.Where(x=>!gcExclude.Contains(x.Character.Id)).Select(x=>(x.Character,
            Rows:x.List!.Rows.Where(r=>!r.Done && GcMatches(r) && !gcSkipJobs.Contains((x.Character.Id,r.Job))).ToArray()))
            .Where(m=>m.Rows.Length>0).ToArray();
        var totals=GcRequestPolicy.Combine(current.Id,recipients.Select(x=>(x.Character.Id,x.Rows)));
        ImGui.TextWrapped($"{recipients.Length} selected · {recipients.Sum(x=>x.Rows.Length)} requests · {totals.Count} item types to supply from {current.Name}");
        if(gcPage==0 && ImGui.Button("Prepare materials"))gcPage=1;
        if(gcPage==1 && ImGui.SmallButton("Character lists"))gcPage=0;
        SameLineIfFits(175);
        ImGui.BeginDisabled(!recipients.Any(x=>x.Character.Id!=current.Id) || GcRequestTurnInBusy);
        if(ImGui.Button("Add to Item Delivery…"))RetrievalTry(()=>gcRequestsMessage=PrepareGcRequestDelivery(current,recipients));
        ImGui.EndDisabled();
        MarketHelp("Review recipients and the carrier. Quantities are bag targets per character. Select your own list too to reserve your turn-ins.");
        if(gcPage==1)
        {
            DrawGcMaterials(totals);
            return;
        }
        var mine=recipients.FirstOrDefault(x=>x.Character.Id==current.Id).Rows??[];
        DrawGcTour(current,recipients,reset);
        if(GcTourActive)return;
        if(mine.Length>0)
        {
            ImGui.BeginDisabled(GcRequestTurnInBusy || VentureBusy || WorkshopUiBusy);
            if(ImGui.Button($"Turn in mine ({mine.Length})"))BeginGcRequestTurnIn(current.Id,reset,mine,gcUseHq);
            MarketHelp("Open Supply and Provisioning Missions at your Personnel Officer. Checks selected requests for this character, skipping items that are missing or protected.");
            SameLineIfFits(142);
            ImGui.Checkbox("Use HQ first",ref gcUseHq);
            MarketHelp("Off uses NQ only. On allows HQ hand-ins and prefers HQ for the bonus.");
            ImGui.EndDisabled();
        }
        foreach(var x in copies)
        {
            var c=x.Character;
            var rows=x.List!.Rows;
            ImGui.PushID(c.Id);
            bool enabled=!gcExclude.Contains(c.Id);
            if(ImGui.Checkbox("##include",ref enabled))
            {
                if(enabled)gcExclude.Remove(c.Id);else gcExclude.Add(c.Id);
            }
            ImGui.SameLine();
            bool open=ImGui.TreeNode($"{c.Name} @ {c.World} · {x.Person.Name} / {c.Account} · {rows.Count(r=>r.Done)}/{rows.Length} done###gc-character");
            if(open)
            {
                ImGui.TextDisabled($"{(x.List.Officer?"Personnel Officer":"Timers")} · copied {DateTimeOffset.FromUnixTimeSeconds(x.List.Captured):HH:mm} UTC · last known bags");
                foreach(var row in rows.Where(GcMatches))
                {
                    var id=(c.Id,row.Job);
                    bool selected=enabled && !row.Done && !gcSkipJobs.Contains(id);
                    ImGui.PushID(row.Job);
                    ImGui.BeginDisabled(!enabled || row.Done);
                    if(ImGui.Checkbox("##request",ref selected))
                    {
                        if(selected)gcSkipJobs.Remove(id);else gcSkipJobs.Add(id);
                    }
                    ImGui.EndDisabled();
                    ImGui.SameLine();
                    DrawItemRowIcon(row.Item,compact:true);
                    string state=row.Done?"Done":$"{row.Owned:N0}/{row.Quantity:N0} in bags";
                    ImGui.TextWrapped($"{VentureJob(row.Job)} · {(row.Bonus?"★ ":"")}{SearchItemName(row.Item)} · {state}");
                    if(row.Exp>0 && ImGui.IsItemHovered())ImGui.SetTooltip($"{row.Exp:N0} EXP · {row.Seals:N0} seals");
                    ImGui.PopID();
                }
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
    }
}
