using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private bool plannerFocus, plannerIgnoreUnlocks, plannerMustVisit;
    private string plannerFc = "", plannerVessel = "", plannerQuery = "";
    private int plannerMaxRank;
    private int plannerRank = 1, plannerTarget = 2, plannerHours, plannerFuel, plannerObservedRank;
    private long? plannerExperience;
    private ushort[] plannerParts = [3,4,1,2], plannerEquipped = [];
    private Task<uint[]>? plannerSearch;
    private static readonly string[] PlannerSlots = ["Hull", "Stern", "Bow", "Bridge"];
    private static readonly string[] PlannerClasses = ["Shark","Unkiu","Whale","Coelacanth","Syldra","Modified Shark","Modified Unkiu","Modified Whale","Modified Coelacanth","Modified Syldra"];

    private void OpenVoyagePlanner(string fc, string name, int rank, ushort[]? observed, CachedSubmarine? cached, byte[]? route)
    {
        plannerFc = fc;
        plannerVessel = name;
        plannerRank = plannerObservedRank = Math.Max(1,rank);
        plannerTarget = plannerRank + 1;
        plannerExperience = cached?.Rank == rank ? cached.CurrentExp : null;
        plannerEquipped = observed is {Length:4} && observed.All(x => x > 0) ? observed.ToArray() :
            cached?.PartItems.Select(id => (ushort)(id > 0 ? DataManager.GetExcelSheet<Item>().GetRowOrDefault((uint)id)?.AdditionalData.RowId ?? 0 : 0)).ToArray() ?? [];
        plannerParts = plannerEquipped is {Length:4} && plannerEquipped.All(x => x > 0 && x <= 40) ? plannerEquipped.ToArray() : [3,4,1,2];
        var mode = Order(fc,name);
        var chosen = ResolveVoyagePlan(mode);
        var recorded = route?.Select(x => (uint)x) ?? cached?.Route.Select(x => (uint)x) ?? [];
        planPoints = (chosen.Length > 0 ? chosen.AsEnumerable() : recorded)
            .Where(x => x is > 0 and <= 255 && DataManager.GetExcelSheet<SubmarineExploration>().TryGetRow(x,out var row) && !row.StartingPoint)
            .Distinct().Take(5).ToList();
        if (planPoints.Count > 0) planMap = Sector(planPoints[0]).Map.RowId;
        planName = mode.StartsWith("Plan · ") ? mode[7..] : "";
        RestoreLootTargets(planName);
        lootFocus=false;
        plannerFocus = true;
        OpenSubmarines();
    }

    private void DrawPlannerVesselPicker()
    {
        if (!ImGui.BeginCombo("Submarine",plannerVessel.Length == 0 ? "Custom build" : plannerVessel)) return;
        if (ImGui.Selectable("Custom build",plannerVessel.Length == 0) && plannerVessel.Length > 0)
        {
            plannerFc = plannerVessel = "";
            plannerObservedRank = 0;
            plannerExperience = null;
            plannerEquipped = [];
        }
        var view = GetFleetView();
        if (view == null) ImGui.TextDisabled("Loading fleets…");
        else
        {
            var index = view.Index;
            foreach (var fc in index.Direct.Keys.Union(index.CompanyCaches.Keys).Order())
            {
                var direct = index.Direct.GetValueOrDefault(fc);
                var cache = index.CompanyCaches.GetValueOrDefault(fc);
                var observed = direct?.Submarines ?? [];
                var cached = cache?.Data.Submarines ?? [];
                var names = observed.Select(x=>x.Name).Union(cached.Select(x=>x.Name)).Where(x=>x.Length>0).Order();
                foreach (var name in names)
                {
                    var live = observed.FirstOrDefault(x=>x.Name==name);
                    var saved = cached.FirstOrDefault(x=>x.Name==name);
                    var rank = live?.Rank ?? saved?.Rank ?? 1;
                    var company = direct?.FcName ?? cache?.FcName ?? fc;
                    if (ImGui.Selectable($"{name} · R{rank} · {company}##{fc}/{name}",plannerFc==fc && plannerVessel==name))
                        OpenVoyagePlanner(fc,name,rank,live?.Parts,saved,live?.Route);
                }
            }
        }
        ImGui.EndCombo();
    }

    private void DrawPlannerParts()
    {
        if (!ImGui.BeginTable("planner-parts",5,ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV)) return;
        ImGui.TableSetupColumn("Class");
        foreach (var slot in PlannerSlots) ImGui.TableSetupColumn(slot);
        ImGui.TableHeadersRow();
        for (int type=0; type<PlannerClasses.Length; type++)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(PlannerClasses[type]);
            for (int slot=0; slot<4; slot++)
            {
                ImGui.TableNextColumn();
                var id = (ushort)(4*type+(slot+2)%4+1);
                if (ImGui.RadioButton("##part"+id,plannerParts[slot]==id)) plannerParts[slot]=id;
            }
        }
        ImGui.EndTable();
        if (plannerEquipped.Length==4 && plannerEquipped.All(id=>id is >0 and <=40) && ImGui.SmallButton("Restore equipped build"))
        {
            plannerParts=plannerEquipped.ToArray();
            plannerRank=Math.Clamp(plannerObservedRank,1,plannerMaxRank);
        }
    }

    private void DrawPlannerRoute()
    {
        if (ImGui.BeginCombo("Sea",DataManager.GetExcelSheet<SubmarineMap>().GetRow(planMap).Name.ToString()))
        {
            foreach (var sea in DataManager.GetExcelSheet<SubmarineMap>().Where(x=>x.RowId!=0 && x.Name.ToString().Length>0))
                if (ImGui.Selectable(sea.Name.ToString(),planMap==sea.RowId) && planMap!=sea.RowId)
                {
                    planMap=sea.RowId;
                    planPoints.Clear();
                }
            ImGui.EndCombo();
        }
        DrawSubmarineRoute(planPoints.Select(x=>(int)x),$"Selected sectors · {planPoints.Count}/5");
        var unlocks=config.FleetUnlockedSectors.GetValueOrDefault(plannerFc);
        if (ImGui.BeginTable("planner-sectors",3,ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV))
        {
            ImGui.TableSetupColumn("Sector",ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Rank",ImGuiTableColumnFlags.WidthFixed,44);
            ImGui.TableSetupColumn("FC unlock",ImGuiTableColumnFlags.WidthFixed,80);
            ImGui.TableHeadersRow();
            foreach (var row in DataManager.GetExcelSheet<SubmarineExploration>())
            {
                if (row.StartingPoint || row.RowId is 0 or >255 || row.Map.RowId!=planMap || row.Destination.ToString().Length==0) continue;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var selected=planPoints.Contains(row.RowId);
                ImGui.BeginDisabled(!selected && planPoints.Count>=5);
                if (ImGui.Checkbox($"{row.Location} · {row.Destination}##{row.RowId}",ref selected))
                {
                    if (selected) planPoints.Add(row.RowId);
                    else planPoints.Remove(row.RowId);
                }
                ImGui.EndDisabled();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.RankReq.ToString());
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(unlocks is not {Length:>0} ? "Unknown" : unlocks.Contains((byte)row.RowId) ? "Unlocked" : "Locked");
            }
            ImGui.EndTable();
        }
    }

    private void DrawPlannerPlanControls()
    {
        ImGui.SetNextItemWidth(Math.Max(110,ImGui.GetContentRegionAvail().X*0.52f));
        ImGui.InputTextWithHint("##planner-name","Plan name",ref planName,60);
        ImGui.SameLine();
        if (ImGui.SmallButton("Load…")) ImGui.OpenPopup("planner-load");
        if (ImGui.BeginPopup("planner-load"))
        {
            void Choices(IEnumerable<KeyValuePair<string,uint[]>> choices,bool paired)
            {
                foreach (var (name,points) in choices.OrderBy(x=>x.Key))
                {
                    if (points.Length==0) continue;
                    bool picked=ImGui.Selectable(name);
                    HoverVoyageLoot(points);
                    if (picked)
                    {
                        planName=name;
                        planPoints=points.ToList();
                        planMap=Sector(points[0]).Map.RowId;
                        RestoreLootTargets(paired ? name : "");
                    }
                }
            }
            if (ImGui.BeginMenu("Paired plans")) { Choices(config.VoyagePlans,true); ImGui.EndMenu(); }
            if (ImGui.BeginMenu("Presets")) { Choices(PopularVoyagePlans,false); ImGui.EndMenu(); }
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        if (ImGui.SmallButton("Clear draft"))
        {
            planName="";
            planPoints.Clear();
            lootTargets.Clear();
        }
        ImGui.BeginDisabled(planName.Trim().Length==0 || planPoints.Count==0);
        bool save=ImGui.SmallButton("Save plan");
        bool assign=false;
        if (plannerVessel.Length>0)
        {
            ImGui.SameLine();
            var route=planPoints.Count==0 ? null : OrderedDraft();
            bool impossible=route!=null && route.Minimum>route.Ceiling;
            ImGui.BeginDisabled(impossible);
            assign=ImGui.SmallButton("Save and assign to "+plannerVessel);
            ImGui.EndDisabled();
            if(impossible && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("This route exceeds every current build. Save the draft or remove a stop.");

        }
        if (save || assign)
        {
            SaveOrderedVoyage(assign);
        }
        ImGui.EndDisabled();
    }

    private float plannerFooterHeight;
    private void DrawVoyagePlanner()
    {
        var ranks = DataManager.GetExcelSheet<SubmarineRank>();
        if (plannerMaxRank == 0) plannerMaxRank = (int)ranks.Last(r => r.Capacity > 0).RowId;
        var maxRank = plannerMaxRank;
        bool wide=ImGui.GetContentRegionAvail().X>ImGui.GetFontSize()*26;
        if(wide) ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X*0.39f);
        DrawPlannerVesselPicker();
        if(wide) { ImGui.SameLine(); ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X*0.52f); }
        if (ImGui.SliderInt("Rank",ref plannerRank,1,maxRank)) plannerTarget = Math.Max(plannerRank,plannerTarget);
        var rank = ranks.GetRow((uint)plannerRank);
        var parts = plannerParts.Select(id => DataManager.GetExcelSheet<SubmarinePart>().GetRow(id)).ToArray();
        var stats = FleetStats((uint)plannerRank,plannerParts);
        var capacity = parts.Sum(p => (int)p.Components);
        var valid = capacity <= rank.Capacity && parts.All(p => p.Rank <= plannerRank);
        if (!valid) ImGui.TextWrapped("This build exceeds the rank or component capacity. Choose compatible parts under Build.");
        var footerSpace=Math.Min(ImGui.GetContentRegionAvail().Y*0.45f,
            plannerFooterHeight>0 ? plannerFooterHeight : ImGui.GetFrameHeightWithSpacing()*6);
        if (ImGui.BeginTabBar("voyage-planning"))
        {
        if (BeginFleetTab("Build",footerSpace))
        {
            if (plannerVessel.Length > 0)
                ImGui.TextWrapped(plannerEquipped is {Length:4} && plannerEquipped.All(x=>x is > 0 and <=40)
                    ? "Equipped · " + string.Join(" / ", plannerEquipped.Select(x=>PlannerClasses[(x-1)/4]))
                    : "Equipped parts unavailable. Choose a hypothetical build below.");
            DrawPlannerParts();
            EndFleetTab();
        }
        if (BeginFleetTab("Route",footerSpace))
        {
            if(ImGui.SmallButton("Choose loot…")) OpenFleetLoot();
            DrawPlannerRoute();
            EndFleetTab();
        }
        if (BeginFleetTab("Best EXP",footerSpace))
        {
            DrawPlannerSearch(valid,stats.Speed,stats.Range);
            EndFleetTab();
        }
        if (BeginFleetTab("Ship",footerSpace))
        {
            DrawPlannerBuildComparison(rank);
            EndFleetTab();
        }
        if (BeginFleetTab("Leveling",footerSpace))
        {
            plannerTarget = Math.Clamp(plannerTarget,plannerRank,maxRank);
            ImGui.SliderInt("Target rank",ref plannerTarget,plannerRank,maxRank);
            if (plannerTarget == plannerRank) ImGui.TextUnformatted("Target rank reached.");
            else if (planPoints.Count > 0 && valid && planPoints.All(x=>Sector(x).RankReq<=plannerRank) && PlannerRouteOrder(stats.Speed,stats.Range).Length>0)
            {
                long needed = 0;
                for (var r = plannerRank; r < plannerTarget; r++) needed += ranks.GetRow((uint)r).ExpToNext;
                var exp = plannerRank == plannerObservedRank ? plannerExperience : null;
                needed = Math.Max(0, needed - (exp ?? 0));
                var reward = planPoints.Sum(id => (long)Sector(id).ExpReward);
                if (reward > 0)
                {
                    long launches = (needed+reward-1)/reward;
                    long tanks = launches * planPoints.Sum(id => (int)Sector(id).CeruleumTankReq);
                    ImGui.TextWrapped($"{launches:N0} launches repeating this route · {needed:N0} base XP needed · {tanks:N0} C.T total.");
                }
                ImGui.TextWrapped(exp.HasValue ? $"Uses {exp:N0} recorded XP in this rank." : "Assumes zero XP in the starting rank.");
            }
            else ImGui.TextWrapped("Choose a reachable route and compatible parts for a leveling estimate.");
            EndFleetTab();
        }
        if (BeginFleetTab("Info",footerSpace))
        {
            ImGui.TextWrapped("Stat colors use the highest breakpoint among selected sectors. White means unknown. Red is below minimum. Pink meets T2 or Normal. Green hits the final target exactly. Gold exceeds it. Parentheses show the target.");
            ImGui.TextWrapped("Best EXP compares routes of up to five sectors on the selected map using base XP divided by travel and survey time. Bonus XP and bonus loot are variable.");
            ImGui.TextWrapped("Ship ranks part combinations by their fastest reachable order, then by repair cost.");
            ImGui.TextWrapped("Leveling projects repeats of the draft route. Repair estimates start with four fully repaired parts.");
            ImGui.TextWrapped("Save and assign shares the named route and this vessel’s voyage choice through Journal pairing. Planning parts and rank are local previews.");
            EndFleetTab();
        }
        ImGui.EndTabBar();
        }
        ImGui.BeginChild("planner-summary",System.Numerics.Vector2.Zero,false);
        var footerStart=ImGui.GetCursorPosY();
        ImGui.Separator();
        var bp=RouteBreakpoints();
        int Threshold(int n)=>bp.Length==5 ? bp[n] : 0;
        var route=planPoints.Count>0 ? OrderedDraft() : null;
        DrawRuleNumber(VoyageStat.Surveillance, "Surv.",rank.SurveillanceBonus+parts.Sum(p=>(int)p.Surveillance),Threshold(0),Threshold(1));
        ImGui.SameLine();
        DrawRuleNumber(VoyageStat.Retrieval, "Retr.",rank.RetrievalBonus+parts.Sum(p=>(int)p.Retrieval),Threshold(2),Threshold(3));
        ImGui.SameLine();
        DrawRuleNumber(VoyageStat.Favor, "Favor",rank.FavorBonus+parts.Sum(p=>(int)p.Favor),Threshold(4));
        DrawRuleNumber(VoyageStat.Range, "Range",stats.Range,route?.Distance??0);
        ImGui.SameLine();
        ImGui.TextUnformatted($"Speed {stats.Speed} · R.K {parts.Sum(p=>(int)p.RepairMaterials)} · Capacity {capacity}/{rank.Capacity}");
        if(route!=null)
        {
            ImGui.TextWrapped(OrderedDraftLabel(route));
            HoverVoyageLoot(route.Order);
            if(valid && stats.Range>=route.Minimum && plannerRank>=route.Rank)
            {
                PlannerRouteOrder(stats.Speed,stats.Range);
                ImGui.TextWrapped(plannerOrderSummary);
            }
            DrawRouteWarning(route);
        }
        DrawPlannerPlanControls();
        plannerFooterHeight=ImGui.GetCursorPosY()-footerStart+2*ImGui.GetStyle().ItemSpacing.Y;
        ImGui.EndChild();
    }

    private string plannerOrderKey = "", plannerOrderSummary = "";
    private uint[] plannerOrder = [];
    private uint[] PlannerRouteOrder(int speed,int range)
    {
        var key = $"{speed}/{range}/{string.Join(",",planPoints)}";
        if (key != plannerOrderKey)
        {
            plannerOrderKey = key;
            plannerOrder = OrderFleetRoute(planPoints.ToArray(),speed,range);
            plannerOrderSummary = DescribeFleetRoute(plannerOrder,speed,range);
        }
        return plannerOrder;
    }

    private sealed record ComparedBuild(ushort[] Parts,int Seconds,int Repair,int Surveillance,int Retrieval,int Favor);
    private ComparedBuild[] plannerBuilds = [];
    private int plannerMinSurveillance, plannerMinRetrieval, plannerMinFavor;
    private bool plannerBaseParts, plannerIgnoreBreakpoints, plannerIgnoreFavor;
    private int plannerLootTier=2, plannerRetrievalTier=2;
    private string plannerCompareKey = "";

    private void DrawPlannerBuildComparison(SubmarineRank rank)
    {
        if (planPoints.Count == 0) { ImGui.TextWrapped("Choose sectors in Route to compare builds."); return; }
        var limits=RouteBreakpoints();
        ImGui.TextWrapped("Selected route · "+string.Join(" → ",planPoints.Select(id=>Sector(id).Location.ToString())));
        ImGui.Checkbox("Ignore breakpoints",ref plannerIgnoreBreakpoints);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Use your own minimum loot stats. Rank, capacity and voyage range still apply.");
        SameLineIfFits(ButtonWidth("Unmodified parts only")+ImGui.GetFrameHeight());
        ImGui.Checkbox("Unmodified parts only",ref plannerBaseParts);
        int surveillanceMinimum, retrievalMinimum, favorMinimum;
        if (plannerIgnoreBreakpoints)
        {
            ImGui.InputInt("Minimum surveillance",ref plannerMinSurveillance);
            ImGui.InputInt("Minimum retrieval",ref plannerMinRetrieval);
            ImGui.InputInt("Minimum favor",ref plannerMinFavor);
            surveillanceMinimum=Math.Max(0,plannerMinSurveillance);
            retrievalMinimum=Math.Max(0,plannerMinRetrieval);
            favorMinimum=Math.Max(0,plannerMinFavor);
        }
        else
        {
            if (limits.Length!=5)
            {
                ImGui.TextWrapped("Missing loot thresholds for this route. Select Ignore breakpoints to compare by custom minimums.");
                return;
            }
            ImGui.TextWrapped($"Surveillance · T2 {limits[0]} / T3 {limits[1]}     Retrieval · Normal {limits[2]} / Optimal {limits[3]}     Favor {limits[4]}");
            ImGui.SetNextItemWidth(75);
            ImGui.Combo("Loot tier",ref plannerLootTier,"T1\0T2\0T3\0");
            SameLineIfFits(90+ButtonWidth("Retrieval"));
            ImGui.SetNextItemWidth(90);
            ImGui.Combo("Retrieval",ref plannerRetrievalTier,"Poor\0Normal\0Optimal\0");
            SameLineIfFits(ButtonWidth("Ignore favor")+ImGui.GetFrameHeight());
            ImGui.Checkbox("Ignore favor",ref plannerIgnoreFavor);
            surveillanceMinimum=plannerLootTier==0 ? 0 : limits[plannerLootTier-1];
            retrievalMinimum=plannerRetrievalTier==0 ? 0 : limits[plannerRetrievalTier+1];
            favorMinimum=plannerIgnoreFavor ? 0 : limits[4];
        }
        var key = $"{rank.RowId}/{surveillanceMinimum}/{retrievalMinimum}/{favorMinimum}/{plannerBaseParts}/{string.Join(",",planPoints)}";
        if (key!=plannerCompareKey)
        {
            plannerCompareKey = key;
            var sheet = DataManager.GetExcelSheet<SubmarinePart>();
            var slots = Enumerable.Range(0,4).Select(slot => Enumerable.Range(0,plannerBaseParts ? 5 : 10)
                .Select(type => sheet.GetRow((uint)(4*type+(slot+2)%4+1))).Where(p => p.Rank <= rank.RowId).ToArray()).ToArray();
            var sectors = planPoints.Select(Sector).ToArray();
            var port = DataManager.GetExcelSheet<SubmarineExploration>().First(r => r.StartingPoint && r.Map.RowId == sectors[0].Map.RowId);
            var results = new List<ComparedBuild>();
            var alternatives = new Dictionary<int,(int Seconds,int Range)[]>();
            if (sectors.All(r => r.RankReq <= rank.RowId))
            foreach (var hull in slots[0])
            foreach (var stern in slots[1])
            foreach (var bow in slots[2])
            foreach (var bridge in slots[3])
            {
                if (hull.Components+stern.Components+bow.Components+bridge.Components > rank.Capacity) continue;
                var surveillance = rank.SurveillanceBonus+hull.Surveillance+stern.Surveillance+bow.Surveillance+bridge.Surveillance;
                var retrieval = rank.RetrievalBonus+hull.Retrieval+stern.Retrieval+bow.Retrieval+bridge.Retrieval;
                var favor = rank.FavorBonus+hull.Favor+stern.Favor+bow.Favor+bridge.Favor;
                if (surveillance < surveillanceMinimum || retrieval < retrievalMinimum || favor < favorMinimum) continue;
                var speed = Math.Max(1,rank.SpeedBonus+hull.Speed+stern.Speed+bow.Speed+bridge.Speed);
                if (!alternatives.TryGetValue(speed,out var routes))
                {
                    var all=sectors.Prepend(port).ToArray();
                    var legs=new (int Seconds,int Distance)[all.Length,all.Length];
                    for (int a=0;a<all.Length;a++)
                        for (int b=1;b<all.Length;b++)
                            legs[a,b]=FleetLeg(all[a],all[b],speed);
                    var candidates=new List<(int Seconds,int Range)>();
                    void Visit(int from,int visited,int seconds,int distance)
                    {
                        if (visited==(1<<sectors.Length)-1) { candidates.Add((seconds,distance)); return; }
                        for (int n=0;n<sectors.Length;n++)
                        {
                            if ((visited & (1<<n))!=0) continue;
                            var leg=legs[from,n+1];
                            Visit(n+1,visited | (1<<n),seconds+leg.Seconds,distance+leg.Distance);
                        }
                    }
                    Visit(0,0,43200+sectors.Sum(s=>(int)(s.SurveyDurationmin*4200.0/speed)),0);
                    routes=candidates.OrderBy(r=>r.Seconds).ToArray();
                    alternatives[speed]=routes;
                }
                var range=rank.RangeBonus+hull.Range+stern.Range+bow.Range+bridge.Range;
                var costs=routes.FirstOrDefault(r=>r.Range<=range);
                if (costs.Seconds==0) continue;
                results.Add(new([(ushort)hull.RowId,(ushort)stern.RowId,(ushort)bow.RowId,(ushort)bridge.RowId],costs.Seconds,
                    hull.RepairMaterials+stern.RepairMaterials+bow.RepairMaterials+bridge.RepairMaterials,surveillance,retrieval,favor));
            }
            plannerBuilds = results.OrderBy(r=>r.Seconds).ThenBy(r=>r.Repair).Take(10).ToArray();
        }
        if (plannerBuilds.Length == 0) ImGui.TextWrapped("No compatible build meets these requirements.");
        if (plannerBuilds.Length==0 || !ImGui.BeginTable("build-comparison",6,ImGuiTableFlags.RowBg|ImGuiTableFlags.BordersInnerV)) return;
        ImGui.TableSetupColumn("Parts");
        ImGui.TableSetupColumn("Duration");
        ImGui.TableSetupColumn("R.K");
        ImGui.TableSetupColumn("Surv.");
        ImGui.TableSetupColumn("Retr.");
        ImGui.TableSetupColumn("Favor");
        ImGui.TableHeadersRow();
        int Limit(int i)=>limits.Length==5 ? limits[i] : 0;
        foreach (var result in plannerBuilds)
        {
            var time = TimeSpan.FromSeconds(result.Seconds);
            var names = string.Join(" / ",result.Parts.Select(x => PlannerClasses[(x-1)/4]));
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var codes=string.Join("",result.Parts.Select(id=>{
                int type=(id-1)/4;
                return "SUWCY"[type%5].ToString()+(type>=5?"+":"");
            }));
            var partsCellEnd=ImGui.GetCursorScreenPos().X+ImGui.GetContentRegionAvail().X;
            if (ImGui.Selectable(codes+"##"+string.Join(",",result.Parts),plannerParts.SequenceEqual(result.Parts),ImGuiSelectableFlags.SpanAllColumns)) plannerParts=result.Parts.ToArray();
            if (ImGui.IsItemHovered() && ImGui.GetMousePos().X<partsCellEnd) ImGui.SetTooltip(names);
            ImGui.TableNextColumn(); ImGui.TextUnformatted($"{(int)time.TotalHours}h {time.Minutes}m");
            ImGui.TableNextColumn(); ImGui.TextUnformatted(result.Repair.ToString());
            ImGui.TableNextColumn(); DrawRuleNumber(VoyageStat.Surveillance, "", result.Surveillance, Limit(0), Limit(1), compact:true);
            ImGui.TableNextColumn(); DrawRuleNumber(VoyageStat.Retrieval, "", result.Retrieval, Limit(2), Limit(3), compact:true);
            ImGui.TableNextColumn(); DrawRuleNumber(VoyageStat.Favor, "", result.Favor, Limit(4), compact:true);
        }
        ImGui.EndTable();
    }

    private void DrawPlannerSearch(bool valid,int speed,int range)
    {
        ImGui.TextWrapped($"Voyage map · {DataManager.GetExcelSheet<SubmarineMap>().GetRow(planMap).Name}");
        ImGui.InputInt("Maximum hours (0 = unlimited)",ref plannerHours);
        ImGui.InputInt("Maximum tanks (0 = unlimited)",ref plannerFuel);
        plannerHours = Math.Clamp(plannerHours,0,168);
        plannerFuel = Math.Clamp(plannerFuel,0,9999);
        ImGui.Checkbox("Include every sector in the draft",ref plannerMustVisit);
        ImGui.Checkbox("Include unverified or locked sectors in preview",ref plannerIgnoreUnlocks);
        var known = config.FleetUnlockedSectors.GetValueOrDefault(plannerFc) ?? [];
        if (known.Length == 0 && !plannerIgnoreUnlocks) ImGui.TextWrapped("FC unlocks unavailable. Open the voyage panel or include unverified sectors for a preview.");
        var required = plannerMustVisit ? planPoints.ToArray() : [];
        var key = $"{plannerFc}/{planMap}/{plannerRank}/{speed}/{range}/{plannerHours}/{plannerFuel}/{plannerIgnoreUnlocks}/{string.Join(",",required)}/{string.Join(",",known)}";
        var running = plannerSearch is {IsCompleted:false};
        ImGui.BeginDisabled(!valid || running || known.Length == 0 && !plannerIgnoreUnlocks);
        if (ImGui.Button(running ? "Calculating…" : "Find highest base XP/min"))
        {
            var sheet = DataManager.GetExcelSheet<SubmarineExploration>();
            var port = sheet.First(r => r.StartingPoint && r.Map.RowId == planMap);
            var rows = sheet.Where(r => !r.StartingPoint && r.RowId is >0 and <=255 && r.Map.RowId == planMap &&
                r.RankReq <= plannerRank && (plannerIgnoreUnlocks || known.Contains((byte)r.RowId))).Prepend(port).ToArray();
            var legs = new (int Seconds,int Range)[rows.Length,rows.Length];
            for (int i=0;i<rows.Length;i++)
                for(int j=1;j<rows.Length;j++)
                {
                    var leg = FleetLeg(rows[i],rows[j],speed);
                    legs[i,j]=(leg.Seconds+(int)(rows[j].SurveyDurationmin*4200.0/speed),leg.Distance);
                }
            var stops = rows.Select(r=>(Id:r.RowId,XP:(long)r.ExpReward,Fuel:(int)r.CeruleumTankReq)).ToArray();
            int seconds = plannerHours == 0 ? int.MaxValue : plannerHours*3600, fuel = plannerFuel == 0 ? int.MaxValue : plannerFuel;
            plannerQuery = key;
            plannerSearch = Task.Run(()=>SubmarineVoyagePolicy.FindPlannerRoute(stops,legs,required,range,seconds,fuel));
        }
        ImGui.EndDisabled();
        if (plannerSearch is {IsFaulted:true}) { _ = plannerSearch.Exception; ImGui.TextWrapped("Calculation failed. Try again."); }
        if (key != plannerQuery || plannerSearch is not {IsCompletedSuccessfully:true}) return;
        var best = plannerSearch.Result;
        if (best.Length == 0) { ImGui.TextWrapped("No route satisfies these limits."); return; }
        DrawSubmarineRoute(best.Select(x=>(int)x),"Highest base XP/min");
        ImGui.TextWrapped(DescribeFleetRoute(best,speed,range));
        if (ImGui.Button("Use in route draft")) planPoints = best.ToList();
    }

}
