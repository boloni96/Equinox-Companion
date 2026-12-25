using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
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
            current=Policy.SelectStrategy(current,strategy,now);
            SetHandoff(fc,current);
        }
        if(ImGui.IsItemHovered())ImGui.SetTooltip($"{company} · {world}\n3+1 needs one gil-ready sub and prefers slot 4.\n2+2 needs four enabled subs. One gil build can rotate with an R{Policy.Start}+ partner when sharing is on.\nSaved voyages resume if the strategy is off or cannot run.");
        ImGui.SameLine();
        if(ImGui.SmallButton("Details"))ImGui.OpenPopup("strategy-details");
        ImGui.SetNextWindowSize(new System.Numerics.Vector2(Math.Min(ImGui.GetFontSize()*57,ImGui.GetIO().DisplaySize.X*.96f),0),ImGuiCond.Always);
        if(ImGui.BeginPopup("strategy-details")){
            ImGui.TextWrapped(company+" · "+world);
            DrawFcStrategyDetails(view,fc,current,now);
            ImGui.EndPopup();
        }
        ImGui.PopID();
    }

    private void DrawFcStrategyDetails(FleetView view,string fc,Policy.Choice? current,long now)
    {
        RosterSub[] Crew()=>RosterSubs(view).Where(s=>s.Row.Fc==fc).OrderBy(s=>s.Boat.Slot).ToArray();
        if(current is {} settings){
            if(settings.Weekly){
                var next=Crew().FirstOrDefault()?.Rotation?.Swaps==true?" · Next shift "+StrategySwap(settings,now):"";
                ImGui.TextWrapped($"2+2 · Week {settings.WeekIndex(now)+1}{next}");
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
        }else ImGui.TextWrapped("Strategy off · Each submarine follows its saved voyage.");
        ImGui.Separator();
        var crew=Crew();
        DrawSpareStatus(fc);
        if(crew.Length==0){ImGui.TextWrapped("No subs recorded. Open the FC workshop voyage panel to refresh this fleet.");return;}
        if(current is {Weekly:true,ShareParts:true})DrawLevelKits(fc,crew);
        var report=current is {} choice?StrategyReadiness(choice,crew):null;
        var sharing=WeeklyPreview(view,crew,now);
        if(report!=null){
            if(report.Attention)ImGui.TextColored(ImGuiColors.ParsedGold,report.Status);
            else ImGui.TextUnformatted(report.Status);
            if(report.Detail.Length>0 && !(sharing!=null && SubmarineLevelKits.Automatic(LevelPreference(fc))))ImGui.TextWrapped(report.Detail);
            if(sharing!=null)ImGui.TextWrapped(sharing.Schedule);
            if(weeklyPartNotes.TryGetValue(fc,out var note) && current is {Weekly:true,ShareParts:true})
                ImGui.TextWrapped(note);
        }
        bool weeklyView=current is {Weekly:true};
        if(weeklyView)ImGui.TextDisabled("Next week uses current ranks and unlocks. Jobs change on return.");
        if(ImGui.BeginTable("company-readiness",weeklyView?5:report==null?3:4,ImGuiTableFlags.RowBg|ImGuiTableFlags.SizingStretchProp)){
            ImGui.TableSetupColumn("Submarine",ImGuiTableColumnFlags.WidthStretch,11);
            ImGui.TableSetupColumn("Saved voyage",ImGuiTableColumnFlags.WidthStretch,11);
            ImGui.TableSetupColumn("Next dispatch",ImGuiTableColumnFlags.WidthStretch,9);
            if(weeklyView)ImGui.TableSetupColumn("Next week",ImGuiTableColumnFlags.WidthStretch,10);
            if(report!=null)ImGui.TableSetupColumn("Status / what to do",ImGuiTableColumnFlags.WidthStretch,16);
            ImGui.TableHeadersRow();
            for(int i=0;i<crew.Length;i++){
                var sub=crew[i];
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextWrapped((sub.Boat.Slot is <0 or >3?"#? · ":$"#{sub.Boat.Slot+1} · ")+sub.Row.Name);
                ImGui.TextDisabled((sub.Row.Rank>0?$"R{sub.Row.Rank}":"R?")+" · "+Policy.Code(sub.Parts));
                if(AutoFitStatus(sub) is {Length:>0} fit)ImGui.TextWrapped(fit);
                ImGui.TableNextColumn();
                ImGui.SetNextItemWidth(-1);
                DrawVoyageOrder(fc,sub.Row.Name,compact:true);
                ImGui.TableNextColumn();ImGui.TextWrapped(sub.Effective==Policy.Best?"BEST · verify":sub.Effective.Replace("Preset · Fight Club · ",""));
                if(weeklyView){
                    ImGui.TableNextColumn();
                    string Label(string mode)=>mode==Policy.Best?"BEST":mode.Replace("Preset · Fight Club · ","");
                    if(sub.AfterExchange!=""){
                        ImGui.TextWrapped(Label(sub.AfterExchange)+" · after swap");
                        ImGui.TextWrapped("Until then · "+Label(sub.NextWeek));
                    }else{
                        bool changed=sub.Effective!=sub.NextWeek;
                        if(changed)ImGui.PushStyleColor(ImGuiCol.Text,ImGuiColors.ParsedGold);
                        ImGui.TextWrapped(sub.NextWeek==Policy.Best?"BEST · verify":Label(sub.NextWeek));
                        if(changed)ImGui.PopStyleColor();
                    }
                }
                if(report!=null){
                    var step=report.Steps[i];
                    ImGui.TableNextColumn();
                    if(step.Action)ImGui.PushStyleColor(ImGuiCol.Text,ImGuiColors.ParsedGold);
                    string? share=sharing?.Hints.GetValueOrDefault(sub.Boat.Slot);
                    var level=LevelPreference(fc)!=null && SubmarineLevelKits.Training(sub.Rotation,sub.Boat,CurrentSubCap());
                    bool byJob=sharing!=null && sub.Rotation?.Work?.InPair(sub.Boat.Slot)==true && SubmarineLevelKits.Automatic(LevelPreference(fc));
                    bool unlock=sub.Effective=="Level up + unlock";
                    string duty=unlock?"Leveling + unlock":"Leveling";
                    ImGui.TextWrapped(share!=null?share:byJob?(level?duty+" · EXP/day":"Auto · gil/day"):
                        level?duty+(SubmarineLevelKits.Automatic(LevelPreference(fc))?" · EXP/day":" · normal parts"):
                        unlock && sub.Rotation?.Active==true?duty+" · "+step.Text:step.Text);
                    if(step.Action)ImGui.PopStyleColor();
                }
            }
            ImGui.EndTable();
        }
        var upgrades=crew.Where(s=>s.NeedsUpgrade).ToArray();
        if(report!=null && upgrades.Length>0){
            if(ImGui.SmallButton($"Review upgrades in FC workshop ({upgrades.Length})")){
                ImGui.CloseCurrentPopup();
                OpenGilKitReview(upgrades);
            }
            if(ImGui.IsItemHovered())ImGui.SetTooltip("Review suggested parts for this FC. Nothing is queued or equipped.");
        }
    }
}
