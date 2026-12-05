using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Observed sector/item pairs and unlock prerequisites from Infiziert90/FFXIVGachaSpreadsheet,
    // website/static/data/Submarines.json. An entry means a recorded drop, not a guaranteed reward.
    private sealed record LootSector(uint Sector, uint From, uint[] Items, long Records, long[] Quantities);
    private LootSector[]? fleetLoot;
    private (uint Id,string Name)[] lootItems = [];
    private readonly HashSet<uint> marketableLoot = [];
    private string lootSearch = "";
    private uint lootItem;
    private string? lootFilterKey;
    private (uint Id,string Name)[] matchingLoot = [];

    private Dictionary<uint,LootSector[]> lootBySea = [];

    private void DrawLootAtlas()
    {
        if (ImGui.BeginTabBar("loot-seas"))
        {
            foreach (var (map, places) in lootBySea)
            {
                if (!ImGui.BeginTabItem(DataManager.GetExcelSheet<SubmarineMap>().GetRow(map).Name.ToString())) continue;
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
                            LootItemChoice(SearchItemName(id) + "##atlas" + id,id);
                            ItemRightClick(id);
                        }
                        ImGui.TreePop();
                    }
                    ImGui.PopID();
                }
                ImGui.EndTabItem();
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
        ImGui.Checkbox("Build plan from loot",ref planFromLoot);
        if (planFromLoot) DrawLootDraft();
        if (ImGui.BeginTabBar("loot-browser"))
        {
            if (ImGui.BeginTabItem("Find item"))
            {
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
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("By sea")) { DrawLootAtlas(); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("Selling prices")) { DrawFleetLootSales(); ImGui.EndTabItem(); }
            ImGui.EndTabBar();
        }
        if (lootItem==0) return;
        ImGui.Separator();
        var selectedName = SearchItemName(lootItem);
        ImGui.TextUnformatted(selectedName);
        CopyTextOnClick(selectedName);
        ItemRightClick(lootItem);
        if (marketableLoot.Contains(lootItem)) DrawLootCheapest();
        else ImGui.TextDisabled("Cannot be sold on the Market Board.");
        foreach (var s in fleetLoot.Where(s=>Array.BinarySearch(s.Items,lootItem)>=0))
        {
            var row=Sector(s.Sector);
            ImGui.PushID((int)s.Sector);
            ImGui.TextWrapped($"{LootPlace(s.Sector)} · Rank {row.RankReq}");
            if(s.From!=0 && DataManager.GetExcelSheet<SubmarineExploration>().TryGetRow(s.From,out var from))
                ImGui.TextDisabled($"Unlock from {from.Destination} ({from.Location})");
            DrawLootPlanButton(s,lootItem);
            ImGui.PopID();
        }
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
            if (planFromLoot && target!=0) lootTargets[target]=s.Sector;
        }
        ImGui.EndDisabled();
        if (planFromLoot && added && target!=0 && !lootTargets.ContainsKey(target) && ImGui.SmallButton("Target this drop")) lootTargets[target]=s.Sector;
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
