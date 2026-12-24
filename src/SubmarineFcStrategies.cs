using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Policy=EquinoxCompanion.SubmarineProgression;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record StrategyFleet(string Id,string Company,string World,string Master,string Person,
        string Account,string Search,int Subs,int LevelOrders);
    private readonly UiProjectionCache<StrategyFleet[]> strategyFleetCache=new(0);
    private string strategyQuery="";

    private StrategyFleet[] StrategyFleets(FleetView view)
    {
        return strategyFleetCache.Get(view,rosterRevision.ToString(),Environment.TickCount64,()=>{
            var members=(view.Roster?.People??[]).SelectMany(p=>p.Characters.Where(c=>c.FcMember!=false))
                .ToLookup(c=>c.FcId);
            var crews=RosterSubs(view).ToLookup(s=>s.Row.Fc);
            var index=view.Index;
            var rows=new List<StrategyFleet>();
            foreach(var id in Policy.Companies(index.Direct.Keys,index.CompanyCaches.Keys)){
                var fleet=crews[id];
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
                rows.Add(new(id,company,world,master,person,account,search,fleet.Count(),fleet.Count(s=>Policy.Leveling(s.Boat.Mode))));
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
        var query=strategyQuery.Trim();
        var rows=query.Length==0?fleets:fleets.Where(r=>r.Search.Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();
        ImGui.TextWrapped($"{rows.Length}/{fleets.Length} FCs · Only Level up and Level up + unlock join a rotation. BEST and manual orders stay fixed.");
        if(rows.Length==0)return;
        if(!ImGui.BeginTable("fc-strategies",9,ImGuiTableFlags.RowBg|ImGuiTableFlags.ScrollY|
            ImGuiTableFlags.ScrollX|ImGuiTableFlags.SizingFixedFit|ImGuiTableFlags.Resizable))return;
        ImGui.TableSetupColumn("Free Company");
        ImGui.TableSetupColumn("Strategy",ImGuiTableColumnFlags.WidthFixed,
            ImGui.GetFontSize()*8.5f+ImGui.GetStyle().ItemSpacing.X+ButtonWidth("Details"));
        foreach(var name in new[]{"FC master","World","Subs","Level orders","Person","Account","Next swap"})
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
            ImGui.TableNextColumn();ImGui.TextUnformatted(row.Master=="?"?"Unverified":row.Master);
            ImGui.TableNextColumn();ImGui.TextUnformatted(row.World);
            ImGui.TableNextColumn();ImGui.TextUnformatted(row.Subs.ToString());
            ImGui.TableNextColumn();
            if(current!=null && row.LevelOrders==0)ImGui.TextColored(ImGuiColors.ParsedGold,"None");
            else ImGui.TextUnformatted(row.LevelOrders.ToString());
            if(ImGui.IsItemHovered())ImGui.SetTooltip("Only saved leveling orders participate. See Details for the next voyage of each sub.");
            ImGui.TableNextColumn();ImGui.TextUnformatted(row.Person);
            ImGui.TableNextColumn();ImGui.TextUnformatted(row.Account);
            ImGui.TableNextColumn();ImGui.TextUnformatted(current is {Weekly:true} weekly?StrategySwap(weekly,now):"—");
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
        if(ImGui.IsItemHovered())ImGui.SetTooltip($"{company} · {world}\nShared by the entire FC. Eligible R{Policy.Start}+ leveling orders can farm gil.\n3+1 gives slot 4 priority. 2+2 rotates weekly. Off uses each saved voyage.");
        ImGui.SameLine();
        if(ImGui.SmallButton("Details"))ImGui.OpenPopup("strategy-details");
        ImGui.SetNextWindowSize(new System.Numerics.Vector2(ImGui.GetFontSize()*31,0),ImGuiCond.Always);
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
                ImGui.TextWrapped($"2+2 · Week {settings.WeekIndex(now)+1} · Next swap {StrategySwap(settings,now)}");
                ImGui.TextWrapped("Pairs #2 + #4 and #1 + #3 alternate on return. Fixed gil orders count toward two. Eligible capped subs keep farming.");
            }else{
                ImGui.TextWrapped($"3+1 · Slot 4 takes over when ready at R{Policy.Start}+. A fixed OJ or BEST already fills the gil job.");
                var eligible=Crew().Where(s=>s.Boat.Slot is >=0 and <3 && s.Boat.Registration!=0 &&
                    s.Boat.Fit && Policy.Leveling(s.Boat.Mode)).ToArray();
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
            if(ImGui.IsItemHovered())ImGui.SetTooltip("The highest-ranked leveling sub outside the gil jobs handles unlocks. Others focus on XP.");
            settings=settings with{BestGil=best,OneUnlocker=one};
            if(settings!=current)SetHandoff(fc,settings);
        }else ImGui.TextWrapped("Strategy off · Each submarine follows its saved voyage.");
        ImGui.Separator();
        var crew=Crew();
        if(crew.Length==0){ImGui.TextDisabled("No submarines recorded yet.");return;}
        if(current!=null && crew.Any(s=>!Policy.Leveling(s.Boat.Mode)))
            ImGui.TextWrapped("Fixed orders stay as saved. Choose Level up or Level up + unlock on a sub to include it.");
        if(ImGui.BeginTable("company-preview",3,ImGuiTableFlags.RowBg|ImGuiTableFlags.SizingStretchProp)){
            ImGui.TableSetupColumn("Submarine");
            ImGui.TableSetupColumn("Saved");
            ImGui.TableSetupColumn("Next dispatch");
            ImGui.TableHeadersRow();
            foreach(var sub in crew){
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextWrapped((sub.Boat.Slot<0?"":$"#{sub.Boat.Slot+1} · ")+sub.Row.Name);
                if(ImGui.IsItemHovered())ImGui.SetTooltip($"R{sub.Row.Rank} · {Policy.Code(sub.Parts)}\n{sub.Advice}");
                ImGui.TableNextColumn();ImGui.TextWrapped(sub.Boat.Mode.Replace("Preset · Fight Club · ",""));
                ImGui.TableNextColumn();ImGui.TextWrapped(sub.Effective==Policy.Best?"BEST · verify":sub.Effective.Replace("Preset · Fight Club · ",""));
            }
            ImGui.EndTable();
        }
    }
}
