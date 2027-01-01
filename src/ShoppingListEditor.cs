using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Keep the draft separate from the selected list while paired updates arrive.
    private readonly Dictionary<string, int> shoppingDraft = new(StringComparer.OrdinalIgnoreCase);
    private string shoppingDraftName = "", shoppingDraftQuery = "", shoppingDraftSearch = "";
    private int shoppingDraftQuantity = 1;
    private KeyValuePair<string, uint>[] shoppingDraftMatches = [];

    private void DrawNewShoppingListButton()
    {
        const string title = "New shopping list";
        if (ImGui.SmallButton("+ New list")) ImGui.OpenPopup(title);
        float em = ImGui.GetFontSize();
        var limit = ImGui.GetMainViewport().Size * .93f;
        ImGui.SetNextWindowSizeConstraints(Vector2.Min(new(29 * em, 20 * em), limit), limit);
        ImGui.SetNextWindowSize(Vector2.Min(new(37 * em, 28 * em), limit), ImGuiCond.Appearing);
        if (!ImGui.BeginPopupModal(title, ImGuiWindowFlags.NoSavedSettings|SizeLockFlag)) return;
        try
        {
            if(PauseWindowDraw(title))return;
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##ListName", "List name", ref shoppingDraftName, 97);
            float quantityWidth = 9 * em;
            ImGui.SetNextItemWidth(-quantityWidth - ImGui.GetStyle().ItemSpacing.X - ImGui.CalcTextSize("Qty").X - em);
            ImGui.InputTextWithHint("##Search", "Search by item name or ID", ref shoppingDraftQuery, 201);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(quantityWidth);
            if (ImGui.InputInt("Qty", ref shoppingDraftQuantity))
                shoppingDraftQuantity = Math.Clamp(shoppingDraftQuantity, 1, MarketShopping.MaxQuantity);

            float line = ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.Y;
            float height = Math.Max(2 * line, (ImGui.GetContentRegionAvail().Y - 2 * line) * .44f);
            if (ImGui.BeginChild("ShoppingMatches", new Vector2(0, height), true))
                DrawShoppingDraftMatches();
            ImGui.EndChild();
            ImGui.TextUnformatted($"Items · {shoppingDraft.Count}/{MarketShopping.MaxItems}");
            if (ImGui.BeginChild("ShoppingDraft", new Vector2(0, -line), true))
            {
                foreach (var (name, count) in shoppingDraft)
                {
                    uint id = marketItemNames[name];
                    ImGui.PushID((int)id);
                    int quantity = count;
                    ImGui.SetNextItemWidth(quantityWidth);
                    if (ImGui.InputInt("##Amount", ref quantity))
                        shoppingDraft[name] = Math.Clamp(quantity, 1, MarketShopping.MaxQuantity);
                    ImGui.SameLine();
                    bool remove = ImGui.SmallButton("Remove");
                    ImGui.SameLine();
                    DrawItemRowIcon(id, compact: true);
                    ImGui.TextWrapped(name);
                    ImGui.PopID();
                    if (remove) { shoppingDraft.Remove(name); break; }
                }
            }
            ImGui.EndChild();

            ImGui.BeginDisabled(shoppingDraft.Count == 0 || string.IsNullOrWhiteSpace(shoppingDraftName));
            bool create = ImGui.Button(ShoppingPaired ? "Create & share" : "Create list");
            ImGui.EndDisabled();
            ImGui.SameLine();
            if (ImGui.Button("Cancel") || create)
            {
                if (create)
                {
                    var requests = shoppingDraft.Select(x => new MarketShoppingRequest(x.Key, x.Value)).ToArray();
                    OpenMarketShoppingRequirements(requests, shoppingDraftName.Trim());
                }
                shoppingDraft.Clear();
                shoppingDraftQuantity = 1;
                shoppingDraftName = shoppingDraftQuery = shoppingDraftSearch = "";
                shoppingDraftMatches = [];
                ImGui.CloseCurrentPopup();
            }
        }
        finally { ImGui.EndPopup(); }
    }

    private void DrawShoppingDraftMatches()
    {
        if (!marketIndexReady) { ImGui.TextDisabled("Preparing item names…"); return; }
        if (shoppingDraftSearch != shoppingDraftQuery)
        {
            shoppingDraftSearch = shoppingDraftQuery;
            var query = shoppingDraftQuery.Trim();
            bool byId = uint.TryParse(query, out uint id);
            // Lists use English item names. Ambiguous entries have no unique ID.
            shoppingDraftMatches = query.Length == 0 ? [] : marketItemNames
                .Where(x => x.Value != 0 && !WorkshopFrames.IsFrame(x.Value) &&
                    (byId ? x.Value == id : x.Key.Contains(query, StringComparison.OrdinalIgnoreCase)))
                .Where(x => x.Key.Length <= 200 && !x.Key.Any(char.IsControl))
                .OrderByDescending(x => x.Key.Equals(query, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(x => x.Key.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                .ThenBy(x => x.Key, StringComparer.OrdinalIgnoreCase).Take(100).ToArray();
            ImGui.SetScrollY(0);
        }
        if (shoppingDraftMatches.Length == 0)
            ImGui.TextDisabled(string.IsNullOrWhiteSpace(shoppingDraftQuery)
                ? "Choose a quantity, then add items from the search results." : "No unique match. Try the English item name or ID.");
        foreach (var (name, id) in shoppingDraftMatches)
        {
            ImGui.PushID((int)id);
            int count = shoppingDraft.GetValueOrDefault(name);
            int total = shoppingDraftQuantity + count;
            bool full = count == 0 && shoppingDraft.Count >= MarketShopping.MaxItems;
            ImGui.BeginDisabled(full || total > MarketShopping.MaxQuantity);
            if (ImGui.SmallButton("Add")) shoppingDraft[name] = total;
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(full ? $"Maximum {MarketShopping.MaxItems} different items." :
                    total > MarketShopping.MaxQuantity ? $"Maximum {MarketShopping.MaxQuantity:N0} per item." :
                    $"Add {shoppingDraftQuantity:N0} × {name} · new total {total:N0}");
            ImGui.SameLine();
            DrawItemRowIcon(id, compact: true);
            ImGui.TextWrapped(name);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{name} · ID {id}");
            ImGui.PopID();
        }
    }
}
