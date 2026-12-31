using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;
using A=EquinoxCompanion.SubmarineJobOptimizer;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Observed sector/item pairs and unlock prerequisites from Infiziert90/FFXIVGachaSpreadsheet,
    // website/static/data/Submarines.json. An entry means a recorded drop, not a guaranteed reward.
    // Pools.Tier{1,2,3}.Rewards, source blob 6fa62877d9e22a7979c58ce0ba6ca71381fbeddd.
    // Bits 0..2 parallel Items. A drop can occur at more than one tier.
    private sealed record LootSector(uint Sector, uint From, uint[] Items, long Records, long[] Quantities, long[] Hits,int[] Breakpoints)
    {
        public int[] TierMasks {get;init;}=[];
        internal int Tier(uint item)
        {
            int i=Array.IndexOf(Items,item);
            return i<0 || i>=TierMasks.Length?0:SubmarineJobOptimizer.MinimumTier(TierMasks[i]);
        }
    }
    private LootSector[]? fleetLoot;
    private A.LootStop[]? RouteRewardGoals(uint[] points,Dictionary<uint,uint> targets)
    {
        LoadFleetLoot();
        var wanted=A.RewardItems(points,targets);
        var goals=new List<A.LootStop>();
        foreach(var point in points){
            var stop=fleetLoot!.FirstOrDefault(s=>s.Sector==point);
            if(stop==null || stop.Breakpoints.Length!=5)return null;
            var items=wanted.Where(id=>stop.Items.Contains(id) || targets.GetValueOrDefault(id)==point).ToArray();
            var tiers=items.Select(stop.Tier).ToArray();
            var goal=A.RewardGoals(point,stop.Breakpoints.ToArray(),items);
            goals.Add(goal.Tiers.SequenceEqual(tiers)?goal:new A.LootStop(stop.Breakpoints.ToArray(),tiers));
        }
        return goals.ToArray();
    }

    // The planner has already selected the fastest legal stop order.
    private A.RewardRate[] PlanRewardRates(uint[] points,Dictionary<uint,uint> targets,
        int surveillance,int retrieval,int favor,int speed,int range)
    {
        if(speed<=0 || points.Length is <1 or >5 || RouteRewardGoals(points,targets) is not {} goals ||
            !goals.Any(g=>g.Rewards.Length>0))return [];
        var from=DataManager.GetExcelSheet<SubmarineExploration>()
            .First(r=>r.StartingPoint && r.Map.RowId==Sector(points[0]).Map.RowId);
        int seconds=43200;
        foreach(var id in points){
            var to=Sector(id);
            var leg=FleetLeg(from,to,speed);
            if((range-=leg.Distance)<0)return [];
            seconds+=leg.Seconds+(int)(to.SurveyDurationmin*4200.0/speed);
            from=to;
        }
        return A.DailyRewards(goals,surveillance,retrieval,favor,seconds);
    }

    private string RewardRateText(A.RewardRate[] rates)=>string.Join(" · ",
        rates.Select(r=>$"{SearchItemName(r.Item)} {r.PerDay:0.00##}/day"));

    private (uint Id,string Name)[] lootItems = [];
    private readonly HashSet<uint> marketableLoot = [];
    private string lootSearch = "";
    private uint lootItem;
    private string? lootFilterKey;
    private (uint Id,string Name)[] matchingLoot = [];

    private Dictionary<uint,LootSector[]> lootBySea = [];

    private void DrawLootDraftControls()
    {
        ImGui.Checkbox("Build plan from loot",ref planFromLoot);
        if (planFromLoot) DrawLootDraft();
    }

    private void DrawLootAtlas()
    {
        if (ImGui.BeginTabBar("loot-seas"))
        {
            foreach (var (map, places) in lootBySea)
            {
                if (!BeginFleetTab(DataManager.GetExcelSheet<SubmarineMap>().GetRow(map).Name.ToString())) continue;
                DrawLootDraftControls();
                foreach (var place in places)
                {
                    var sector = Sector(place.Sector);
                    ImGui.PushID((int)place.Sector);
                    var open = ImGui.TreeNode($"{sector.Location} · {sector.Destination} · R{sector.RankReq}");
                    if (open)
                    {
                        if (place.From != 0 && DataManager.GetExcelSheet<SubmarineExploration>().TryGetRow(place.From, out var from))
                            ImGui.TextWrapped($"Unlock from {from.Destination} ({from.Location})");
                        DrawLootPlanButton(place);
                        foreach (var id in place.Items)
                        {
                            if (lootMarketOnly && !marketableLoot.Contains(id)) continue;
                            if (DataManager.GetExcelSheet<Item>().TryGetRow(id, out var item) &&
                                Textures.GetFromGameIcon((uint)item.Icon).GetWrapOrDefault() is {} icon)
                            {
                                ImGui.Image(icon.Handle, new System.Numerics.Vector2(ImGui.GetTextLineHeight()));
                                ImGui.SameLine();
                            }
                            LootItemChoice(SearchItemName(id) + "##atlas" + id,id,place);
                            ItemRightClick(id);
                        }
                        ImGui.TreePop();
                    }
                    ImGui.PopID();
                }
                DrawSelectedLoot();
                EndFleetTab();
            }
            ImGui.EndTabBar();
        }
    }

    private void LoadFleetLoot()
    {
        if (fleetLoot == null)
        {
            using var stream = typeof(Plugin).Assembly.GetManifestResourceStream("Equinox.submarine-loot.json")!;
            var sectors = DataManager.GetExcelSheet<SubmarineExploration>();
            fleetLoot = (JsonSerializer.Deserialize<LootSector[]>(stream) ?? [])
                .Where(s => sectors.TryGetRow(s.Sector,out var row) && !row.StartingPoint).ToArray();
            lootBySea = fleetLoot.GroupBy(s => Sector(s.Sector).Map.RowId).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.OrderBy(s => s.Sector).ToArray());
            lootPlacesByItem = fleetLoot.SelectMany(s=>s.Items.Select(id=>(id,s))).ToLookup(x=>x.id,x=>x.s);
            lootItems = fleetLoot.SelectMany(s => s.Items).Distinct()
                .Select(id => (Id:id,Name:SearchItemName(id))).OrderBy(x => x.Name,StringComparer.OrdinalIgnoreCase).ToArray();
            var items=DataManager.GetExcelSheet<Item>();
            foreach(var item in lootItems)
                if(items.TryGetRow(item.Id,out var definition) && !definition.IsUntradable && definition.ItemSearchCategory.RowId!=0)
                    marketableLoot.Add(item.Id);
        }
    }

    private void DrawFleetLoot()
    {
        LoadFleetLoot();
        if (ImGui.BeginTabBar("loot-browser"))
        {
            if (BeginFleetTab("Find item"))
            {
                DrawLootDraftControls();
                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##find-voyage-loot","Search loot by name or item ID",ref lootSearch,100);
                ImGui.Checkbox("Marketable only",ref lootMarketOnly);
                var key = lootMarketOnly + "/" + lootSearch;
                if (key != lootFilterKey)
                {
                    lootFilterKey = key;
                    var query = lootSearch.Trim();
                    uint.TryParse(query,out var id);
                    matchingLoot = lootItems.Where(i => (!lootMarketOnly || marketableLoot.Contains(i.Id)) &&
                        (i.Id == id || i.Name.Contains(query,StringComparison.OrdinalIgnoreCase))).ToArray();
                    if (!planFromLoot && query.Length > 0 && matchingLoot.Length == 1) lootItem = matchingLoot[0].Id;
                    else if (!matchingLoot.Any(item => item.Id == lootItem)) lootItem = 0;
                }
                if (matchingLoot.Length == 0) ImGui.TextDisabled("No matching voyage loot.");
                else if (ImGui.BeginListBox("##matching-loot",new System.Numerics.Vector2(-1,ImGui.GetTextLineHeightWithSpacing()*6)))
                {
                    var clip = ImGui.ImGuiListClipper();
                    clip.Begin(matchingLoot.Length);
                    while (clip.Step())
                        for (var i = clip.DisplayStart; i < clip.DisplayEnd; i++)
                        {
                            var item = matchingLoot[i];
                            LootItemChoice(item.Name+"##"+item.Id,item.Id);
                            ItemRightClick(item.Id);
                        }
                    clip.End();
                    clip.Destroy();
                    ImGui.EndListBox();
                }
                DrawSelectedLoot();
                EndFleetTab();
            }
            if (ImGui.BeginTabItem("By sea")) { DrawLootAtlas(); ImGui.EndTabItem(); }
            if (BeginFleetTab("Stored loot",0,focusStock?ImGuiTabItemFlags.SetSelected:ImGuiTabItemFlags.None))
            {
                focusStock=false;
                DrawStoredLoot();
                EndFleetTab();
            }
            if (BeginFleetTab("Selling prices")) { DrawLootDraftControls(); DrawFleetLootSales(); DrawSelectedLoot(); EndFleetTab(); }
            ImGui.EndTabBar();
        }
    }

    private void DrawSelectedLoot()
    {
        if (lootItem==0) return;
        ImGui.Separator();
        var selectedName = SearchItemName(lootItem);
        ImGui.TextUnformatted(selectedName);
        CopyTextOnClick(selectedName);
        ItemRightClick(lootItem);
        if (marketableLoot.Contains(lootItem)) DrawLootCheapest();
        else ImGui.TextDisabled("Cannot be sold on the Market Board.");
        DrawLootSectorComparison();
    }

    private void DrawLootPlanButton(LootSector s,uint target = 0)
    {
        var row = Sector(s.Sector);
        var added=planPoints.Contains(s.Sector);
        var otherMap=planPoints.Count>0 && planMap!=row.Map.RowId;
        ImGui.BeginDisabled(added || otherMap || planPoints.Count>=5);
        if(ImGui.SmallButton(added ? "Added to plan" : "Add sector to plan"))
        {
            planMap=row.Map.RowId;
            planPoints.Add(s.Sector);
            if (planFromLoot && target!=0) SetLootTarget(target, s.Sector);
        }
        ImGui.EndDisabled();
        if (planFromLoot && added && target!=0 && !lootTargets.ContainsKey(target) && ImGui.SmallButton("Target this drop")) SetLootTarget(target, s.Sector);
        if(added && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Save the route under Fleets → Voyage plans.");
        if(otherMap && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("This sector is on a different voyage map from the current plan.");
    }

    private string LootPlace(uint sector)
    {
        var row=Sector(sector);
        return $"{row.Map.Value.Name} · {row.Destination} ({row.Location})";
    }
}
