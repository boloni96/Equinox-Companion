using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record FleetTimerRow(string Name,string Company,string World,string Operators,long Return);
    private readonly UiProjectionCache<FleetTimerRow[]> fleetTimerRows=new(0);

    private static FleetTimerRow[] BuildFleetTimers(FleetView view,long now)
    {
        var index=view.Index;
        var members=(view.Roster?.People??[]).SelectMany(p=>p.Characters.Where(c=>c.FcMember!=false)
            .Select(c=>(c.FcId,c.World,Label:$"{c.Name} · {p.Name} / {c.Account}"))).ToLookup(c=>c.FcId);
        var rows=new List<FleetTimerRow>();
        foreach(var fc in index.Direct.Keys.Union(index.CompanyCaches.Keys)){
            if(string.IsNullOrWhiteSpace(fc)||fc=="0")continue;
            index.Direct.TryGetValue(fc,out var direct);
            index.CompanyCaches.TryGetValue(fc,out var cache);
            var recorded=index.RecordedTimers(fc,_=>true,now);
            var company=direct?.FcName??cache?.FcName??fc;
            if(string.IsNullOrWhiteSpace(company)||company=="Free Company")company=cache?.FcName??"FC "+fc;
            var world=members[fc].FirstOrDefault().World??cache?.World??"";
            var operators=string.Join("\n",members[fc].Select(c=>c.Label).Distinct().Order());
            if(direct!=null){
                foreach(var vessel in direct.Submarines){
                    long time=recorded.GetValueOrDefault(vessel.Name,vessel.ReturnTime);
                    rows.Add(new(vessel.Name,company,world,operators,time));
                }
            }
            foreach(var (name,time) in recorded)
                if(direct==null || !direct.Submarines.Any(s=>s.Name==name))
                    rows.Add(new(name,company,world,operators,time));
        }
        return rows.OrderBy(r=>r.Return<=0).ThenBy(r=>r.Return).ThenBy(r=>r.World)
            .ThenBy(r=>r.Company).ThenBy(r=>r.Name).ToArray();
    }

    private void DrawAllFleetTimers(FleetView view,long now)
    {
        var rows=fleetTimerRows.Get(view,now.ToString(),Environment.TickCount64,()=>BuildFleetTimers(view,now));
        if(rows.Length==0){ImGui.TextDisabled("No submarine timers recorded yet.");return;}
        if(!ImGui.BeginTable("all-fleet-timers",3,ImGuiTableFlags.ScrollY|ImGuiTableFlags.RowBg|
            ImGuiTableFlags.Resizable|ImGuiTableFlags.SizingStretchProp))return;
        ImGui.TableSetupScrollFreeze(0,1);
        ImGui.TableSetupColumn("Return",ImGuiTableColumnFlags.WidthStretch,.8f);
        ImGui.TableSetupColumn("Submarine",ImGuiTableColumnFlags.WidthStretch,1f);
        ImGui.TableSetupColumn("FC · World",ImGuiTableColumnFlags.WidthStretch,1.5f);
        ImGui.TableHeadersRow();
        foreach(var row in rows){
            ImGui.TableNextRow();ImGui.TableNextColumn();
            if(row.Return<=0)ImGui.TextDisabled(row.Return==0?"Idle":"Unknown");
            else if(row.Return<=now)ImGui.TextColored(new System.Numerics.Vector4(.4f,.9f,.55f,1),"Returned");
            else{
                long minutes=(row.Return-now+59)/60;
                ImGui.TextUnformatted(minutes>=60?$"{minutes/60}h {minutes%60}m":$"{minutes}m");
            }
            if(row.Return>0 && ImGui.IsItemHovered())ImGui.SetTooltip(DisplayTime.Local(DateTimeOffset.FromUnixTimeSeconds(row.Return)));
            ImGui.TableNextColumn();ImGui.TextUnformatted(row.Name);
            ImGui.TableNextColumn();
            var location=row.World.Length>0?row.Company+" · "+row.World:row.Company;
            ImGui.TextUnformatted(location);
            if(ImGui.IsItemHovered())ImGui.SetTooltip(row.Operators.Length>0?location+"\n"+row.Operators:location);
        }
        ImGui.EndTable();
    }
}
