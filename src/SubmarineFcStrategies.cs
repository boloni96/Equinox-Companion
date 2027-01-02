using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Batch=EquinoxCompanion.FcStrategyBatch;
using Kits=EquinoxCompanion.SubmarineLevelKits;
using Policy=EquinoxCompanion.SubmarineProgression;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record StrategyFleet(string Id,string Company,string World,string Master,string Person,
        string Account,string Search,int Subs,int Enabled,Policy.StrategyReport? Report,bool Swaps);
    private readonly UiProjectionCache<StrategyFleet[]> strategyFleetCache=new(0);
    private string strategyQuery="";

    private Policy.StrategyReport StrategyReadiness(Policy.Choice choice,RosterSub[] crew)=>
        Policy.InspectStrategy(crew.FirstOrDefault()?.Rotation??Policy.PlanFleet([],choice,CurrentSubCap(),0),
            crew.Select(s=>new Policy.DispatchCheck(s.Boat,s.Effective,s.Gear,s.Upgrade)).ToArray(),
            crew.FirstOrDefault()?.Sectors??new HashSet<int>());

    private StrategyFleet[] StrategyFleets(FleetView view)
    {
        // The roster also refreshes on a timer for week changes and new workshop observations.
        var subs=RosterSubs(view);
        object source=subs.Length==0?(object)view:subs;
        return strategyFleetCache.Get(source,rosterRevision.ToString(),Environment.TickCount64,()=>{
            var members=(view.Roster?.People??[]).SelectMany(p=>p.Characters.Where(c=>c.FcMember!=false))
                .ToLookup(c=>c.FcId);
            var crews=subs.ToLookup(s=>s.Row.Fc);
            var index=view.Index;
            var rows=new List<StrategyFleet>();
            foreach(var id in Policy.Companies(index.Direct.Keys,index.CompanyCaches.Keys)){
                var fleet=crews[id].OrderBy(s=>s.Boat.Slot).ToArray();
                var first=fleet.FirstOrDefault();
                var cached=index.CompanyCaches.GetValueOrDefault(id);
                string company=first?.Row.Company??index.Direct.GetValueOrDefault(id)?.FcName??cached?.FcName??id;
                string world=first?.Row.World??members[id].FirstOrDefault()?.World??cached?.World??"";
                var owner=first==null && view.Roster is {} roster?
                    SharedHousePresentation.ResolveFleetOwner(roster,id,world,company):null;
                string master=first?.Master??owner?.Name??"?";
                string person=first?.Person??owner?.Person??"?";
                string account=first?.Account??owner?.Account??"?";
                var search=$"{company} {world} {master} {person} {account} "+string.Join(" ",members[id].Select(c=>c.Name));
                var report=Handoff(id) is {} choice?StrategyReadiness(choice,fleet):null;
                rows.Add(new(id,company,world,master,person,account,search,fleet.Length,
                    fleet.Count(s=>Policy.Enabled(s.Boat)),report,first?.Rotation?.Swaps==true));
            }
            return rows.OrderBy(r=>r.Company).ThenBy(r=>r.World).ThenBy(r=>r.Id).ToArray();
        });
    }

    private static string StrategySwap(Policy.Choice weekly,long now)
    {
        long next=weekly.WeeklyFrom+(weekly.WeekIndex(now)+1)*Policy.Week;
        return next>253402300799?"Check schedule":DisplayTime.Local(DateTimeOffset.FromUnixTimeSeconds(next));
    }

    private void DrawFcStrategies(FleetView view,long now)
    {
        var fleets=StrategyFleets(view);
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##strategy-search","FC, character, world, person or account…",ref strategyQuery,96);
        DrawSpareCheckButton(false);
        var query=strategyQuery.Trim();
        var rows=query.Length==0?fleets:fleets.Where(r=>r.Search.Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();
        DrawBulkStrategies(view,fleets,rows,now);
        ImGui.TextWrapped($"{rows.Length}/{fleets.Length} FCs · FC strategy first, saved voyages as fallback. Off stays disabled. Open Details for requirements and fixes.");
        if(rows.Length==0)return;
        if(!ImGui.BeginTable("fc-strategies-status",10,ImGuiTableFlags.RowBg|ImGuiTableFlags.ScrollY|
            ImGuiTableFlags.ScrollX|ImGuiTableFlags.SizingFixedFit|ImGuiTableFlags.Resizable))return;
        ImGui.TableSetupColumn("Free Company");
        ImGui.TableSetupColumn("Strategy",ImGuiTableColumnFlags.WidthFixed,
            ImGui.GetFontSize()*8.5f+ImGui.GetStyle().ItemSpacing.X+ButtonWidth("Details"));
        foreach(var name in new[]{"Gil jobs","FC master","World","Subs","Enabled","Person","Account","Next shift"})
            ImGui.TableSetupColumn(name);
        ImGui.TableSetupScrollFreeze(1,1);
        ImGui.TableHeadersRow();
        foreach(var row in rows){
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            DrawStrategyPick(row.Id);
            ImGui.SameLine();
            ImGui.TextUnformatted(row.Company);
            if(ImGui.IsItemHovered())ImGui.SetTooltip($"{row.Company} · {row.World}\nFC master · {row.Master} · {row.Person} / {row.Account}\nAll characters in this FC share one strategy.");
            ImGui.TableNextColumn();
            DrawFcStrategyControls(view,row.Id,row.Company,row.World,now);
            var current=Handoff(row.Id);
            ImGui.TableNextColumn();
            if(row.Report is {} report){
                if(report.Attention)ImGui.TextColored(ImGuiColors.ParsedGold,report.Status);
                else ImGui.TextUnformatted(report.Status);
                if(ImGui.IsItemHovered() && report.Detail.Length>0)ImGui.SetTooltip(report.Detail);
            }else ImGui.TextDisabled("—");
            ImGui.TableNextColumn();ImGui.TextUnformatted(row.Master=="?"?"Unverified":row.Master);
            ImGui.TableNextColumn();ImGui.TextUnformatted(row.World);
            ImGui.TableNextColumn();ImGui.TextUnformatted(row.Subs.ToString());
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.Enabled.ToString());
            if(ImGui.IsItemHovered())ImGui.SetTooltip("Every saved voyage except Off participates, including BEST. See Details for each sub's next dispatch.");
            ImGui.TableNextColumn();ImGui.TextUnformatted(row.Person);
            ImGui.TableNextColumn();ImGui.TextUnformatted(row.Account);
            ImGui.TableNextColumn();ImGui.TextUnformatted(row.Swaps && current is {Weekly:true} weekly?StrategySwap(weekly,now):"—");
        }
        ImGui.EndTable();
    }

    // Both the character's FC header and the fleet table edit the same FC key.
    // No vessel selection, character ID or current filter participates in a write.
    private void DrawFcStrategyControls(FleetView view,string fc,string company,string world,long now)
    {
        if(!Policy.HasCompany(fc))return;
        ImGui.PushID("company-strategy-"+fc);
        var current=Handoff(fc);
        int strategy=Policy.StrategyIndex(current);
        ImGui.SetNextItemWidth(ImGui.GetFontSize()*8.5f);
        if(ImGui.Combo("##strategy",ref strategy,"Off\0"+"3+1\0"+"2+2 weekly\0")){
            var boats=strategy==2?RosterSubs(view).Where(s=>s.Row.Fc==fc).Select(s=>s.Boat).ToArray():null;
            current=Policy.SelectStrategy(current,strategy,now,boats);
            SetHandoff(fc,current);
        }
        if(ImGui.IsItemHovered())ImGui.SetTooltip($"{company} · {world}\n3+1 needs one gil-ready sub and prefers slot 4.\n2+2 starts with the two highest ranks on gil duty. EXP breaks ties. Change the pair in Details.\n2+2 needs four enabled subs. One gil build can rotate with an R{Policy.Start}+ partner when sharing is on.\nSaved voyages resume if the strategy is off or cannot run.");
        ImGui.SameLine();
        if(ImGui.SmallButton("Details"))ImGui.OpenPopup("strategy-details");
        var viewport=ImGui.GetMainViewport();
        var font=ImGui.GetFontSize();
        var bounds=VenturePopupPolicy.Bounds(viewport.WorkPos,viewport.WorkSize,font,40);
        float height=MathF.Max(1,MathF.Min(font*27,viewport.WorkSize.Y*.70f));
        ImGui.SetNextWindowSize(new System.Numerics.Vector2(bounds.Width,0),ImGuiCond.Always);
        ImGui.SetNextWindowSizeConstraints(new(bounds.Width,0),new(bounds.Width,height));
        if(ImGui.BeginPopup("strategy-details")){
            ImGui.TextWrapped(company+" · "+world);
            DrawFcStrategyDetails(view,fc,current,now);
            ImGui.EndPopup();
        }
        ImGui.PopID();
    }

    private Policy.Choice DrawWeeklyStartPair(string fc,RosterSub[] crew,Policy.Choice settings)
    {
        int ranked=Policy.RankedPair(crew.Select(s=>s.Boat).ToArray());
        if(ranked==0){
            ImGui.TextWrapped("Open the workshop voyage panel to check all four slots and ranks before choosing the starting pair.");
            return settings;
        }
        // Crew is sorted by the four distinct workshop slots. Only the slot
        // mask is paired, so later EXP or different local observations cannot
        // silently change a saved selection on the other client.
        string Names(int mask)=>string.Join(" + ",SubmarineExchange.Indices(mask).Select(slot=>
            $"#{slot+1} {crew[slot].Row.Name} (R{crew[slot].Boat.Rank})"));
        bool busy=fleetRun?.Fc==fc || config.PendingVoyageExchanges.ContainsKey(fc) || Loans(fc).Count>0;
        int selected=settings.FirstPair;
        ImGui.BeginDisabled(busy);
        ImGui.SetNextItemWidth(Math.Min(ImGui.GetFontSize()*32,ImGui.GetContentRegionAvail().X*.72f));
        if(ImGui.BeginCombo("Week 1 gil pair",selected==0?"Existing rotation":Names(selected))){
            if(ImGui.Selectable("Highest ranks · "+Names(ranked)))selected=ranked;
            ImGui.Separator();
            for(int i=0;i<3;i++)for(int j=i+1;j<4;j++){
                int pair=(1<<i)|(1<<j);
                if(ImGui.Selectable(Names(pair),pair==selected))selected=pair;
            }
            ImGui.EndCombo();
        }
        ImGui.EndDisabled();
        if(ImGui.IsItemHovered())ImGui.SetTooltip($"Higher EXP breaks rank ties. Changing the pair keeps the weekly clock. Gil duty requires R{Policy.Start}+ and a qualifying build.");
        if(busy)ImGui.TextDisabled("Finish the fleet visit, swap or loan to change the pair.");
        return settings with{FirstPair=selected};
    }

    private void DrawFcStrategyDetails(FleetView view,string fc,Policy.Choice? current,long now)
    {
        RosterSub[] Crew()=>RosterSubs(view).Where(s=>s.Row.Fc==fc).OrderBy(s=>s.Boat.Slot).ToArray();
        bool weeklyView=current is {Weekly:true};
        bool options=true;
        if(current is {Weekly:true} weekly){
            var next=Crew().FirstOrDefault()?.Rotation?.Swaps==true?" · Next shift "+StrategySwap(weekly,now):"";
            ImGui.TextWrapped($"2+2 · Week {weekly.WeekIndex(now)+1}{next}");
            options=ImGui.CollapsingHeader("2+2 settings");
        }else if(current!=null)options=ImGui.CollapsingHeader("3+1 settings");
        if(current is {} settings && options){
            if(settings.Weekly){
                var recorded=Crew();
                settings=DrawWeeklyStartPair(fc,recorded,settings);
                bool share=settings.ShareParts;
                ImGui.BeginDisabled(config.PendingVoyageExchanges.ContainsKey(fc));
                if(ImGui.Checkbox("Share fitted parts when needed",ref share))settings=settings with{ShareParts=share};
                ImGui.EndDisabled();
                if(ImGui.IsItemHovered())ImGui.SetTooltip("Wait for the partner's return, collect both reports, then exchange only the parts needed to farm. Use bags first. With FC chest restocking enabled, borrow missing normal parts and return them to the same tab after verification.");
            }else{
                ImGui.TextWrapped($"3+1 · Slot 4 takes over when ready at R{Policy.Start}+.");
                var eligible=Crew().Where(s=>s.Boat.Slot<3 && Policy.Eligible(s.Boat)).ToArray();
                var preferred=eligible.FirstOrDefault(s=>settings.Matches(s.Boat));
                ImGui.SetNextItemWidth(ImGui.GetFontSize()*14);
                if(ImGui.BeginCombo("Until #4 is ready",preferred?.Row.Name??"Automatic")){
                    if(ImGui.Selectable("Automatic",preferred==null))settings=settings with{Slot=0,Registration=0};
                    foreach(var sub in eligible)
                        if(ImGui.Selectable($"#{sub.Boat.Slot+1} · {sub.Row.Name} · R{sub.Row.Rank}",preferred==sub))
                            settings=settings with{Slot=sub.Boat.Slot,Registration=sub.Boat.Registration};
                    ImGui.EndCombo();
                }
            }
            bool best=settings.BestGil,one=settings.OneUnlocker;
            ImGui.Checkbox("Best gil/day with equipped parts",ref best);
            if(ImGui.IsItemHovered())ImGui.SetTooltip("Checked uses BEST on unlocked, qualifying routes. Unchecked uses OJ.");
            ImGui.Checkbox("One unlocker per FC",ref one);
            if(ImGui.IsItemHovered())ImGui.SetTooltip("The highest-ranked leveler prioritizes a reachable unlock, then base EXP/day. Other levelers maximize base EXP/day.");
            settings=settings with{BestGil=best,OneUnlocker=one};
            if(settings!=current)SetHandoff(fc,settings);
            current=settings;
        }else if(current==null)ImGui.TextWrapped("Strategy off · Each submarine follows its saved voyage.");
        ImGui.Separator();
        var crew=Crew();
        DrawSpareStatus(fc);
        if(crew.Length==0){ImGui.TextWrapped("No subs recorded. Open the FC workshop voyage panel to refresh this fleet.");return;}
        if(options && current is {Weekly:true,ShareParts:true})DrawLevelKits(fc,crew);
        var report=current is {} choice?StrategyReadiness(choice,crew):null;
        var sharing=weeklyView?WeeklyPreview(view,crew,now):null;
        int forming=0,following=0;
        if(current is {Weekly:true,ShareParts:true} weeklyChoice && config.AutoFitSubmarineUpgrades &&
            PrioritizeGil(fc) && Kits.Automatic(LevelPreference(fc)) && crew.Length==4){
            var fleet=crew.Select(s=>s.Boat).ToArray();
            forming=Policy.StartingFarmers(fleet,weeklyChoice,now);
            if(forming!=0)following=Policy.StartingFarmers(fleet,weeklyChoice,now+Policy.Week);
        }
        if(report!=null){
            if(forming!=0)ImGui.TextColored(ImGuiColors.ParsedGold,$"Gil refits first · {crew.Count(s=>Policy.Eligible(s.Boat))}/2 fitted");
            else if(report.Attention)ImGui.TextColored(ImGuiColors.ParsedGold,report.Status);
            else ImGui.TextUnformatted(report.Status);
            if(ImGui.IsItemHovered())ImGui.SetTooltip(forming!=0?
                "Weekly targets include pending refits. Fitted counts only boats ready for gil now.\n"+
                "Saved voyages apply until a verified build can farm. Hover Next refit for parts and waits.":
                report.Detail+(sharing==null?"":"\n"+sharing.Schedule));
            if(options && sharing!=null)ImGui.TextWrapped(sharing.Schedule);
            if(weeklyPartNotes.TryGetValue(fc,out var note) && current is {Weekly:true,ShareParts:true})
                ImGui.TextWrapped(note);
        }
        var forecast=DrawRankSummary(view,fc,crew,current,now);
        DrawFcSchedule(fc,crew,current,now,report,sharing,forecast,forming,following);
        var upgrades=crew.Where(s=>s.NeedsUpgrade).ToArray();
        if(report!=null && upgrades.Length>0){
            if(ImGui.SmallButton($"Review upgrades in FC workshop ({upgrades.Length})")){
                ImGui.CloseCurrentPopup();
                OpenGilKitReview(upgrades);
            }
            if(ImGui.IsItemHovered())ImGui.SetTooltip("Review suggested parts for this FC. Nothing is queued or equipped.");
        }
    }

    private static string FcLaunchLabel(string mode)
    {
        if(mode==Policy.Best)return "BEST · verify";
        if(Policy.Leveling(mode))return mode=="Level up + unlock"?"EXP + unlock":"EXP";
        string route=mode.Replace("Preset · Fight Club · ","");
        return Policy.Routes.Any(r=>r.Route==route)?"Gil · "+route:route;
    }

    // Shared by the in-game schedule and the diagnostic export. A target after
    // sharing is distinct from the route possible with today's fitted parts.
    private static string FcTarget(Policy.Rotation plan,Policy.Boat boat,int target)=>
        !Policy.Enabled(boat)?"Off":target!=0?((target&(1<<boat.Slot))!=0?"Gil":"EXP"):
        !plan.Applies(boat)?"Saved":plan.Farmers.Contains(boat.Slot)?"Gil":"EXP";

    private static string WeeklyFitStatus(Policy.Boat boat,bool gap,bool needsParts,
        string detail,bool verified,bool checking)
    {
        bool check=detail.Length>0 && (!detail.StartsWith("Keep equipped",StringComparison.Ordinal) || !verified);
        return !Policy.Enabled(boat)?"Off":checking?"Checking…":
            boat.Rank is >0 and <Policy.Start?$"R77 in {Policy.Start-boat.Rank}":
            gap && needsParts?"Needs parts":gap?"Check route":
            check && !verified?"Check stock":check?"Review":"Keep";
    }

    private SubmarineMilestones.Row[]? rewardForecastCache;
    private string rewardForecastText="";
    private string SectorHint(uint[] missing,uint[] steps)
    {
        string Stops(uint[] ids)=>string.Join("\n",ids.Select(LootPlace));
        return "FC unlocks unconfirmed\n"+Stops(missing)+(steps.Length==0?
            "\nCheck the voyage map in the FC workshop.":"\nExplore next\n"+Stops(steps));
    }
    private string RouteProblem(SubmarineMilestones.Row row)=>row.MissingSectors.Length>0?
        SectorHint(row.MissingSectors,row.DiscoverySteps)+"\n"+row.Problem:row.Problem;

    private void DrawFcSchedule(string fc,RosterSub[] crew,Policy.Choice? settings,long now,
        Policy.StrategyReport? report,ExchangePreview? sharing,SubmarineMilestones.Row[]? forecast,int forming,int following)
    {
        int cap=CurrentSubCap();
        Policy.Rotation? rotation=null,current=null,next=null;
        if(settings is {Weekly:true} weekly){
            var boats=crew.Select(s=>s.Boat).ToArray();
            var anchored=Kits.Anchor(weekly,boats,cap,LevelPreference(fc),
                slot=>crew.First(s=>s.Boat.Slot==slot).Parts,now);
            rotation=Policy.PlanFleet(boats,anchored,cap,now);
            // Only 2+2 has weekly targets. The launch estimate uses the actual
            // voyage, current equipment and any projected fits on return.
            current=Policy.AfterSharing(boats,rotation);
            next=Policy.AfterSharing(boats,Policy.NextShift(boats,rotation,cap,now));
        }
        bool shifts=current!=null;
        if(!shifts && forecast!=null && forecast.Length==crew.Length){
            if(rewardForecastCache!=forecast){
                var rates=SubmarineMilestones.FleetRewards(forecast);
                int count=forecast.Count(r=>r.FirstRewards.Length!=0);
                int limited=forecast.Count(r=>r.LootWarning.Length>0);
                rewardForecastText=rates.Length==0?"":"Estimated · "+RewardRateText(rates);
                if(limited>0)rewardForecastText+=(rewardForecastText.Length>0?" · ":"")+
                    (limited==1?"1 sub needs":$"{limited} subs need")+" more Surveillance";
                else if(count>0)rewardForecastText+=" · "+count+(count==1?" sub":" subs");
                rewardForecastCache=forecast;
            }
            bool matches=rewardForecastText.Length!=0;
            for(int i=0;matches && i<crew.Length;i++){
                var from=forecast[i].Initial;
                matches=from.Boat==crew[i].Boat && from.Return==crew[i].Row.Return && from.Parts.SequenceEqual(crew[i].Parts);
            }
            if(matches){
                ImGui.TextWrapped(rewardForecastText);
                if(ImGui.IsItemHovered())ImGui.SetTooltip("Projected next builds with immediate relaunch. Only subs with item estimates are counted. Actual drops vary.");
            }
        }
        if(ImGui.BeginTable(shifts?"weekly-dispatch":"saved-dispatch",shifts?5:4,
            ImGuiTableFlags.RowBg|ImGuiTableFlags.SizingStretchProp)){
            ImGui.TableSetupColumn("Submarine",ImGuiTableColumnFlags.WidthStretch,14);
            if(shifts){
                ImGui.TableSetupColumn("This week",ImGuiTableColumnFlags.WidthStretch,7);
                ImGui.TableSetupColumn("Next week",ImGuiTableColumnFlags.WidthStretch,7);
            }else ImGui.TableSetupColumn("Fitted",ImGuiTableColumnFlags.WidthStretch,8);
            ImGui.TableSetupColumn("Next launch",ImGuiTableColumnFlags.WidthStretch,shifts?10:15);
            ImGui.TableSetupColumn(shifts || rankPreview.Custom?"Next refit":"Status",ImGuiTableColumnFlags.WidthStretch,10);
            ImGui.TableHeadersRow();
            for(int i=0;i<crew.Length;i++){
                var sub=crew[i];
                var boat=sub.Boat;
                var row=forecast?[i];
                if(row!=null && (row.Initial.Boat!=boat || row.Initial.Return!=sub.Row.Return ||
                    !row.Initial.Parts.SequenceEqual(sub.Parts)))row=null;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var name=(boat.Slot is <0 or >3?"#? · ":$"#{boat.Slot+1} · ")+sub.Row.Name;
                if(shifts)ImGui.TextWrapped(name);else ImGui.TextUnformatted(name);
                if(ImGui.IsItemHovered()){
                    ImGui.BeginTooltip();
                    ImGui.TextUnformatted($"{sub.Row.Name} · R{boat.Rank} · {Policy.Code(sub.Parts)}");
                    ImGui.TextUnformatted(boat.Experience is {} xp?$"{xp:N0} EXP":"EXP unavailable");
                    ImGui.TextUnformatted("Saved order · "+boat.Mode);
                    if(boat.Mode.StartsWith(CustomPlanPrefix,StringComparison.Ordinal))
                        foreach(var target in CustomTargets(boat.Mode))
                            ImGui.TextUnformatted($"Loot · {SearchItemName(target.Key)} ({Sector(target.Value).Location})");
                    if(AutoFitStatus(sub) is {Length:>0} status)ImGui.TextUnformatted(status);
                    if(row!=null)RankTimingDetails(row,sub,now,boat.Rank,cap);
                    ImGui.EndTooltip();
                }
                ImGui.TableNextColumn();
                if(current!=null && next!=null){
                    ImGui.TextUnformatted(FcTarget(current,boat,forming));
                    if(ImGui.IsItemHovered())ImGui.SetTooltip("Target after this week's refits. Check Next launch for the projected departure.");
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(FcTarget(next,boat,following));
                    if(ImGui.IsItemHovered())ImGui.SetTooltip("Next week's target at today's ranks, after sharing parts.");
                }else{
                    ImGui.TextUnformatted(Policy.Code(sub.Parts));
                    if(ImGui.IsItemHovered())ImGui.SetTooltip(string.Join("\n",sub.Parts.Select(FitPart)));
                }
                ImGui.TableNextColumn();
                if(!Policy.Enabled(boat))ImGui.TextDisabled("Off");
                else if(row?.First is {} trip){
                    string target=current==null?"Saved":FcTarget(current,boat,forming);
                    bool changedJob=target=="Gil" && Policy.Leveling(trip.Label) ||
                        target=="EXP" && Policy.Routes.Any(r=>r.Route==trip.Label);
                    if(changedJob)ImGui.PushStyleColor(ImGuiCol.Text,ImGuiColors.ParsedGold);
                    var launch=trip.Discovery is {} discovery?(trip.Goal==0?$"Level to R{discovery.NeedRank}":
                        $"Unlock · {Sector(discovery.Stop).Location} → {Sector(discovery.Child).Location}"):FcLaunchLabel(trip.Label);
                    if(shifts)ImGui.TextWrapped(launch);else ImGui.TextUnformatted(launch);
                    if(changedJob)ImGui.PopStyleColor();
                    if(ImGui.IsItemHovered()){
                        ImGui.BeginTooltip();
                        if(trip.Discovery is {} unlockGoal){
                            ImGui.TextColored(ImGuiColors.ParsedGold,"Plan unreachable · "+boat.Mode);
                            ImGui.TextUnformatted(SectorHint(row.MissingSectors,row.DiscoverySteps));
                            ImGui.TextUnformatted("Next goal · "+LootPlace(unlockGoal.Child));
                            ImGui.TextUnformatted("Discovery can take several voyages. The saved plan resumes once unlocked.");
                        }
                        ImGui.TextUnformatted($"Expected launch · {trip.Label} · {RankDuration(trip.Seconds)} · {row.FirstXP:N0} EXP");
                        ImGui.TextUnformatted($"Launch build · {Policy.Code(row.FirstParts)} · {DisplayTime.Local(DateTimeOffset.FromUnixTimeSeconds(row.FirstDeparture))}");
                        if(row.LootWarning.Length>0)ImGui.TextColored(ImGuiColors.ParsedGold,row.LootWarning);
                        if(row.FirstWaitFor>=0)ImGui.TextUnformatted($"Wait for #{row.FirstWaitFor+1} to return with shared parts.");
                        if(changedJob)ImGui.TextUnformatted("Different from this week's target. Gil duty follows the eligible builds at departure.");
                        ImGui.TextUnformatted("Depends on returns, refits and unlocked sectors. Dispatch checks live stock.");
                        if(!rankPreview.Verified)ImGui.TextUnformatted(rankPreview.Source);
                        ImGui.EndTooltip();
                    }
                }else if(!shifts){
                    ImGui.TextDisabled(FcLaunchLabel(sub.Effective));
                    if(ImGui.IsItemHovered())ImGui.SetTooltip("Current order · "+sub.Effective+"\n"+
                        (row?.Problem is {Length:>0}?RouteProblem(row):"Launch estimate pending · "+rankPreview.Source));
                }else if(rankPreview.Work is {IsCompleted:false})ImGui.TextDisabled("Checking…");
                else{
                    ImGui.TextDisabled("Check route");
                    if(ImGui.IsItemHovered())ImGui.SetTooltip(row?.Problem is {Length:>0} issue?issue:rankPreview.Source);
                }
                ImGui.TableNextColumn();
                if(current==null || rotation==null || report==null){
                    var readiness=report?.Steps[i];
                    var fit=AutoFitStatus(sub);
                    bool savedPlan=settings==null && boat.Mode.StartsWith(CustomPlanPrefix,StringComparison.Ordinal);
                    bool check=readiness?.Action==true || row?.Problem.Length>0 || sub.Effective==Policy.Best;
                    if(!Policy.Enabled(boat))ImGui.TextDisabled("Off");
                    else if(row?.MissingSectors.Length>0)ImGui.TextColored(ImGuiColors.ParsedGold,row.First?.Discovery!=null?"Unlocking":"Check route");
                    else if(row?.LootWarning.Length>0 && row.Fits.Count==0)ImGui.TextColored(ImGuiColors.ParsedGold,"Low surv.");
                    else if(row is {SavedFit:true}){
                        var refit=row.Fits.FirstOrDefault();
                        string wait=row.FirstWaitFor>=0?$"#{row.FirstWaitFor+1} → ":"";
                        string build=refit!=null?Policy.Code(refit.After):check?"Check":rankPreview.Verified?"Keep":"Check stock";
                        string display=wait+build+(row.Alternative!=null?" *":"");
                        if(refit!=null || row.Alternative!=null)ImGui.TextColored(ImGuiColors.ParsedGold,display);
                        else ImGui.TextDisabled(display);
                    }
                    else if(savedPlan && !config.AutoFitSubmarineUpgrades)ImGui.TextDisabled("Auto-fit off");
                    else if(check)ImGui.TextColored(ImGuiColors.ParsedGold,"Check");
                    else if(savedPlan && WorkshopTarget(fc,boat)==null)
                        ImGui.TextDisabled(rankPreview.Work is {IsCompleted:false}?"Checking…":"Check plan");
                    else if(fit.Length>0)ImGui.TextUnformatted("Fit details");
                    else ImGui.TextDisabled(sub.Rotation is {Active:true} plan?FcTarget(plan,boat,0):"Saved");
                    if(ImGui.IsItemHovered()){
                        ImGui.BeginTooltip();
                        ImGui.TextUnformatted("Saved order · "+boat.Mode);
                        if(row?.First?.Discovery is {} unlockGoal){
                            ImGui.TextUnformatted(SectorHint(row.MissingSectors,row.DiscoverySteps));
                            ImGui.TextUnformatted("Working toward "+LootPlace(unlockGoal.Child)+". The plan resumes once unlocked.");
                        }
                        if(row?.LootWarning.Length>0)ImGui.TextColored(ImGuiColors.ParsedGold,row.LootWarning);
                        if(readiness is {} stepInfo)ImGui.TextUnformatted(stepInfo.Text);
                        if(row is {SavedFit:true}){
                            ImGui.TextUnformatted(rankPreview.Source);
                            if(row.FirstRewards.Length!=0)ImGui.TextUnformatted("Estimated · "+RewardRateText(row.FirstRewards));
                            if(row.SavedTraining)
                                ImGui.TextUnformatted("EXP/day · loose parts remaining after saved loot and gil builds.");
                            if(!rankPreview.Verified)ImGui.TextUnformatted("Incomplete stock or access records. Dispatch checks live inventory.");
                            if(row.FirstWaitFor>=0)ImGui.TextUnformatted($"Wait for #{row.FirstWaitFor+1} · {RankDuration(row.Waiting)}");
                            if(row.Fits.FirstOrDefault() is {} change){
                                ImGui.TextUnformatted(Policy.Code(change.Before)+" → "+Policy.Code(change.After));
                                if(change.Partner>=0)ImGui.TextUnformatted($"Swap with #{change.Partner+1} "+
                                    crew.FirstOrDefault(c=>c.Boat.Slot==change.Partner)?.Row.Name);
                                if(row.Initial.Loot!=null)ImGui.TextUnformatted(change.Selected.Route);
                                else if(row.SavedTraining)ImGui.TextUnformatted(
                                    $"{change.Original.Daily:N0} → {change.Selected.Daily:N0} base EXP/day");
                                ImGui.TextUnformatted(MoveList(change.Moves));
                                if(change.Taken.Length>0)ImGui.TextUnformatted("FC chest · "+string.Join(", ",change.Taken.Select(FitPart)));
                            }else if(row.Reason.Length>0)ImGui.TextUnformatted(row.Reason);
                            if(row.Alternative is {} other){
                                ImGui.Separator();
                                ImGui.TextUnformatted($"* Better after handoff · {Policy.Code(other.Parts)}");
                                ImGui.TextUnformatted(other.Name+" · "+string.Join(", ",other.Needed.Select(FitPart)));
                                ImGui.TextUnformatted(other.Reason);
                                ImGui.TextUnformatted("Separate bags. Check transfer access. These parts are excluded from launch.");
                            }
                        }else{
                            if(fit.Length>0)ImGui.TextUnformatted(fit);
                            if(savedPlan){
                                ImGui.TextUnformatted(rankPreview.Source);
                                if(config.AutoFitSubmarineUpgrades && row?.Initial.Loot==null && WorkshopTarget(fc,boat)==null)
                                    ImGui.TextUnformatted("Check the saved sectors, loot data and workshop record.");
                            }
                        }
                        if(row?.Problem is {Length:>0})ImGui.TextUnformatted(RouteProblem(row));
                        if(sub.Effective==Policy.Best)ImGui.TextUnformatted("Verify gil build and unlocked routes.");
                        ImGui.EndTooltip();
                    }
                    continue;
                }
                var step=report.Steps[i];
                bool needsFit=FcTarget(current,boat,forming)=="Gil" && !boat.Fit;
                var hint=sharing?.Hints.GetValueOrDefault(boat.Slot);
                bool gap=needsFit && sub.Check.Length>0 && row?.Fits.Any(f=>!f.Next)!=true;
                if(row!=null && row.Fits.Count>0)DrawWeeklyRefit(row,gap?sub.Check:"",
                    slot=>crew.FirstOrDefault(c=>c.Boat.Slot==slot)?.Row.Name??"");
                else{
                    string detail=gap?sub.Check:step.Action && (!rotation.Active || !sub.Gear.NeedsParts || boat.Rank<Policy.Start)?
                        step.Text:hint??row?.Reason??"";
                    string label=WeeklyFitStatus(boat,gap,sub.Gear.NeedsParts,detail,rankPreview.Verified,
                        row==null && rankPreview.Work is {IsCompleted:false});
                    ImGui.TextDisabled(label);
                    if(ImGui.IsItemHovered())ImGui.SetTooltip("Fitted · "+Policy.Code(sub.Parts)+"\n"+
                        (detail.Length>0?detail:"No refit projected.")+"\n"+
                        (row?.Reason is {Length:>0} reasonText && reasonText!=detail?reasonText+"\n":"")+rankPreview.Source);
                }
            }
            ImGui.EndTable();
        }
        if(ImGui.CollapsingHeader("Saved voyages")){
            ImGui.TextWrapped(settings==null?"Each submarine follows its saved voyage. Off disables that submarine.":
                "Used when the strategy cannot run. Off disables a submarine.");
            foreach(var sub in crew){
                ImGui.TextUnformatted(sub.Row.Name);
                ImGui.SameLine();
                ImGui.SetNextItemWidth(-1);
                DrawVoyageOrder(fc,sub.Row.Name,compact:true);
                if(AutoFitStatus(sub) is {Length:>0} fit)ImGui.TextWrapped(fit);
            }
        }
    }
}

