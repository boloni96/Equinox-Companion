using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // AirShipExploration receives a destination selection event with a renderer
    // context and a row index. Its rows have separate rank, title and XP cells.
    // Layout verified against AutoRetainer/Internal/Memory.SelectRoutePointUnsafe.
    [StructLayout(LayoutKind.Explicit)]
    private struct VoyageRendererState { [FieldOffset(172)] public int Mask; }
    [StructLayout(LayoutKind.Explicit)]
    private unsafe struct VoyageRowContext { [FieldOffset(168)] public VoyageRendererState* State; }
    [StructLayout(LayoutKind.Explicit)]
    private unsafe struct VoyageSelection
    {
        [FieldOffset(0)] public VoyageRowContext* Context;
        [FieldOffset(16)] public int Index;
        [FieldOffset(24)] public byte Flags;
    }

    private unsafe bool CanStartOnOpenRoute(AtkUnitBase* route,uint first)
    {
        var distance=FleetText(route,7).Split('/');
        if(distance.Length!=2 || !int.TryParse(distance[0].Trim(),out int used) || used!=0) return false;
        int count=((AddonAirShipExploration*)route)->DestinationCount;
        if(count is <1 or >64) return false;
        string name=Sector(first).Destination.ToString().Trim();
        for(int i=0;i<count;i++)
            if(FleetText(route,14+7*i).Equals(name,StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private unsafe bool ClickFleetSector(AtkUnitBase* addon, SubmarineExploration sector)
    {
        int count = ((AddonAirShipExploration*)addon)->DestinationCount;
        if (count is < 1 or > 64 || addon->AtkValues == null) return false;
        for (int index = 0; index < count; index++)
        {
            int row = 13 + 7 * index;
            if (row + 6 >= addon->AtkValuesCount) return false;
            if (!FleetText(addon, row + 1).Equals(sector.Destination.ToString().Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            var status = addon->AtkValues[row + 6];
            if (status.Type is not (AtkValueType.Int or AtkValueType.UInt) || status.UInt > 1) return false;
            var renderer = new VoyageRendererState { Mask = 0x0FFFFFFF };
            var context = new VoyageRowContext { State = &renderer };
            var selection = new VoyageSelection { Context = &context, Index = index };
            AtkEvent evt = default;
            addon->ReceiveEvent((AtkEventType)35, 0, &evt, (AtkEventData*)&selection);
            return true;
        }
        return false;
    }

    private (int Speed, int Range) FleetStats(uint rank, params ushort[] parts)
    {
        var bonus = DataManager.GetExcelSheet<SubmarineRank>().GetRow(rank);
        var sheet = DataManager.GetExcelSheet<SubmarinePart>();
        return (Math.Max(1, bonus.SpeedBonus + parts.Sum(id => sheet.GetRow(id).Speed)),
            bonus.RangeBonus + parts.Sum(id => sheet.GetRow(id).Range));
    }

    private static (int Seconds, int Distance) FleetLeg(SubmarineExploration a, SubmarineExploration b, int speed)
    {
        float length = Vector3.Distance(new(a.X,a.Y,a.Z), new(b.X,b.Y,b.Z));
        return ((int)(length * 3990 / (speed * 100) * 60), (int)(length * .035f) + b.SurveyDistance);
    }

    private uint[] OrderFleetRoute(uint[] points, int speed, int range)
    {
        var sheet = DataManager.GetExcelSheet<SubmarineExploration>();
        var port = sheet.First(r => r.StartingPoint && r.Map.RowId == Sector(points[0]).Map.RowId);
        return SubmarineVoyagePolicy.FastestOrder(points, port.RowId, range, (a,b) => FleetLeg(sheet.GetRow(a),sheet.GetRow(b),speed));
    }

    private sealed record VoyageSuggestion(uint Id, string Sector, string Goal, bool NewMap, bool SlotGoal, int Experience, int Seconds);

    private DateTimeOffset nextFleetUnlockRead;
    private string? lastFleetUnlockFc;
    private void ObserveFleetSectorUnlocks(string fc, DateTimeOffset now)
    {
        if (fc == lastFleetUnlockFc && now < nextFleetUnlockRead) return;
        lastFleetUnlockFc = fc;
        var unlocked = DataManager.GetExcelSheet<SubmarineExploration>()
            .Where(s => !s.StartingPoint && s.RowId is > 0 and <= 255 && HousingManager.IsSubmarineExplorationUnlocked((byte)s.RowId))
            .Select(s => (byte)s.RowId).ToArray();
        nextFleetUnlockRead = now.AddSeconds(unlocked.Length == 0 ? 1 : 5);
        if (unlocked.Length == 0 || config.FleetUnlockedSectors.TryGetValue(fc, out var old) && old.SequenceEqual(unlocked)) return;
        config.FleetUnlockedSectors[fc] = unlocked;
        voyageBudgetText.Clear();
        SaveConfiguration();
    }

    private List<VoyageSuggestion> BuildFleetSuggestions(uint rank, string mode, params ushort[] parts) =>
        BuildFleetSuggestions(rank, mode, HousingManager.IsSubmarineExplorationUnlocked, SubmarineVoyagePolicy.SlotSectors.FirstOrDefault(id => !HousingManager.IsSubmarineExplorationExplored(id)), parts);

    private List<VoyageSuggestion> BuildFleetSuggestions(uint rank, string mode, Func<byte,bool> unlocked, byte milestone, ushort[] parts)
    {
        var stats = FleetStats(rank, parts);
        var sheet = DataManager.GetExcelSheet<SubmarineExploration>();
        var ports = sheet.Where(s => s.StartingPoint).ToDictionary(s => s.Map.RowId);
        var slotStop = mode == "Level up + unlock"
            ? SubmarineVoyagePolicy.SlotProgressStop(milestone, rank, unlocked, id => Sector(id).RankReq) : 0;
        var options = new List<VoyageSuggestion>();
        foreach (var s in sheet)
        {
            if (s.StartingPoint || s.RowId is 0 or > 255 || s.RankReq > rank ||
                !unlocked((byte)s.RowId) || !ports.TryGetValue(s.Map.RowId,out var port)) continue;
            var leg = FleetLeg(port,s,stats.Speed);
            if (leg.Distance > stats.Range) continue;
            var children = SubmarineVoyagePolicy.CurrentUnlockTargets(s.RowId,rank,unlocked,id=>Sector(id).RankReq)
                .Select(Sector).ToArray();
            var nextMap = children.FirstOrDefault(c => c.Map.RowId != s.Map.RowId);
            var goal = nextMap.RowId != 0 ? "Next map · " + nextMap.Map.Value.Name.ToString() :
                string.Join(", ", children.Select(c => c.Destination.ToString()));
            if (s.RowId == slotStop)
            {
                int slot = Array.IndexOf(SubmarineVoyagePolicy.SlotSectors, milestone) + 2;
                goal = s.RowId == milestone ? $"Submarine slot {slot}" : $"{Sector(milestone).Location} path · submarine slot {slot}";
            }
            var seconds = 43200 + leg.Seconds + (int)(s.SurveyDurationmin * 4200.0 / stats.Speed);
            options.Add(new(s.RowId,s.Destination.ToString(),goal,nextMap.RowId != 0,s.RowId == slotStop,(int)s.ExpReward,seconds));
        }
        bool unlock = mode == "Level up + unlock";
        return options.OrderByDescending(s => s.SlotGoal).ThenByDescending(s => unlock && s.NewMap).ThenByDescending(s => unlock && s.Goal.Length > 0)
            .ThenByDescending(s => s.Experience).ThenBy(s => s.Seconds).ThenBy(s => s.Id).ToList();
    }

    private readonly Dictionary<string,uint[]> levelingRoutes=new();

    private uint[] SuggestFleetRoute(List<VoyageSuggestion> suggestions, int speed, int range, int fuel, bool seekUnlock)
    {
        var candidates=suggestions.Where(s=>Sector(s.Id).CeruleumTankReq<=fuel).ToArray();
        if(candidates.Length==0) return [];
        var target=seekUnlock ? candidates.FirstOrDefault(s=>s.Goal.Length>0) : null;
        var key=$"{speed}/{range}/{fuel}/{target?.Id}/{string.Join(",",candidates.Select(s=>s.Id))}";
        if(levelingRoutes.TryGetValue(key,out var cached)) return cached;
        uint[] best=[];
        double bestRate=-1;
        foreach(var sea in candidates.Select(s=>Sector(s.Id)).GroupBy(s=>s.Map.RowId))
        {
            if(target!=null && Sector(target.Id).Map.RowId!=sea.Key) continue;
            var port=DataManager.GetExcelSheet<SubmarineExploration>().First(s=>s.StartingPoint && s.Map.RowId==sea.Key);
            var rows=sea.Prepend(port).ToArray();
            var legs=new (int Seconds,int Range)[rows.Length,rows.Length];
            for(int i=0;i<rows.Length;i++)
                for(int j=1;j<rows.Length;j++)
                {
                    var leg=FleetLeg(rows[i],rows[j],speed);
                    legs[i,j]=(leg.Seconds+(int)(rows[j].SurveyDurationmin*4200.0/speed),leg.Distance);
                }
            var stops=rows.Select(r=>(r.RowId,(long)r.ExpReward,(int)r.CeruleumTankReq)).ToArray();
            var order=SubmarineVoyagePolicy.FindPlannerRoute(stops,legs,target==null ? [] : [target.Id],range,int.MaxValue,fuel);
            if(order.Length==0) continue;
            int seconds=43200,from=0;
            long xp=0;
            foreach(uint id in order)
            {
                int to=Array.FindIndex(rows,r=>r.RowId==id);
                seconds+=legs[from,to].Seconds;
                xp+=rows[to].ExpReward;
                from=to;
            }
            double rate=(double)xp/seconds;
            if(rate>bestRate){ bestRate=rate;best=order; }
        }
        if(levelingRoutes.Count>=256) levelingRoutes.Clear();
        return levelingRoutes[key]=best;
    }

    private string DescribeFleetRoute(uint[] points, int speed, int range)
    {
        if (points.Length == 0) return "No feasible stops for the current unlocks, fuel and range.";
        var from = DataManager.GetExcelSheet<SubmarineExploration>().First(s => s.StartingPoint && s.Map.RowId == Sector(points[0]).Map.RowId);
        int seconds = 43200, distance = 0, fuel = 0;
        long experience = 0;
        foreach (var id in points)
        {
            var to = Sector(id);
            var leg = FleetLeg(from,to,speed);
            seconds += leg.Seconds + (int)(to.SurveyDurationmin * 4200.0 / speed);
            distance += leg.Distance;
            fuel += to.CeruleumTankReq;
            experience += to.ExpReward;
            from = to;
        }
        var time = TimeSpan.FromSeconds(seconds);
        return $"{points.Length}/5 stops · {fuel} tanks · {distance}/{range} range · estimated {(int)time.TotalHours}h {time.Minutes}m · {experience * 86400d / seconds:N0} base XP/day";
    }

    private readonly Dictionary<string,string> fleetBuildEstimates = new();
    private void DrawFleetBuildEstimate(string mode, int rank, ushort[]? observed, int[]? cached)
    {
        var plan = ResolveVoyagePlan(mode);
        if (plan.Length is < 1 or > 5 || rank <= 0) return;
        var key = $"{rank}/{string.Join(",",plan)}/{string.Join(",",observed ?? [])}/{string.Join(",",cached ?? [])}";
        if (!fleetBuildEstimates.TryGetValue(key, out var summary))
        {
            var parts = observed;
            if (parts?.Length != 4 && cached?.Length == 4)
                parts = cached.Select(id => (ushort)(id > 0 ? DataManager.GetExcelSheet<Item>().GetRowOrDefault((uint)id)?.AdditionalData.RowId ?? 0 : 0)).ToArray();
            if (parts?.Length != 4 || parts.Any(id => id == 0 || !DataManager.GetExcelSheet<SubmarinePart>().TryGetRow(id, out _))) return;
            var rows = DataManager.GetExcelSheet<SubmarineExploration>();
            if (plan.Any(id => !rows.TryGetRow(id, out var row) || row.StartingPoint)) return;
            var stats = FleetStats((uint)rank,parts);
            var needed = plan.Max(id => Sector(id).RankReq);
            var ordered = OrderFleetRoute(plan,stats.Speed,stats.Range);
            summary = rank < needed ? $"Requires rank {needed}" : ordered.Length == 0 ? "Route exceeds this build’s range" :
                string.Join(" → ",ordered.Select(id => Sector(id).Location.ToString())) + " · " + DescribeFleetRoute(ordered,stats.Speed,stats.Range);
            if (fleetBuildEstimates.Count >= 128) fleetBuildEstimates.Clear();
            fleetBuildEstimates[key] = summary;
        }
        ImGui.TextWrapped(summary);
    }

    private string previewSummary = "";
    private uint[] previewRoute = [];
    private string suggestionKey = "", suggestionMode = "";
    private long suggestionRefresh;
    private List<VoyageSuggestion> visibleSuggestions = [];

    private unsafe void DrawFleetSuggestions()
    {
        if (SellerAddon("AirShipExploration") == null) return;
        var vessel = HousingManager.Instance()->WorkshopTerritory->Submersible.DataPointers[4].Value;
        if (vessel == null || vessel->RegisterTime == 0) return;
        var ownerFc=CurrentSharedCharacter()?.FcId ?? "";
        var saved = Order(ownerFc,vessel->NameString);
        string key = $"{Player.ContentId}/{vessel->NameString}/{vessel->RankId}/{saved}/{rosterRevision}/{vessel->HullId}/{vessel->SternId}/{vessel->BowId}/{vessel->BridgeId}";
        if (key != suggestionKey || Environment.TickCount64 >= suggestionRefresh)
        {
            var mode=suggestionMode=LiveHandoff(ownerFc,vessel->NameString,saved);
            var suggestions = BuildFleetSuggestions(vessel->RankId,mode == "Level up" ? mode : "Level up + unlock",
                vessel->HullId,vessel->SternId,vessel->BowId,vessel->BridgeId);
            var stats = FleetStats(vessel->RankId,vessel->HullId,vessel->SternId,vessel->BowId,vessel->BridgeId);
            var plan = ResolveVoyagePlan(mode);
            previewRoute = mode==SubmarineProgression.Best ? [] : plan.Length > 0
                ? (plan.Length <= 5 && AvailableRoute(plan,vessel->RankId) ? OrderFleetRoute(plan,stats.Speed,stats.Range) : [])
                : SuggestFleetRoute(suggestions,stats.Speed,stats.Range,RetrievalHeld(10155),mode=="Level up + unlock");
            previewSummary = DescribeFleetRoute(previewRoute, stats.Speed, stats.Range);
            visibleSuggestions = suggestions;
            suggestionKey = key;
            suggestionRefresh = Environment.TickCount64 + 5000;
        }
        var planning=fleetRun is { Step:FleetStep.Route } run && run.Vessel==vessel->NameString ? run : null;
        if(planning==null && suggestionMode is "Redeploy" or "Off") return;
        var points=planning?.Points ?? previewRoute;
        ImGui.TextUnformatted(vessel->NameString);
        if(points.Length>0)
            DrawSubmarineRoute(points.Select(id=>(int)id),planning==null ? "Suggested route" : "Sending route");
        ImGui.TextWrapped(planning?.RouteSummary ?? previewSummary);
        if(suggestionMode=="Level up + unlock" && points.Length>0)
        {
            var goals=visibleSuggestions.Where(s=>points.Contains(s.Id) && s.Goal.Length>0)
                .Select(s=>s.Goal).Distinct().ToArray();
            ImGui.TextWrapped(goals.Length>0 ? "May unlock: "+string.Join(", ",goals) : "Goal: level up");
        }
        if(ImGui.TreeNode("Destination details"))
        {
            foreach(var s in visibleSuggestions.Where(s=>points.Contains(s.Id)).OrderBy(s=>Array.IndexOf(points,s.Id)))
                ImGui.TextWrapped($"{s.Sector} · {s.Experience:N0} base XP");
            ImGui.TreePop();
        }
        ImGui.Separator();
    }
}
