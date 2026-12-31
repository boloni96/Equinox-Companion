using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;
using SearchBuilds=EquinoxCompanion.SubmarineBuildSearch;
using Policy=EquinoxCompanion.SubmarineProgression;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private int gilPartsMode=1;
    private bool focusGilRoutes;
    private sealed record GilCandidate(SearchBuilds.Build? Build,int[] Limits,string Reason,int ReachableSeconds=0);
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
                var trip=SearchShipBuilds(rank,points,[],false,-1000,-1000,-1000,true,fixedParts).FirstOrDefault();
                return gilCandidates[key]=trip==null ? new(null,limits,"Needs more range") :
                    new(null,limits,string.Join(" · ",gaps),trip.Seconds);
            }
        }
        var best=SearchShipBuilds(rank,points,[],false,limits[1],limits[3],limits[4],true,fixedParts).FirstOrDefault();
        return gilCandidates[key]=new(best,limits,best!=null?"":fixedParts==null?"No qualifying build":"Needs more range");
    }

    private sealed record GilPlan(Policy.Benchmark Route,GilCandidate Choice,int Daily,uint[] Points,bool Known)
    {
        public string Summary=>Choice.Build is {} b ?
            $"{Route.Route} · {Daily:N0} gil/day · {b.Seconds/3600}h {b.Seconds/60%60:00}m · {Policy.Code(b.Parts)}" :
            Route.Route+" · "+(Choice.ReachableSeconds>0?$"{Choice.ReachableSeconds/3600}h {Choice.ReachableSeconds/60%60:00}m · ":"")+Choice.Reason;
        public string Mode=>"Preset · Fight Club · "+Route.Route;
    }

    private static string BestGilOrder(GilPlan[] plans,Func<GilPlan,bool>? available=null)=>
        Policy.ResolveBest(Policy.Best,plans.Select(p=>(p.Mode,p.Daily,p.Choice.Build?.Seconds??0,available?.Invoke(p)??p.Known)));

    private GilPlan[] RankGilPlans(SubmarineRank rank,string fc,ushort[]? fixedParts)
    {
        var direct=config.SharedRoster?.Voyages?.FirstOrDefault(v=>v.FcId==fc);
        var recorded=(config.FleetUnlockedSectors.GetValueOrDefault(fc)??[]).Select(id=>(int)id)
            .Concat(direct?.UnlockedSectors??[])
            .Concat((direct?.Submarines??[]).SelectMany(s=>s.Route.Select(id=>(int)id))).ToHashSet();
        return Policy.Routes.Select(b=>{
            var choice=GilRouteBuild(rank,b.Route,fixedParts);
            var points=PopularVoyagePlans["Fight Club · "+b.Route];
            var known=points.All(id=>recorded.Contains((int)id));
            return new GilPlan(b,choice,b.Estimate(choice.Build?.Seconds??0),points,known);
        }).OrderByDescending(r=>r.Daily).ThenBy(r=>r.Choice.Build?.Seconds??int.MaxValue).ToArray();
    }

    private void PreviewGilRoute(GilPlan plan)
    {
        planName="Fight Club · "+plan.Route.Route;
        planPoints=plan.Points.ToList();planMap=Sector(planPoints[0]).Map.RowId;
        lootTargets.Clear();
        if(plan.Choice.Build is not {} build)return;
        plannerParts=build.Parts.ToArray();
        plannerIgnoreBreakpoints=plannerBaseParts=plannerIgnoreFavor=false;
        plannerLootTier=plannerRetrievalTier=2;
        shipSort=0;focusShip=true;
        plannerCompareKey="";
    }

    private void DrawRankedGilPresets()
    {
        var rank=DataManager.GetExcelSheet<SubmarineRank>().GetRow((uint)plannerRank);
        ImGui.TextDisabled($"Ship · R{plannerRank} · {Policy.Code(plannerParts)} · estimated gil/day");
        var rows=RankGilPlans(rank,plannerFc,plannerParts);
        var fastest=rows.Where(r=>r.Daily>0).MinBy(r=>r.Choice.Build!.Seconds);
        var known=rows.FirstOrDefault(r=>r.Known && r.Daily>0);
        ImGui.TextDisabled("Selected parts · T3 / optimal / favor");
        if(rows[0].Daily==0)ImGui.TextDisabled("No full-rate estimate. Check the requirements below.");
        foreach(var row in rows){
            var tag=row.Daily==0?"":row==rows[0]?"Best gil/day · ":row==known?"Best unlocked · ":row==fastest?"Fastest · ":"";
            var text=tag+row.Summary+(row.Daily>0 && !row.Known && plannerVessel.Length>0?" · verify unlocks":"");
            if(ImGui.Selectable(text+"##ranked-"+row.Route.Route,planPoints.SequenceEqual(row.Points))){
                // Change the draft route only. Ship keeps its rank, components and filters.
                planName="Fight Club · "+row.Route.Route;
                planPoints=row.Points.ToList();planMap=Sector(planPoints[0]).Map.RowId;
                lootTargets.Clear();
            }
            HoverVoyageLoot(row.Points);
        }
        ImGui.Separator();
    }

    private void DrawGilRoutes(SubmarineRank rank)
    {
        ImGui.SetNextItemWidth(-1);
        ImGui.Combo("##gil-mode",ref gilPartsMode,"Fastest qualifying build per route\0Selected Ship build\0Equipped parts\0");
        ushort[]? fixedParts=gilPartsMode switch{1=>plannerParts,2=>plannerEquipped,_=>null};
        ImGui.TextWrapped($"R{rank.RowId} · "+(fixedParts==null?"Fastest build per route":Policy.Code(fixedParts))+
            " · T3 / optimal / favor required");
        var rows=RankGilPlans(rank,plannerFc,fixedParts);
        var top=rows[0];
        if(top.Daily>0){
            ImGui.TextWrapped($"Best estimate · {top.Route.Route} · {top.Daily:N0} gil/day · {Policy.Code(top.Choice.Build!.Parts)}"+
                (top.Known?"":" · verify unlocks"));
            var ready=rows.FirstOrDefault(r=>r.Known && r.Daily>0);
            if(!top.Known && ready!=null)ImGui.TextWrapped($"Best confirmed unlocks · {ready.Route.Route} · {ready.Daily:N0} gil/day");
        }
        else ImGui.TextWrapped("No full-rate route. Times are shown where reachable. Check the missing stats below.");
        ImGui.TextWrapped("Gross gil/day · before fuel and repairs");
        SameLineIfFits(32);
        WorkshopInfoHint("Estimates scale R145 benchmarks by trip time and assume immediate redeployment. Select a route to preview it.");
        if(!ImGui.BeginTable("fc-gil",7,ImGuiTableFlags.RowBg|ImGuiTableFlags.ScrollX|ImGuiTableFlags.SizingFixedFit,
            new System.Numerics.Vector2(0,ImGui.GetTextLineHeightWithSpacing()*11)))return;
        foreach(var column in new[]{"Route","Duration","Gil/day","Build / needs","Favor","Kits","FC access"})ImGui.TableSetupColumn(column);
        ImGui.TableSetupScrollFreeze(1,1);ImGui.TableHeadersRow();
        foreach(var r in rows){
            var build=r.Choice.Build;
            ImGui.TableNextRow();ImGui.TableNextColumn();
            if(ImGui.Selectable(r.Route.Route,planPoints.SequenceEqual(r.Points),ImGuiSelectableFlags.SpanAllColumns) && build!=null){
                PreviewGilRoute(r);
            }
            var bp=r.Choice.Limits;
            if(ImGui.IsItemHovered() && bp.Length==5)
                ImGui.SetTooltip($"T3 {bp[1]} · Optimal {bp[3]} · Favor {bp[4]} for a chance at a second haul\n"+
                    (build==null?r.Choice.Reason:$"Surv {build.Surveillance} · Retr {build.Retrieval} · Favor {build.Favor} · Range {build.Range}/{build.Needed}\nApprox. {r.Route.PerTrip:N0} gil per trip"));
            var seconds=build?.Seconds??r.Choice.ReachableSeconds;
            ImGui.TableNextColumn();ImGui.TextUnformatted(seconds==0?"—":$"{seconds/3600}h {seconds/60%60:00}m");
            ImGui.TableNextColumn();ImGui.TextUnformatted(build==null?"—":r.Daily.ToString("N0"));
            ImGui.TableNextColumn();ImGui.TextUnformatted(build==null?r.Choice.Reason:Policy.Code(build.Parts));
            ImGui.TableNextColumn();ImGui.TextUnformatted(build==null?"—":$"{build.Favor}/{bp[4]}");
            ImGui.TableNextColumn();ImGui.TextUnformatted(build?.Repair.ToString()??"—");
            ImGui.TableNextColumn();ImGui.TextUnformatted(r.Known?"Unlocked":"Verify");
        }
        ImGui.EndTable();
    }
}