public sealed partial class Plugin
{
    private readonly HashSet<string> pickedStrategies=new(StringComparer.Ordinal);
    private string bulkPairing="",bulkNotice="",bulkCharacterFilter="";
    private int bulkStrategy,bulkLevel,bulkBest,bulkUnlock,bulkSharing,bulkFarmer,bulkFirstPair,bulkGilPriority;

    private void DrawStrategyPick(string fc)
    {
        bool selected=pickedStrategies.Contains(fc);
        if(ImGui.Checkbox("##pick-fc-"+fc,ref selected))
        {
            if(selected)pickedStrategies.Add(fc);else pickedStrategies.Remove(fc);
            bulkNotice="";
        }
    }

    private void DrawBulkStrategies(FleetView view,StrategyFleet[] fleets,StrategyFleet[] rows,long now)
    {
        if(bulkPairing!=config.PairingKey)
        {
            bulkPairing=config.PairingKey;
            pickedStrategies.Clear();bulkNotice=bulkCharacterFilter="";
        }
        if(pickedStrategies.Count>0)pickedStrategies.IntersectWith(fleets.Select(f=>f.Id));
        void Select(IEnumerable<StrategyFleet> targets)
        {
            pickedStrategies.UnionWith(targets.Select(f=>f.Id));
            bulkNotice="";
        }
        SameLineIfFits(ButtonWidth("Select all"));
        if(ImGui.SmallButton("Select all"))Select(fleets);
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Select every FC, including filtered rows.");
        SameLineIfFits(ButtonWidth("Select shown"));
        if(ImGui.SmallButton("Select shown"))Select(rows);
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Add all visible FCs to your selection. Search again to add more.");
        SameLineIfFits(ButtonWidth("Choose characters…"));
        if(ImGui.SmallButton("Choose characters…"))
        {
            bulkCharacterFilter="";
            ImGui.OpenPopup("Pick strategy characters");
        }
        if(ImGui.BeginPopup("Pick strategy characters"))
        {
            try{DrawStrategyCharacters(view,fleets);}
            finally{ImGui.EndPopup();}
        }
        SameLineIfFits(ButtonWidth("Clear"));
        if(ImGui.SmallButton("Clear##fc-selection")){pickedStrategies.Clear();bulkNotice="";}
        int hidden=pickedStrategies.Count-rows.Count(r=>pickedStrategies.Contains(r.Id));
        string label=$"Bulk actions ({pickedStrategies.Count})";
        SameLineIfFits(ButtonWidth(label));
        ImGui.BeginDisabled(pickedStrategies.Count==0);
        if(ImGui.SmallButton(label+"###edit-fleet-settings"))
        {
            bulkStrategy=bulkLevel=bulkBest=bulkUnlock=bulkSharing=bulkFarmer=bulkFirstPair=bulkGilPriority=0;
            bulkNotice="";
            ImGui.OpenPopup("Bulk FC actions");
        }
        ImGui.EndDisabled();
        if(hidden>0){SameLineIfFits(150);ImGui.TextColored(ImGuiColors.ParsedGold,$"{hidden} selected outside filter");}
        if(bulkNotice.Length>0)ImGui.TextWrapped(bulkNotice);
        ImGui.SetNextWindowSizeConstraints(new(340,0),ImGui.GetIO().DisplaySize*.94f);
        if(ImGui.BeginPopup("Bulk FC actions"))
        {
            try{DrawStrategyEditor(view,fleets,rows,hidden,now);}
            finally{ImGui.EndPopup();}
        }
    }

