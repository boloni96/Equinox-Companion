using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private bool VoyageModeBar(string title, string id, int level, bool complete, string fc,
        string[] vessels, out bool iconHovered)
    {
        iconHovered = false;
        var size = ImGui.GetFontSize();
        var spacing = size * 1.45f;
        var count = Math.Min(4, vessels.Length);
        var width = ImGui.GetContentRegionAvail().X - spacing * count - ImGui.GetTreeNodeToLabelSpacing()
            - 2 * ImGui.GetStyle().FramePadding.X;
        var label = BoundedUiText.Fit(title, width, s => ImGui.CalcTextSize(s).X);
        var open = SubmarineBar(label + "###" + id, level, complete);
        if (count == 0 || !ImGui.IsItemVisible()) return open;

        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var hovered = ImGui.IsItemHovered();
        var left = max.X - ImGui.GetStyle().FramePadding.X - spacing * count;
        var rotation=Handoff(fc)!=null;
        for (var i = 0; i < count; i++)
        {
            var saved = Order(fc, vessels[i]);
            var mode = rotation ? RecordedOrder(fc,vessels[i],saved) : saved;
            var x = left + spacing * i;
            DrawVoyageModeIcon(mode, new Vector2(x + (spacing - size) / 2, (min.Y + max.Y - size) / 2), size);
            if (!hovered || !ImGui.IsMouseHoveringRect(new Vector2(x, min.Y), new Vector2(x + spacing, max.Y))) continue;
            iconHovered = true;
            ImGui.SetTooltip(vessels[i] + " · " + mode + (mode==saved?"":"\nSaved voyage · "+saved));
        }
        return open;
    }

    private static void DrawVoyageModeIcon(string mode, Vector2 origin, float size)
    {
        var draw = ImGui.GetWindowDrawList();
        var scale = size / 16f;
        var ink = ImGui.GetColorU32(ImGuiCol.Text);
        Vector2 Point(float x, float y) => origin + new Vector2(x, y) * scale;
        void Line(float x, float y, float toX, float toY) =>
            draw.AddLine(Point(x, y), Point(toX, toY), ink, 1.65f * scale);
        void RisingArrow(float offset)
        {
            Line(offset, 12, offset + 4, 8);
            Line(offset + 4, 8, offset + 6, 10);
            Line(offset + 6, 10, 15, 3);
            Line(11, 3, 15, 3);
            Line(15, 3, 15, 7);
        }

        if (mode == "Redeploy")
        {
            Line(2, 5, 14, 5); Line(11, 2, 14, 5); Line(11, 8, 14, 5);
            Line(14, 11, 2, 11); Line(5, 8, 2, 11); Line(5, 14, 2, 11);
        }
        else if (mode == "Level up") RisingArrow(1);
        else if (mode == "Level up + unlock")
        {
            // Open padlock beside the rising arrow.
            draw.AddRectFilled(Point(0, 9), Point(6, 15), ink);
            Line(1, 9, 1, 4); Line(1, 4, 5, 4); Line(5, 4, 5, 6);
            RisingArrow(7);
        }
        else if (mode.StartsWith("Preset · ", StringComparison.Ordinal))
        {
            // A star marks a built-in route.
            Vector2 StarPoint(int i)
            {
                var angle = i * MathF.PI / 5 - MathF.PI / 2;
                var radius = i % 2 == 0 ? 7 : 3.2f;
                return Point(8 + radius * MathF.Cos(angle), 8 + radius * MathF.Sin(angle));
            }
            for (var i = 0; i < 10; i++)
                draw.AddTriangleFilled(Point(8, 8), StarPoint(i), StarPoint((i + 1) % 10), ink);
        }
        else if (mode.StartsWith("Plan · ", StringComparison.Ordinal))
        {
            for (var y = 3; y <= 13; y += 5)
            {
                Line(1, y, 2.5f, y + 1.5f); Line(2.5f, y + 1.5f, 5, y - 1);
                Line(7, y, 15, y);
            }
        }
        else Line(4, 8, 12, 8);
    }
}
