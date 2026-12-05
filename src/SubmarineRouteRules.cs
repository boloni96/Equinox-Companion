using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Lumina.Excel.Sheets;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private int[]? maximumRangeAtOrAbove;
    private int MaximumRange(int minimumRank)
    {
        if(maximumRangeAtOrAbove==null)
        {
            var ranks=DataManager.GetExcelSheet<SubmarineRank>().Where(r=>r.Capacity>0).ToArray();
            maximumRangeAtOrAbove=new int[(int)ranks.Max(r=>r.RowId)+2];
            var parts=DataManager.GetExcelSheet<SubmarinePart>();
            var slots=Enumerable.Range(0,4).Select(slot=>Enumerable.Range(0,10)
                .Select(type=>parts.GetRow((uint)(4*type+(slot+2)%4+1))).ToArray()).ToArray();
            var builds=new Dictionary<(int Rank,int Cost),int>();
            foreach(var a in slots[0]) foreach(var b in slots[1]) foreach(var c in slots[2]) foreach(var d in slots[3])
            {
                var key=((int)Math.Max(Math.Max(a.Rank,b.Rank),Math.Max(c.Rank,d.Rank)),(int)(a.Components+b.Components+c.Components+d.Components));
                int total=a.Range+b.Range+c.Range+d.Range;
                if(!builds.TryGetValue(key,out var old)||total>old) builds[key]=total;
            }
            foreach(var r in ranks)
                maximumRangeAtOrAbove[r.RowId]=r.RangeBonus+builds.Where(x=>x.Key.Rank<=r.RowId && x.Key.Cost<=r.Capacity)
                    .Select(x=>x.Value).DefaultIfEmpty().Max();
            for(int i=maximumRangeAtOrAbove.Length-2;i>=0;i--)
                maximumRangeAtOrAbove[i]=Math.Max(maximumRangeAtOrAbove[i],maximumRangeAtOrAbove[i+1]);
        }
        return minimumRank<maximumRangeAtOrAbove.Length ? maximumRangeAtOrAbove[minimumRank] : 0;
    }

    private sealed record TrimOption(uint Remove,int Range,int Rank);
    private sealed record DraftRoute(uint[] Order,int Distance,int Minimum,int Rank,int Ceiling,TrimOption[] Trims);
    private int[] draftBreakpoints=[];
    private string breakpointKey="";

    private int[] RouteBreakpoints()
    {
        var key=string.Join(",",planPoints);
        if(key==breakpointKey)return draftBreakpoints;
        breakpointKey=key;
        LoadFleetLoot();
        var rows=fleetLoot!.Where(s=>planPoints.Contains(s.Sector)).ToArray();
        draftBreakpoints=rows.Length>0 && rows.Length==planPoints.Count && rows.All(s=>s.Breakpoints.Length==5)
            ? Enumerable.Range(0,5).Select(i=>rows.Max(s=>s.Breakpoints[i])).ToArray() : [];
        return draftBreakpoints;
    }

    private static void DrawRuleNumber(string label,int actual,int minimum,int upper,string detail)
    {
        int goal=minimum==0 ? 0 : actual<minimum || upper==0 ? minimum : upper;
        var color=minimum==0 ? System.Numerics.Vector4.One : actual<minimum ? ImGuiColors.DalamudRed :
            upper>0 && actual<upper ? ImGuiColors.ParsedPink : actual==goal ? ImGuiColors.HealerGreen : ImGuiColors.ParsedGold;
        ImGui.TextColored(color,goal>0 && actual!=goal ? $"{label} {actual} ({goal})" : $"{label} {actual}");
        if(ImGui.IsItemHovered()) ImGui.SetTooltip(minimum==0 ? "No route threshold available." : detail);
    }

    private void DrawRouteWarning(DraftRoute route)
    {
        bool selected=plannerVessel.Length>0;
        var stats=FleetStats((uint)plannerRank,plannerParts);
        bool impossible=route.Minimum>route.Ceiling;
        if(!impossible && !(selected && (plannerRank<route.Rank || stats.Range<route.Minimum)))return;
        ImGui.TextColored(ImGuiColors.DalamudRed,impossible ? $"Impossible route · needs {route.Minimum} range · maximum {route.Ceiling}" :
            $"Build cannot launch · R{plannerRank}/{route.Rank} · range {stats.Range}/{route.Minimum}");
        if(impossible && selected)
            ImGui.TextWrapped($"{plannerVessel} · planning rank {plannerRank}/{route.Rank} · range {stats.Range}/{route.Minimum}");
        if(!ImGui.TreeNode("Check removing one stop"))return;
        if(selected && route.Trims.Length>0 && !route.Trims.Any(x=>x.Rank<=plannerRank && x.Range<=stats.Range))
            ImGui.TextWrapped($"No single removal fits {plannerVessel} at planning rank {plannerRank} and {stats.Range} range.");
        if(route.Trims.Length==0) ImGui.TextWrapped("Removing one stop cannot make this route fit a current build.");
        foreach(var option in route.Trims.OrderByDescending(x=>selected && x.Rank<=plannerRank && x.Range<=stats.Range).ThenBy(x=>x.Range))
        {
            var sector=Sector(option.Remove);
            var fit=selected && option.Rank<=plannerRank && option.Range<=stats.Range;
            if(ImGui.SmallButton($"Remove {sector.Location}##trim{sector.RowId}"))
            {
                planPoints.Remove(option.Remove);
                foreach(var target in lootTargets.Where(x=>x.Value==option.Remove).ToArray())lootTargets.Remove(target.Key);
                break;
            }
            ImGui.SameLine();
            ImGui.TextUnformatted($"R{option.Rank} · {option.Range} range"+(fit?" · fits planning rank/range":""));
        }
        ImGui.TreePop();
    }
}