    private void DrawStrategyCharacters(FleetView view,StrategyFleet[] fleets)
    {
        float width=Math.Min(ImGui.GetFontSize()*41,ImGui.GetIO().DisplaySize.X*.9f);
        ImGui.SetNextItemWidth(width);
        ImGui.InputTextWithHint("##strategy-character","Character, person, account, world or FC…",ref bulkCharacterFilter,96);
        string query=bulkCharacterFilter.Trim();
        var index=fleets.ToDictionary(f=>f.Id);
        var characters=(view.Roster?.People??[]).SelectMany(p=>p.Characters
            .Where(c=>c.FcMember!=false && Policy.HasCompany(c.FcId) && index.ContainsKey(c.FcId!))
            .Select(c=>(Owner:p.Name,Member:c,Fleet:index[c.FcId!])))
            .Where(r=>query=="" || $"{r.Owner} {r.Member.Account} {r.Member.Name} {r.Member.World} {r.Fleet.Company}"
                .Contains(query,StringComparison.OrdinalIgnoreCase))
            .OrderBy(r=>r.Owner).ThenBy(r=>r.Member.Account).ThenBy(r=>r.Member.Name).ToArray();
        if(ImGui.SmallButton($"Select shown ({characters.Length})##members")){
            pickedStrategies.UnionWith(characters.Select(r=>r.Fleet.Id));bulkNotice="";
        }
        ImGui.SameLine();
        if(ImGui.SmallButton("Clear shown")){pickedStrategies.ExceptWith(characters.Select(r=>r.Fleet.Id));bulkNotice="";}
        ImGui.SameLine();
        if(ImGui.SmallButton("Done"))ImGui.CloseCurrentPopup();
        ImGui.TextWrapped($"{pickedStrategies.Count} FCs selected · characters in the same FC share one setting.");
        ImGui.BeginChild("fleet-members",new System.Numerics.Vector2(width,
            Math.Min(ImGui.GetTextLineHeightWithSpacing()*14,ImGui.GetIO().DisplaySize.Y*.58f)),true);
        foreach(var group in characters.GroupBy(r=>(r.Owner,r.Member.Account)))
        {
            ImGui.PushID(group.First().Member.Id);
            if(ImGui.SmallButton("All##account")){pickedStrategies.UnionWith(group.Select(r=>r.Fleet.Id));bulkNotice="";}
            ImGui.SameLine();ImGui.TextUnformatted(group.Key.Owner+" / "+group.Key.Account);
            ImGui.PopID();
            foreach(var row in group)
            {
                ImGui.PushID(row.Member.Id);
                DrawStrategyPick(row.Fleet.Id);
                ImGui.SameLine();
                ImGui.TextUnformatted(row.Member.Name+" · "+row.Member.World+" · "+row.Fleet.Company);
                ImGui.PopID();
            }
        }
        ImGui.EndChild();
    }

