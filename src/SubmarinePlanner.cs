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
        plannerFocus = true;
        OpenSubmarines();
    }

    private void DrawVoyagePlanner()
    {
        var ranks = DataManager.GetExcelSheet<SubmarineRank>();
        if (plannerMaxRank == 0) plannerMaxRank = (int)ranks.Last(r => r.Capacity > 0).RowId;
        var maxRank = plannerMaxRank;
        ImGui.TextWrapped(plannerVessel.Length == 0 ? "Custom build · open a submarine in Fleets to use its parts and FC unlocks." : $"{plannerVessel} · recorded rank {plannerObservedRank} · {Order(plannerFc,plannerVessel)}");
        if (ImGui.SliderInt("Planning rank",ref plannerRank,1,maxRank)) plannerTarget = Math.Max(plannerRank,plannerTarget);
        var rank = ranks.GetRow((uint)plannerRank);
        var parts = plannerParts.Select(id => DataManager.GetExcelSheet<SubmarinePart>().GetRow(id)).ToArray();
        var stats = FleetStats((uint)plannerRank,plannerParts);
        var capacity = parts.Sum(p => (int)p.Components);
        var valid = capacity <= rank.Capacity && parts.All(p => p.Rank <= plannerRank);
        if (!valid) ImGui.TextWrapped("This build exceeds the rank or component capacity. Choose compatible parts under Build.");
        if (!ImGui.BeginTabBar("voyage-planning")) return;
        if (ImGui.BeginTabItem("Build"))
        {
            if (plannerVessel.Length > 0)
                ImGui.TextWrapped(plannerEquipped is {Length:4} && plannerEquipped.All(x=>x is > 0 and <=40)
                    ? "Equipped · " + string.Join(" / ", plannerEquipped.Select(x=>PlannerClasses[(x-1)/4]))
                    : "Equipped parts unavailable. Choose a hypothetical build below.");
            for (var i = 0; i < 4; i++)
            {
                if (!ImGui.BeginCombo(PlannerSlots[i],PlannerClasses[(plannerParts[i]-1)/4])) continue;
                for (var type = 0; type < PlannerClasses.Length; type++)
                {
                    var id = (ushort)(4*type + (i+2)%4 + 1);
                    if (ImGui.Selectable(PlannerClasses[type],plannerParts[i] == id)) plannerParts[i] = id;
                }
                ImGui.EndCombo();
            }
            ImGui.TextWrapped($"Capacity {capacity}/{rank.Capacity} · Speed {stats.Speed} · Range {stats.Range}");
            ImGui.TextWrapped($"Surveillance {rank.SurveillanceBonus + parts.Sum(p=>(int)p.Surveillance)} · Retrieval {rank.RetrievalBonus + parts.Sum(p=>(int)p.Retrieval)} · Favor {rank.FavorBonus + parts.Sum(p=>(int)p.Favor)}");
            ImGui.TextWrapped($"R.K for one full repair · {parts.Sum(p=>(int)p.RepairMaterials)}");
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Ship"))
        {
            DrawPlannerBuildComparison(rank);
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Route"))
        {
            DrawVoyagePlanEditor(true);
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Best EXP"))
        {
            DrawPlannerSearch(valid,stats.Speed,stats.Range);
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Leveling"))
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
                if (reward > 0) ImGui.TextWrapped($"{(needed+reward-1)/reward:N0} launches repeating this route · {needed:N0} base XP needed.");
                ImGui.TextWrapped(exp.HasValue ? $"Uses {exp:N0} recorded XP in this rank." : "Assumes zero XP in the starting rank.");
            }
            else ImGui.TextWrapped("Choose a reachable route and compatible parts for a leveling estimate.");
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Loot"))
        {
            DrawFleetLoot();
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Info"))
        {
            ImGui.TextWrapped("Best EXP compares routes of up to five sectors on the selected map using base XP divided by travel and survey time. Bonus XP and bonus loot are variable.");
            ImGui.TextWrapped("Ship compares hull, stern, bow and bridge combinations for the draft’s listed order. The fleet picks the fastest reachable order when dispatching a saved plan.");
            ImGui.TextWrapped("Leveling projects repeats of the draft route. Repair estimates start with four fully repaired parts.");
            ImGui.TextWrapped("Save and assign shares the named route and this vessel’s voyage choice through Journal pairing. Planning parts and rank are local previews.");
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
        if (valid && planPoints.Count > 0)
        {
            var order = PlannerRouteOrder(stats.Speed,stats.Range);
            ImGui.TextWrapped(planPoints.Any(x => Sector(x).RankReq > plannerRank) ? "Route exceeds planning rank." :
                order.Length == 0 ? "Route exceeds build range." : plannerOrderSummary);
            if (order.Length > 0)
            {
                var wear = planPoints.Sum(x => (335 + (int)Sector(x).RankReq - parts.Min(p => p.Rank))*7);
                if (wear > 0) ImGui.TextWrapped($"From fully repaired parts · about {(30000 + wear - 1)/wear} launches before first repair.");
            }
        }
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
    private bool plannerBaseParts;
    private string plannerCompareKey = "";

    private void DrawPlannerBuildComparison(SubmarineRank rank)
    {
        if (planPoints.Count == 0) { ImGui.TextWrapped("Choose sectors in Route to compare builds."); return; }
        ImGui.TextWrapped("Compare builds in the draft’s stop order. Set any minimum stats required for the loot you want.");
        ImGui.InputInt("Minimum surveillance",ref plannerMinSurveillance);
        ImGui.InputInt("Minimum retrieval",ref plannerMinRetrieval);
        ImGui.InputInt("Minimum favor",ref plannerMinFavor);
        ImGui.Checkbox("Unmodified parts only",ref plannerBaseParts);
        var key = $"{rank.RowId}/{plannerMinSurveillance}/{plannerMinRetrieval}/{plannerMinFavor}/{plannerBaseParts}/{string.Join(",",planPoints)}";
        if (ImGui.Button("Compare compatible builds"))
        {
            plannerCompareKey = key;
            var sheet = DataManager.GetExcelSheet<SubmarinePart>();
            var slots = Enumerable.Range(0,4).Select(slot => Enumerable.Range(0,plannerBaseParts ? 5 : 10)
                .Select(type => sheet.GetRow((uint)(4*type+(slot+2)%4+1))).Where(p => p.Rank <= rank.RowId).ToArray()).ToArray();
            var sectors = planPoints.Select(Sector).ToArray();
            var port = DataManager.GetExcelSheet<SubmarineExploration>().First(r => r.StartingPoint && r.Map.RowId == sectors[0].Map.RowId);
            var results = new List<ComparedBuild>();
            var legs = new Dictionary<int,(int Seconds,int Range)>();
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
                if (surveillance < plannerMinSurveillance || retrieval < plannerMinRetrieval || favor < plannerMinFavor) continue;
                var speed = Math.Max(1,rank.SpeedBonus+hull.Speed+stern.Speed+bow.Speed+bridge.Speed);
                if (!legs.TryGetValue(speed,out var costs))
                {
                    costs = (43200,0);
                    var from = port;
                    foreach (var sector in sectors)
                    {
                        var leg = FleetLeg(from,sector,speed);
                        costs.Seconds += leg.Seconds+(int)(sector.SurveyDurationmin*4200.0/speed);
                        costs.Range += leg.Distance;
                        from = sector;
                    }
                    legs[speed] = costs;
                }
                if (rank.RangeBonus+hull.Range+stern.Range+bow.Range+bridge.Range < costs.Range) continue;
                results.Add(new([(ushort)hull.RowId,(ushort)stern.RowId,(ushort)bow.RowId,(ushort)bridge.RowId],costs.Seconds,
                    hull.RepairMaterials+stern.RepairMaterials+bow.RepairMaterials+bridge.RepairMaterials,surveillance,retrieval,favor));
            }
            plannerBuilds = results.OrderBy(r=>r.Seconds).ThenBy(r=>r.Repair).Take(10).ToArray();
        }
        if (key != plannerCompareKey) return;
        if (plannerBuilds.Length == 0) ImGui.TextWrapped("No compatible build meets these requirements.");
        foreach (var result in plannerBuilds)
        {
            var time = TimeSpan.FromSeconds(result.Seconds);
            var names = string.Join(" / ",result.Parts.Select(x => PlannerClasses[(x-1)/4]));
            if (ImGui.Selectable(names+"##"+string.Join(",",result.Parts),plannerParts.SequenceEqual(result.Parts))) plannerParts = result.Parts.ToArray();
            ImGui.TextDisabled($"{(int)time.TotalHours}h {time.Minutes}m · R.K {result.Repair} · surveillance {result.Surveillance} · retrieval {result.Retrieval} · favor {result.Favor}");
        }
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
            plannerSearch = Task.Run(()=>FindPlannerRoute(stops,legs,required,range,seconds,fuel));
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

    private static uint[] FindPlannerRoute((uint Id,long XP,int Fuel)[] rows,(int Seconds,int Range)[,] legs,
        uint[] required,int range,int seconds,int fuel)
    {
        var used = new bool[rows.Length];
        var match = rows.Select(x=>required.Contains(x.Id)).ToArray();
        uint[] path = new uint[5], best = [];
        double bestRate = -1;
        void Visit(int from,int depth,int distance,int time,int tanks,long xp,int missing)
        {
            if (depth == 5 || 5-depth < missing) return;
            for (var i=1;i<rows.Length;i++)
            {
                if (used[i]) continue;
                var leg = legs[from,i];
                int d = distance+leg.Range, t = time+leg.Seconds, f = tanks+rows[i].Fuel;
                if (d>range || t>seconds || f>fuel) continue;
                long totalXp = xp+rows[i].XP;
                var left = missing-(match[i]?1:0);
                path[depth] = rows[i].Id;
                var rate = (double)totalXp/t;
                if (left==0 && rate>bestRate) { bestRate=rate; best=path[..(depth+1)]; }
                used[i]=true;
                Visit(i,depth+1,d,t,f,totalXp,left);
                used[i]=false;
            }
        }
        Visit(0,0,0,43200,0,0,required.Length);
        return best;
    }
}
