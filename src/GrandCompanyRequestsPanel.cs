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
            if(GcTourActive || gcQueuedScan!=null)return;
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
            ImGui.TextWrapped($"No lists for today. Choose Scan daily requests to visit your characters and return to {current.Name}.");
            ImGui.TextWrapped("After the scan, prepare the combined list with storage, GatherBuddy, Where Is Cheap and Artisan. Send one or more lists through Item Delivery.");
            return;
        }
        ImGui.SetNextItemWidth(150);
        ImGui.Combo("##gc-filter",ref gcFilter,"All requests\0Supply · crafters\0Provisioning · gatherers\0Starred only\0");
        SameLineIfFits(200);
        ImGui.SetNextItemWidth(194);
        ImGui.Combo("##gc-page",ref gcPage,"Character lists\0Materials / Artisan / GBR\0");
        SameLineIfFits(105);
        if(ImGui.SmallButton("All lists")){gcExclude.Clear();gcSkipJobs.Clear();gcFilter=0;}
        MarketHelp("Select every list for today and all unfinished jobs, including lists from earlier scans.");
        SameLineIfFits(60);
        if(ImGui.SmallButton("None"))foreach(var x in copies)gcExclude.Add(x.Character.Id);
        var recipients=copies.Where(x=>!gcExclude.Contains(x.Character.Id)).Select(x=>(x.Character,
            Rows:x.List!.Rows.Where(r=>!r.Done && GcMatches(r) && !gcSkipJobs.Contains((x.Character.Id,r.Job))).ToArray()))
            .Where(m=>m.Rows.Length>0).ToArray();
        var totals=GcRequestPolicy.Combine(current.Id,recipients.Select(x=>(x.Character.Id,x.Rows)));
        var needs=recipients.Where(x=>x.Character.Id!=current.Id)
            .ToDictionary(x=>x.Character.Id,x=>GcRequestPolicy.Need(x.Rows));
        int stops=needs.Count(x=>x.Value.Count>0);
        ImGui.TextWrapped($"{recipients.Length} lists selected · {recipients.Sum(x=>x.Rows.Length)} requests · {totals.Count} item types to prepare on {current.Name}");
        void Review(string? only=null)
        {
            var selected=GcListSelection.ForDelivery(recipients,current.Id,only);
            RetrievalTry(()=>gcRequestsMessage=PrepareGcRequestDelivery(current,selected));
        }
        bool deliveryBusy=GcRequestTurnInBusy || GcDeliveryActive || gcAfterTrade!=null || VentureBusy;
        if(gcPage==0 && ImGui.Button("Prepare selected lists"))gcPage=1;
        if(gcPage==1 && ImGui.SmallButton("Character lists"))gcPage=0;
        SameLineIfFits(196);
        ImGui.BeginDisabled(stops==0 || deliveryBusy);
        if(ImGui.Button($"Deliver selected ({stops})…"))Review();
        ImGui.EndDisabled();
        MarketHelp("Review the route in Item Delivery. Each character gets their own outstanding items. Select your list to reserve your hand-ins.");
        if(deliveryBusy && stops>0)ImGui.TextWrapped("Finish active work before starting Item Delivery.");
        else if(stops==0 && needs.Count>0)ImGui.TextDisabled("The other selected characters have their requested items.");
        if(gcPage==1)
        {
            DrawGcMaterials(new GcMaterialSelection(current.Id,recipients.Select(x=>(x.Character.Id,x.Rows)).ToArray()));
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
            var status="";
            if(gcLastCompletedScan is {ParkAtFc:true} scan && scan.Saved.ContainsKey(c.Id))
                status=scan.AtFc.Contains(c.Id)?" · FC confirmed at scan":scan.ParkingSkipped.ContainsKey(c.Id)?" · FC stop skipped":"";
            bool open=ImGui.TreeNode($"{c.Name} @ {c.World} · {x.Person.Name} / {c.Account} · {rows.Count(r=>r.Done)}/{rows.Length} done{status}###gc-character");
            if(open)
            {
                if(gcLastCompletedScan?.ParkingSkipped.TryGetValue(c.Id,out var reason)==true)
                    ImGui.TextWrapped("FC stop skipped · "+reason);
                if(c.Id!=current.Id && enabled && needs.TryGetValue(c.Id,out var missing))
                {
                    if(missing.Count==0)ImGui.TextDisabled("Already in bags at last check.");
                    else
                    {
                        ImGui.BeginDisabled(deliveryBusy);
                        if(ImGui.SmallButton("Deliver this list…"))Review(c.Id);
                        ImGui.EndDisabled();
                        MarketHelp("Review only this recipient in Item Delivery. Your own selected requests stay reserved.");
                        SameLineIfFits(200);
                        ImGui.TextDisabled($"{missing.Count} item types · {missing.Values.Sum():N0} units short");
                    }
                }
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
                    string state=row.Done?"Done":row.HqOwned is int high && high>0?
                        $"Need {row.Quantity:N0} · {row.Owned-high:N0} NQ · {high:N0} HQ":$"{row.Owned:N0}/{row.Quantity:N0} in bags";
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