    private static string BulkStrategyName(Policy.Choice? choice,string parts,bool gilPriority)
    {
        if(choice is not {} setting)return "Off";
        string job=setting.Weekly?"2+2":"3+1";
        if(setting.Weekly){
            var set=Kits.Decode(parts);
            if(setting.FirstPair!=0)job+=" · Week 1 gil "+SubmarineExchange.Labels(setting.FirstPair);
            job+=!setting.ShareParts?" · sharing off":Kits.Automatic(set)?(gilPriority?" · Auto · gil first":" · Auto · balanced"):set==null?" · original":
                set.Length==0?" · keep leveling sets":" · "+Policy.Code(set);
        }else job+=setting.Registration==0?" · Auto":$" · #{setting.Slot+1}";
        return job+(setting.BestGil?" · BEST":" · OJ")+(setting.OneUnlocker?" · 1 unlocker":"");
    }

    private void DrawStrategyEditor(FleetView view,StrategyFleet[] fleets,StrategyFleet[] shown,int hidden,long now)
    {
        var width=Math.Min(ImGui.GetFontSize()*49,ImGui.GetIO().DisplaySize.X*.89f);
        float column=width*.54f;
        ImGui.TextUnformatted($"Bulk actions · {pickedStrategies.Count} FCs");
        SameLineIfFits(32);
        WorkshopInfoHint("Only matching strategies use these options. Existing weekly dates and saved orders stay in place. Each FC uses its saved voyages until it qualifies.");
        if(ImGui.SmallButton("2+2 + Automatic · Best by job"))
        {
            bulkStrategy=2;bulkBest=bulkUnlock=bulkSharing=bulkLevel=1;bulkFarmer=bulkFirstPair=0;
        }
        ImGui.SameLine();
        if(ImGui.SmallButton("Reset fields"))bulkStrategy=bulkLevel=bulkBest=bulkUnlock=bulkSharing=bulkFarmer=bulkFirstPair=bulkGilPriority=0;
        void Field(string label,ref int value,string options)
        {
            ImGui.SetNextItemWidth(column);
            ImGui.Combo(label,ref value,"Keep current\0"+options);
        }
        Field("Strategy",ref bulkStrategy,"3+1\0"+"2+2 weekly\0Off\0");
        bool weekly=bulkStrategy is 0 or 2;
        bool showPriority=false;
        bool three=bulkStrategy is 0 or 1;
        if(weekly){
            Field("Week 1 gil pair",ref bulkFirstPair,"Highest ranks · EXP breaks ties\0");
            if(ImGui.IsItemHovered())ImGui.SetTooltip("New 2+2 fleets start with the highest ranks.\nChoose Highest ranks to update existing pairs too.");
            Field("2+2 leveling parts",ref bulkLevel,"Automatic · Best by job\0Off · original swaps\0Keep leveling sets\0SSSU · reuse starter\0CSUU · reuse SSSU stern and bridge\0CSUW · balanced\0");
            Field("Share fitted parts",ref bulkSharing,"On · only when needed\0Off\0");
            showPriority=bulkSharing!=2 && bulkLevel is 0 or 1;
            if(showPriority){
                Field("Prioritize gil/day",ref bulkGilPriority,"On · gil first\0Off · balanced\0");
                if(ImGui.IsItemHovered())ImGui.SetTooltip("This client only. Applies to automatic 2+2 fleets with part sharing enabled.");
            }
        }
        if(three)Field("3+1 until #4 is ready",ref bulkFarmer,"Automatic\0Slot 1\0Slot 2\0Slot 3\0");
        if(bulkStrategy!=3){
            Field("Gil route",ref bulkBest,"BEST · gil/day\0OJ\0");
            Field("One unlocker per FC",ref bulkUnlock,"On\0Off\0");
        }
        var edit=new Batch.Edit((Batch.Mode)bulkStrategy,(Batch.Toggle)bulkBest,(Batch.Toggle)bulkUnlock,
            weekly?(Batch.Toggle)bulkSharing:Batch.Toggle.Keep,weekly?(Batch.Set)bulkLevel:Batch.Set.Keep,three?bulkFarmer:0)
            {ReorderWeekly=weekly && bulkFirstPair==1,GilPriority=showPriority?(Batch.Toggle)bulkGilPriority:Batch.Toggle.Keep};
        var crews=RosterSubs(view).ToLookup(x=>x.Row.Fc,x=>x.Boat);
        var preview=fleets.Where(r=>pickedStrategies.Contains(r.Id)).Select(r=>{
            var before=Handoff(r.Id);
            var parts=LevelSetting(r.Id);
            bool busy=fleetRun?.Fc==r.Id || config.PendingVoyageExchanges.ContainsKey(r.Id) || Loans(r.Id).Count!=0;
            bool priority=PrioritizeGil(r.Id);
            var result=Batch.Resolve(before,parts,edit,now,crews[r.Id].ToArray(),busy,priority);
            return (Row:r,Before:BulkStrategyName(before,parts,priority),After:result);
        }).ToArray();
        var changes=preview.Where(x=>x.After.Reason=="").ToArray();
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+width);
        if(weekly && bulkLevel>0 && bulkLevel!=2 && !config.AutoFitSubmarineUpgrades)
            ImGui.TextWrapped("Auto-fit is off. Enable Fit completed upgrades before departure in Options to use loose parts.");
        if(hidden>0){
            ImGui.TextColored(ImGuiColors.ParsedGold,$"{hidden} outside the current filter");
            ImGui.SameLine();
            if(ImGui.SmallButton("Keep shown only")){pickedStrategies.IntersectWith(shown.Select(r=>r.Id));ImGui.PopTextWrapPos();return;}
        }
        ImGui.PopTextWrapPos();
        ImGui.BeginChild("fc-review",new System.Numerics.Vector2(width,
            Math.Min(ImGui.GetTextLineHeightWithSpacing()*12,ImGui.GetIO().DisplaySize.Y*.32f)),true);
        foreach(var x in preview)
        {
            var f=x.Row;
            ImGui.TextUnformatted($"{f.Company} · {f.World} · {f.Master} · {f.Person} / {f.Account}");
            if(x.After.Reason!="")ImGui.TextDisabled(x.Before+" · "+x.After.Reason);
            else ImGui.TextWrapped(x.Before+" → "+BulkStrategyName(x.After.Choice,x.After.Parts,
                x.After.GilPriorityChange??PrioritizeGil(f.Id)));
        }
        ImGui.EndChild();
        ImGui.BeginDisabled(changes.Length==0);
        if(ImGui.Button($"Apply to {changes.Length} FCs###apply-fc"))
        {
            int paired=Batch.Apply(config.VoyageOrders,changes.Select(x=>(x.Row.Id,x.After)));
            int count=changes.Length;
            foreach(var x in changes){
                if(x.After.GilPriorityChange is {} priority)SetGilPriority(x.Row.Id,priority);
                else{
                    config.MissingVoyageSpares.Remove(x.Row.Id);
                    weeklyPartNotes.Remove(x.Row.Id);
                }
                pickedStrategies.Remove(x.Row.Id);
            }
            if(paired>0)VoyageEdited();
            else if(count>0)SaveConfiguration();
            bulkNotice=$"{count} FCs updated · {preview.Length-count} unchanged or skipped. Saved sub voyages kept.";
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if(ImGui.Button("Cancel"))ImGui.CloseCurrentPopup();
        ImGui.SameLine();
        ImGui.TextDisabled($"{preview.Length-changes.Length} unchanged or skipped");
    }
}
