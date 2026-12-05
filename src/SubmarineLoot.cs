using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Observed sector/item pairs and unlock prerequisites from Infiziert90/FFXIVGachaSpreadsheet,
    // website/static/data/Submarines.json. An entry means a recorded drop, not a guaranteed reward.
    private sealed record LootSector(uint Sector, uint From, uint[] Items);
    private LootSector[]? fleetLoot;
    private (uint Id,string Name)[] lootItems = [];
    private readonly HashSet<uint> marketableLoot = [];
    private string lootSearch = "";
    private uint lootItem, lootSector;

    private Dictionary<uint,LootSector[]> lootBySea = [];

    private void DrawLootAtlas()
    {
        if (!ImGui.TreeNode("Sector atlas")) return;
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
                            if (ImGui.Selectable(SearchItemName(id) + "##atlas" + id, lootItem == id)) lootItem = id;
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
        ImGui.TreePop();
    }

    private void DrawFleetLoot()
    {
        if (fleetLoot == null)
        {
            using var stream = typeof(Plugin).Assembly.GetManifestResourceStream("Equinox.submarine-loot.json")!;
            var sectors = DataManager.GetExcelSheet<SubmarineExploration>();
            fleetLoot = (JsonSerializer.Deserialize<LootSector[]>(stream) ?? [])
                .Where(s => sectors.TryGetRow(s.Sector,out var row) && !row.StartingPoint).ToArray();
            lootBySea = fleetLoot.GroupBy(s => Sector(s.Sector).Map.RowId).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.OrderBy(s => s.Sector).ToArray());
            lootItems = fleetLoot.SelectMany(s => s.Items).Distinct()
                .Select(id => (Id:id,Name:SearchItemName(id))).OrderBy(x => x.Name,StringComparer.OrdinalIgnoreCase).ToArray();
            var items=DataManager.GetExcelSheet<Item>();
            foreach(var item in lootItems)
                if(items.TryGetRow(item.Id,out var definition) && !definition.IsUntradable && definition.ItemSearchCategory.RowId!=0)
                    marketableLoot.Add(item.Id);
        }
        DrawFleetLootSales();
        DrawLootAtlas();
        if (ImGui.BeginCombo("Browse sector",lootSector == 0 ? "Choose a place…" : LootPlace(lootSector)))
        {
            foreach (var s in fleetLoot)
                if (ImGui.Selectable(LootPlace(s.Sector)+"##place"+s.Sector,lootSector==s.Sector))
                    lootSector=s.Sector;
            ImGui.EndCombo();
        }
        if (lootSector!=0 && fleetLoot.FirstOrDefault(s=>s.Sector==lootSector) is {} source)
        {
            if (ImGui.TreeNode("Recorded drops##sector"))
            {
                foreach (var id in source.Items.Where(id=>!lootMarketOnly || marketableLoot.Contains(id)))
                {
                    if (ImGui.Selectable(SearchItemName(id)+"##drop"+id,lootItem==id)) lootItem=id;
                    ItemRightClick(id);
                }
                ImGui.TreePop();
            }
        }
        if (ImGui.BeginCombo("Find loot",lootItem==0 ? "Choose an item…" : SearchItemName(lootItem)))
        {
            if(ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
            ImGui.InputText("Search##loot",ref lootSearch,100);
            foreach (var item in lootItems)
                if ((!lootMarketOnly || marketableLoot.Contains(item.Id)) && item.Name.Contains(lootSearch,StringComparison.OrdinalIgnoreCase) &&
                    ImGui.Selectable(item.Name+"##loot"+item.Id,lootItem==item.Id)) lootItem=item.Id;
            ImGui.EndCombo();
        }
        if (lootItem==0) return;
        foreach (var s in fleetLoot.Where(s=>Array.BinarySearch(s.Items,lootItem)>=0))
        {
            var row=Sector(s.Sector);
            ImGui.PushID((int)s.Sector);
            ImGui.TextWrapped($"{LootPlace(s.Sector)} · Rank {row.RankReq}");
            if(s.From!=0 && DataManager.GetExcelSheet<SubmarineExploration>().TryGetRow(s.From,out var from))
                ImGui.TextDisabled($"Unlock from {from.Destination} ({from.Location})");
            DrawLootPlanButton(s);
            ImGui.PopID();
        }
    }

    private void DrawLootPlanButton(LootSector s)
    {
        var row = Sector(s.Sector);
        var added=planPoints.Contains(s.Sector);
        var otherMap=planPoints.Count>0 && planMap!=row.Map.RowId;
        ImGui.BeginDisabled(added || otherMap || planPoints.Count>=5);
        if(ImGui.SmallButton(added ? "Added to plan" : "Add sector to plan"))
        {
            planMap=row.Map.RowId;
            planPoints.Add(s.Sector);
        }
        ImGui.EndDisabled();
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
