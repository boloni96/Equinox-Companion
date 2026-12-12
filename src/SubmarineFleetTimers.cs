using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record FleetTimerRow(string Name,int Rank,string Company,string World,string Fc,long Return);
    private readonly UiProjectionCache<FleetTimerRow[]> fleetTimerRows=new(0);

    private static FleetTimerRow[] BuildFleetTimers(FleetView view,long now)
    {
        var index=view.Index;
        var members=(view.Roster?.People??[]).SelectMany(p=>p.Characters.Where(c=>c.FcMember!=false)
            .Select(c=>(c.FcId,c.World))).ToLookup(c=>c.FcId);
        var rows=new List<FleetTimerRow>();
        foreach(var fc in index.Direct.Keys.Union(index.CompanyCaches.Keys)){
            if(string.IsNullOrWhiteSpace(fc)||fc=="0")continue;
            index.Direct.TryGetValue(fc,out var direct);
            index.CompanyCaches.TryGetValue(fc,out var cache);
            var recorded=index.RecordedTimers(fc,_=>true,now);
            var company=direct?.FcName??cache?.FcName??fc;
            if(string.IsNullOrWhiteSpace(company)||company=="Free Company")company=cache?.FcName??"FC "+fc;
            var world=members[fc].FirstOrDefault().World??cache?.World??"";

            int CachedRank(string name) =>
                cache?.Data.Submarines.FirstOrDefault(s=>s.Name==name)?.Rank ?? 0;

            if(direct!=null){
                foreach(var vessel in direct.Submarines){
                    long time=recorded.GetValueOrDefault(vessel.Name,vessel.ReturnTime);
                    var rank=vessel.Rank>0 ? vessel.Rank : CachedRank(vessel.Name);
                    rows.Add(new(vessel.Name,rank,company,world,fc,time));
                }
            }
            foreach(var (name,time) in recorded)
                if(direct==null || !direct.Submarines.Any(s=>s.Name==name))
                    rows.Add(new(name,CachedRank(name),company,world,fc,time));
        }
        return rows.OrderBy(r=>r.Return<=0).ThenBy(r=>r.Return).ThenBy(r=>r.World)
            .ThenBy(r=>r.Company).ThenBy(r=>r.Name).ToArray();
    }

    private FleetView? fleetHoverView;
    private readonly Dictionary<string,(string Location,string Master,string Members)> fleetHoverCards=[];
    private (string Location,string Master,string Members) FleetOwnerCard(FleetView view,FleetTimerRow row)
    {
        if(!ReferenceEquals(view,fleetHoverView)){fleetHoverView=view;fleetHoverCards.Clear();}
        if(!fleetHoverCards.TryGetValue(row.Fc,out var card)){
            var owner=view.Roster is {} roster?SharedHousePresentation.ResolveFleetOwner(roster,row.Fc,row.World,row.Company):null;
            var location=string.Join(" · ",new[]{row.Company,row.World,owner?.Person??"Owner unverified",owner?.Account??"Account unverified"}.Where(v=>!string.IsNullOrWhiteSpace(v)));
            var members=(view.Roster?.People??[]).SelectMany(p=>p.Characters.Where(c=>c.FcMember!=false && c.FcId==row.Fc &&
                c.World==row.World && !string.Equals(c.Name.Trim(),owner?.Name,StringComparison.OrdinalIgnoreCase))
                .Select(c=>(Floater:SharedCharacterGrouping.Group(c)=="Floaters",c.Name,Person:p.Name,c.Account)))
                .Distinct().OrderByDescending(c=>c.Floater).ThenBy(c=>c.Name)
                .Select(c=>$"{(c.Floater?"Floater":"Member")} · {c.Name} · {c.Person} / {c.Account}");
            card=(location,owner==null?"FC master unverified":$"FC master · {owner.Name}"+(owner.Person==null?" · Journal link unverified":""),
                string.Join("\n",members));
            fleetHoverCards[row.Fc]=card;
        }
        return card;
    }
    private void DrawFleetTimerHover(FleetView view,FleetTimerRow row,bool showTime)
    {
        if(!ImGui.IsItemHovered())return;
        var card=FleetOwnerCard(view,row);
        ImGui.BeginTooltip();
        if(GoddessAppearance)ImGui.PushStyleColor(ImGuiCol.Text,EquinoxAppearance.GoddessAccent);
        ImGui.TextUnformatted(card.Master);
        ImGui.TextUnformatted(card.Location);
        if(card.Members.Length>0){ImGui.Separator();ImGui.TextUnformatted(card.Members);}
        if(showTime && row.Return>0){ImGui.Separator();ImGui.TextUnformatted(DisplayTime.Local(DateTimeOffset.FromUnixTimeSeconds(row.Return)));}
        if(GoddessAppearance)ImGui.PopStyleColor();
        ImGui.EndTooltip();
    }

    private void DrawAllFleetTimers(FleetView view,long now)
    {
        var rows=fleetTimerRows.Get(view,now.ToString(),Environment.TickCount64,()=>BuildFleetTimers(view,now));
        if(rows.Length==0){ImGui.TextDisabled("No submarine timers recorded yet.");return;}
        if(!ImGui.BeginTable("all-fleet-timers", 3, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.ScrollY | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollX))return;
        ImGui.TableSetupScrollFreeze(0,1);
        ImGui.TableSetupColumn("Return");
        ImGui.TableSetupColumn("Submarine · Rank");
        ImGui.TableSetupColumn("FC · World · Person · Account");
        ImGui.TableHeadersRow();
        foreach(var row in rows){
            ImGui.TableNextRow();ImGui.TableNextColumn();
            if(row.Return<=0){
                var status=row.Return==0?"Idle":"Unknown";
                if(GoddessAppearance)ImGui.TextColored(EquinoxAppearance.GoddessAccent,status);
                else ImGui.TextDisabled(status);
            }
            else if(row.Return<=now)ImGui.TextColored(new System.Numerics.Vector4(.4f,.9f,.55f,1),"Returned");
            else{
                long minutes=(row.Return-now+59)/60;
                ImGui.TextUnformatted(minutes>=60?$"{minutes/60}h {minutes%60}m":$"{minutes}m");
            }
            DrawFleetTimerHover(view,row,true);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.Rank>0 ? $"{row.Name} · R{row.Rank}" : $"{row.Name} · R?");
            if(ImGui.IsItemHovered()){
                var live=view.Index.Direct.GetValueOrDefault(row.Fc);
                var cache=view.Index.CompanyCaches.GetValueOrDefault(row.Fc);
                DrawVesselBuildHover(live?.Submarines.FirstOrDefault(s=>s.Name==row.Name),
                    cache?.Data.Submarines.FirstOrDefault(s=>s.Name==row.Name),cache?.ImportedAt>live?.At);
            }
            ImGui.TableNextColumn();
            var location=FleetOwnerCard(view,row).Location;
            if(GoddessAppearance)ImGui.TextColored(EquinoxAppearance.GoddessAccent,location);
            else ImGui.TextUnformatted(location);
            DrawFleetTimerHover(view,row,false);
        }
        ImGui.EndTable();
    }
}
