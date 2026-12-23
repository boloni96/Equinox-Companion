using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;
using SearchBuilds=EquinoxCompanion.SubmarineBuildSearch;
using Policy=EquinoxCompanion.SubmarineProgression;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private int gilPartsMode;
    private bool focusGilRoutes;
    private sealed record GilCandidate(SearchBuilds.Build? Build,int[] Limits,string Reason);
    private readonly Dictionary<(uint Rank,string Route,string Build),GilCandidate> gilCandidates=[];

    private GilCandidate GilRouteBuild(SubmarineRank rank,string route,ushort[]? fixedParts)
    {
        var key=(rank.RowId,route,fixedParts==null?"best":string.Join(",",fixedParts));
        if(gilCandidates.TryGetValue(key,out var cached))return cached;
        if(gilCandidates.Count>512)gilCandidates.Clear();
        LoadFleetLoot();
        var points=PopularVoyagePlans["Fight Club · "+route];
        var sectors=fleetLoot!.Where(s=>points.Contains(s.Sector)&&s.Breakpoints.Length==5).ToArray();
        if(sectors.Length!=points.Length)return new(null,[],"Unknown loot thresholds");
        var limits=Enumerable.Range(0,5).Select(i=>sectors.Max(s=>s.Breakpoints[i])).ToArray();
        var need=points.Max(p=>(int)Sector(p).RankReq);
        if(need>rank.RowId)return gilCandidates[key]=new(null,limits,"Requires R"+need);
        if(fixedParts!=null){
            if(fixedParts.Length!=4 || fixedParts.Any(p=>p is 0 or >40))return new(null,limits,"Check equipped parts");
            var parts=fixedParts.Select(id=>DataManager.GetExcelSheet<SubmarinePart>().GetRow(id)).ToArray();
            if(parts.Any(p=>p.Rank>rank.RowId)||parts.Sum(p=>(int)p.Components)>rank.Capacity)
                return gilCandidates[key]=new(null,limits,"Rank / capacity");
            int surv=rank.SurveillanceBonus+parts.Sum(p=>(int)p.Surveillance);
            int retr=rank.RetrievalBonus+parts.Sum(p=>(int)p.Retrieval);
            int fav=rank.FavorBonus+parts.Sum(p=>(int)p.Favor);
            if(!Policy.Fits(surv,retr,fav,limits)){
                var gaps=new List<string>();
                if(surv<limits[1])gaps.Add("Surv +"+(limits[1]-surv));
                if(retr<limits[3])gaps.Add("Retr +"+(limits[3]-retr));
                if(fav<limits[4])gaps.Add("Favor +"+(limits[4]-fav));
                return gilCandidates[key]=new(null,limits,string.Join(" · ",gaps));
            }
        }
        var best=SearchShipBuilds(rank,points,[],false,limits[1],limits[3],limits[4],true,fixedParts).FirstOrDefault();
        return gilCandidates[key]=new(best,limits,best!=null?"":fixedParts==null?"No qualifying build":"Needs more range");
    }

    private void DrawGilRoutes(SubmarineRank rank)
    {
        ImGui.SetNextItemWidth(-1);
        ImGui.Combo("##gil-mode",ref gilPartsMode,"Fastest qualifying build per route\0Selected Ship build\0Equipped parts\0");
        ushort[]? fixedParts=gilPartsMode switch{1=>plannerParts,2=>plannerEquipped,_=>null};
        ImGui.TextWrapped($"R{rank.RowId} · "+(fixedParts==null?"Each route can use different parts":Policy.Code(fixedParts))+
            " · T3 / optimal / favor required");
        var recorded=(config.FleetUnlockedSectors.GetValueOrDefault(plannerFc)??[]).Select(id=>(int)id)
            .Concat(config.SharedRoster?.Voyages?.FirstOrDefault(v=>v.FcId==plannerFc)?.UnlockedSectors??[]).ToHashSet();
        var rows=Policy.Routes.Select(b=>{
            var choice=GilRouteBuild(rank,b.Route,fixedParts);
            var points=PopularVoyagePlans["Fight Club · "+b.Route];
            var known=points.All(id=>recorded.Contains((int)id));
            return (Route:b,Choice:choice,Daily:b.Estimate(choice.Build?.Seconds??0),Points:points,Known:known);
        }).OrderByDescending(r=>r.Daily).ToArray();
        var top=rows[0];
        if(top.Daily>0){
            ImGui.TextWrapped($"Best estimate · {top.Route.Route} · {top.Daily:N0} gil/day · {Policy.Code(top.Choice.Build!.Parts)}"+
                (top.Known?"":" · verify unlocks"));
            var ready=rows.FirstOrDefault(r=>r.Known && r.Daily>0);
            if(!top.Known && ready.Daily>0)ImGui.TextWrapped($"Best confirmed unlocks · {ready.Route.Route} · {ready.Daily:N0} gil/day");
        }
        ImGui.TextWrapped("Gross estimates from the R145 benchmarks, scaled by trip time. Immediate redeploy, before fuel and repairs. Select a route to preview.");
        if(!ImGui.BeginTable("fc-gil",7,ImGuiTableFlags.RowBg|ImGuiTableFlags.ScrollX|ImGuiTableFlags.SizingFixedFit,
            new System.Numerics.Vector2(0,ImGui.GetTextLineHeightWithSpacing()*11)))return;
        foreach(var column in new[]{"Route","Duration","Gil/day","Build / needs","Favor","Kits","FC access"})ImGui.TableSetupColumn(column);
        ImGui.TableSetupScrollFreeze(1,1);ImGui.TableHeadersRow();
        foreach(var r in rows){
            var build=r.Choice.Build;
            ImGui.TableNextRow();ImGui.TableNextColumn();
            if(ImGui.Selectable(r.Route.Route,planPoints.SequenceEqual(r.Points),ImGuiSelectableFlags.SpanAllColumns) && build!=null){
                planName="Fight Club · "+r.Route.Route;
                planPoints=r.Points.ToList();planMap=Sector(planPoints[0]).Map.RowId;
                lootTargets.Clear();
                plannerParts=build.Parts.ToArray();
                plannerIgnoreBreakpoints=plannerBaseParts=plannerIgnoreFavor=false;
                plannerLootTier=plannerRetrievalTier=2;
                shipSort=0;
                keepGilBuild=true;
                focusShip=true;
            }
            var bp=r.Choice.Limits;
            if(ImGui.IsItemHovered() && bp.Length==5)
                ImGui.SetTooltip($"T3 {bp[1]} · Optimal {bp[3]} · Favor {bp[4]} for a chance at a second haul\n"+
                    (build==null?r.Choice.Reason:$"Surv {build.Surveillance} · Retr {build.Retrieval} · Favor {build.Favor} · Range {build.Range}/{build.Needed}\nApprox. {r.Route.PerTrip:N0} gil per trip"));
            ImGui.TableNextColumn();ImGui.TextUnformatted(build==null?"—":$"{build.Seconds/3600}h {build.Seconds/60%60:00}m");
            ImGui.TableNextColumn();ImGui.TextUnformatted(build==null?"—":r.Daily.ToString("N0"));
            ImGui.TableNextColumn();ImGui.TextUnformatted(build==null?r.Choice.Reason:Policy.Code(build.Parts));
            ImGui.TableNextColumn();ImGui.TextUnformatted(build==null?"—":$"{build.Favor}/{bp[4]}");
            ImGui.TableNextColumn();ImGui.TextUnformatted(build?.Repair.ToString()??"—");
            ImGui.TableNextColumn();ImGui.TextUnformatted(r.Known?"Unlocked":"Verify");
        }
        ImGui.EndTable();
    }
}
