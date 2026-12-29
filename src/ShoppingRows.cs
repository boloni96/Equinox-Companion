using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private void DrawShoppingListActions(MarketShoppingList list)
    {
        ImGui.PushID(list.Id);
        if (ImGui.Button("More…"))
        {
            shoppingConfirmDelete = false;
            ImGui.OpenPopup("List actions");
        }
        if (ImGui.BeginPopup("List actions"))
        {
            if (shoppingConfirmDelete)
            {
                ImGui.TextUnformatted($"Delete {list.Name}?");
                if (shoppingScope != "local") ImGui.TextUnformatted("This removes it for all paired clients.");
                if (ImGui.Button("Delete list"))
                {
                    marketShoppingEntries.Clear();
                    SaveMarketShopping();
                    ImGui.CloseCurrentPopup();
                }
                ImGui.SameLine();
                if (ImGui.Button("Cancel")) ImGui.CloseCurrentPopup();
            }
            else
            {
                ImGui.Checkbox($"Show completed ({list.Items.Count(i => i.Quantity == 0)})", ref shoppingShowDone);
                if (ImGui.Selectable("Refresh prices")) foreach (var item in marketShoppingEntries) item.Due = default;
                if (ImGui.Selectable("Expand all")) marketShoppingExpand = true;
                if (ImGui.Selectable("Collapse all")) marketShoppingExpand = false;
                ImGui.Separator();
                if (ImGui.Button("Delete list…")) shoppingConfirmDelete = true;
            }
            ImGui.EndPopup();
        }
        ImGui.PopID();
    }

    private bool DrawShoppingRow(ShoppingEntry entry)
    {
        var item = entry.Request;
        float right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        if (marketShoppingExpand is {} expanded) ImGui.SetNextItemOpen(expanded, ImGuiCond.Always);
        bool open = ImGui.TreeNodeEx("##ShoppingItem", ImGuiTreeNodeFlags.None);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Prices, sources, travel and quantity");
        ImGui.SameLine();
        DrawItemRowIcon(entry.ItemId, compact: true);
        if (item.Quantity == 0) ImGui.TextDisabled("Done");
        else
        {
            var amount = $"{item.Quantity:N0} ×";
            var offset = ImGui.CalcTextSize("9,999 ×").X - ImGui.CalcTextSize(amount).X;
            if (offset > 0) ImGui.SetCursorPosX(ImGui.GetCursorPosX() + offset);
            ImGui.TextColored(GoddessAppearance ? EquinoxAppearance.GoddessAccent : new Vector4(.53f, .88f, 1f, 1f), amount);
        }
        ImGui.SameLine();
        ImGui.TextUnformatted(item.Name);
        var end = ImGui.GetItemRectMax().X;
        CopyTextOnClick(item.Name);
        ItemRightClick(entry.ItemId);

        // Keep the full row width for details. On narrow windows the secondary
        // estimate yields its space to the name and remains available below.
        var plan = entry.Plans.FirstOrDefault(x => x.Complete);
        if (item.Quantity > 0 && plan != null)
        {
            string price = $"~{plan.Cost:N0} gil";
            float width = ImGui.CalcTextSize(price).X + ImGui.GetStyle().ItemSpacing.X +
                Math.Max(ImGui.CalcTextSize(plan.World).X, ImGui.GetFontSize() * 7);
            if (end + width + ImGui.GetFontSize() * 2 < right)
            {
                ImGui.SameLine();
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + right - ImGui.GetCursorScreenPos().X - width);
                ImGui.TextDisabled(price);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Estimated total for {plan.BuyQuantity:N0} including extra stack items, before tax.");
                ImGui.SameLine();
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + right - ImGui.GetCursorScreenPos().X - ImGui.CalcTextSize(plan.World).X);
                ImGui.TextUnformatted(plan.World);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Expand for world options and travel.");
            }
        }
        return open;
    }
}
