using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private readonly GcJournalRefresh gcJournal=new();
    private GcListFilter gcLists=new();

    private void DrawGcListFilters((SharedPerson Person,SharedCharacter Character,GcDailyList? List)[] all,
        SharedCharacter current)
    {
        float width=Math.Clamp((ImGui.GetContentRegionAvail().X-28)/3f,130f,230f);
        var own=all.FirstOrDefault(x=>x.Character.Id==current.Id).Person ??
            config.SharedRoster?.People.FirstOrDefault(p=>p.Characters.Any(c=>c.Id==current.Id));
        string Owner(SharedPerson p)=>p.Name+(p.Id==own?.Id?" (mine)":"");
        var selected=all.FirstOrDefault(x=>x.Person.Id==gcLists.Person).Person;
        ImGui.SetNextItemWidth(width);
        if(ImGui.BeginCombo("##gc-list-owner",gcLists.Person==""?"All people":selected==null?"Person unavailable":Owner(selected)))
        {
            if(ImGui.Selectable($"All people · {all.Length}",gcLists.Person==""))
                gcLists=gcLists with{Person="",Account=""};
            foreach(var group in all.GroupBy(x=>x.Person.Id).OrderByDescending(g=>g.Key==own?.Id))
                if(ImGui.Selectable($"{Owner(group.First().Person)} · {group.Count()}###gc-p-{group.Key}",gcLists.Person==group.Key))
                    gcLists=gcLists with{Person=group.Key,Account=""};
            ImGui.EndCombo();
        }
        var accounts=all.Where(x=>gcLists.Person=="" || x.Person.Id==gcLists.Person)
            .Where(x=>!string.IsNullOrEmpty(x.Character.AccountId))
            .GroupBy(x=>(x.Person.Id,x.Character.AccountId)).ToArray();
        var account=accounts.FirstOrDefault(g=>g.Key.Id==gcLists.Person && g.Key.AccountId==gcLists.Account);
        SameLineIfFits(width);ImGui.SetNextItemWidth(width);
        if(ImGui.BeginCombo("##gc-list-account",gcLists.Account==""?"All accounts":account?.First().Character.Account??"Account unavailable"))
        {
            if(ImGui.Selectable("All accounts",gcLists.Account==""))gcLists=gcLists with{Account=""};
            foreach(var group in accounts)
            {
                var row=group.First();
                if(ImGui.Selectable($"{row.Person.Name} / {row.Character.Account} · {group.Count()}###gc-a-{group.Key.Id}-{group.Key.AccountId}",group==account))
                    gcLists=gcLists with{Person=group.Key.Id,Account=group.Key.AccountId};
            }
            ImGui.EndCombo();
        }
        SameLineIfFits(width);ImGui.SetNextItemWidth(width);
        var search=gcLists.Search;
        if(ImGui.InputTextWithHint("##gc-list-search","Character or world",ref search,80))
            gcLists=gcLists with{Search=search};
    }
    private bool GcMatches(GcRequest row)=>gcFilter switch
    {
        1=>row.Job<16,2=>row.Job>=16,3=>row.Bonus,_=>true
    };

    private void DrawGcRequests()
    {
        if(!VoyagesPaired)
        {
            ImGui.TextWrapped("Pair with Journal to share daily requests.");
            return;
        }
        var clock=DateTimeOffset.UtcNow;
        var refresh=gcJournal.Visit(ImGui.GetFrameCount(),clock);
        if(refresh.Directory && rosterTask==null && !rosterReadFailed)nextRosterRead=default;
        // Reuse in-flight requests and keep the normal backoff after an error.
        bool deferred=ventureSync.RostersWaiting(ventureBook,clock);
        if(refresh.Lists && ventureScope==config.PairingKey && ventureSynced && ventureExchange==null && !deferred)
            venturePoll=default;
        if(ventureScope!=config.PairingKey || config.SharedRoster is not {} roster)
        {
            ImGui.TextWrapped(rosterReadFailed?rosterStatus:"Loading characters from Journal…");
            return;
        }
        var current=CurrentSharedCharacter();
        if(!Player.IsLoaded || current==null || current.ContentId!=Player.ContentId.ToString())
        {
            ImGui.TextWrapped("Log in on a paired character.");
            return;
        }
        var now=clock.ToUnixTimeSeconds();
        long reset=GcRequestPolicy.NextReset(now);
        var allLists=roster.People.SelectMany(p=>p.Characters.Select(c=>(Person:p,Character:c,List:GcSnapshot(c.Id))))
            .Where(x=>GcRequestPolicy.Today(x.List,now)).DistinctBy(x=>x.Character.Id)
            .OrderByDescending(x=>x.Character.Id==current.Id).ThenBy(x=>x.Person.Name)
            .ThenBy(x=>x.Character.Account).ThenBy(x=>x.Character.Name).ToArray();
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
        MarketHelp("Complete lists opened in Timers or at the Personnel Officer are saved automatically and shared through Journal. Use this button to request a refresh.");
        SameLineIfFits(92);
        if(ImGui.SmallButton("Sync now"))
        {
            if(ventureExchange==null)venturePoll=default;
            if(rosterTask==null)nextRosterRead=default;
        }
        MarketHelp("Automatic on opening and every 15 seconds while visible. Click for an extra check.");
        int confirmed=allLists.Count(x=>GcJournalRefresh.Confirmed(ventureBook,x.Character.Id));
        string syncText=deferred?"List upload delayed · retrying automatically":
            ventureExchange!=null || clock>=venturePoll?"Checking Journal…":
            !ventureSynced?"Journal unavailable · retrying automatically":
            confirmed<allLists.Length?"Waiting for Journal confirmation":
            rosterReadFailed?"Character refresh failed · retrying automatically":
            rosterTask!=null || clock>=nextRosterRead?"Checking characters…":"Journal synced";
        ImGui.TextWrapped($"{syncText} · {confirmed}/{allLists.Length} lists synced · reset in {(reset-now)/3600}h {(reset-now)/60%60:D2}m");
        MarketHelp(ventureSyncStatus+" · "+rosterStatus);
        if(gcCaptureNotice!="")ImGui.TextWrapped(gcCaptureNotice);
        if(gcRequestsMessage!="")ImGui.TextWrapped(gcRequestsMessage);
        if(gcRequestTurnInStatus!="")ImGui.TextWrapped(gcRequestTurnInStatus);
        if(GcRequestTurnInBusy && ImGui.Button("Stop turn-ins"))CancelGcRequestTurnIn();
        if(allLists.Length==0)
        {
            ImGui.TextWrapped($"No lists for today. Choose Scan daily requests to visit your characters and return to {current.Name}.");
            ImGui.TextWrapped("You and your partner can also open the daily list in Timers or at the Personnel Officer. Companion saves each character’s requests automatically.");
            ImGui.TextWrapped("After the scan, prepare the combined list with storage, GatherBuddy, Where Is Cheap and Artisan. Send one or more lists through Item Delivery.");
            return;
        }
        if(!allLists.Any(x=>x.Character.Id==current.Id))
            ImGui.TextWrapped($"{current.Name} has no list yet. Open Next Mission Allowance in Timers or use Copy my list.");
        DrawGcListFilters(allLists,current);
        if(ImGui.SmallButton("Clear filters")){gcLists=new();gcFilter=0;}
        SameLineIfFits(175);
        var copies=allLists.Where(x=>gcLists.Matches(x.Person,x.Character)).ToArray();
        ImGui.TextDisabled($"Showing {copies.Length}/{allLists.Length} lists · only visible lists are used");
        if(copies.Length==0)return;
        if(gcPage==1 && copies.Any(x=>gcExclude.Contains(x.Character.Id)))
            ImGui.TextWrapped($"{copies.Count(x=>gcExclude.Contains(x.Character.Id))} shared lists outside this selection · use Character lists to include them.");
        ImGui.SetNextItemWidth(150);
        ImGui.Combo("##gc-filter",ref gcFilter,"All requests\0Supply · crafters\0Provisioning · gatherers\0Starred only\0");
        SameLineIfFits(200);
        ImGui.SetNextItemWidth(194);
        ImGui.Combo("##gc-page",ref gcPage,"Character lists\0Materials / Artisan / GBR\0");
        SameLineIfFits(105);
        if(ImGui.SmallButton("Select visible"))
            GcListFilter.SelectVisible(copies.Select(x=>x.Character.Id),gcExclude,gcSkipJobs,true);
        MarketHelp("Select all unfinished jobs on these lists. The job filter still applies. Hidden characters keep their selection.");
        SameLineIfFits(60);
        if(ImGui.SmallButton("None"))GcListFilter.SelectVisible(copies.Select(x=>x.Character.Id),gcExclude,gcSkipJobs,false);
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
                ImGui.TextWrapped(GcRequestPolicy.Sections(rows));
                if(!rows.Any(r=>r.Job<16))ImGui.TextDisabled("No crafting jobs detected on this character at the last scan.");
                if(!rows.Any(r=>r.Job>=16))ImGui.TextDisabled("No gathering jobs detected on this character at the last scan.");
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
