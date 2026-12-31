using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private static void WorkshopInfoHover(string detail)
    {
        if(!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))return;
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+ImGui.GetFontSize()*36);
        try{ImGui.TextUnformatted(detail);}
        finally{ImGui.PopTextWrapPos();ImGui.EndTooltip();}
    }

    private static void WorkshopInfoHint(string detail)
    {
        ImGui.TextDisabled("(?)");
        WorkshopInfoHover(detail);
    }
}
