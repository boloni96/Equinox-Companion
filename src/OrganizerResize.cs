using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private readonly WindowResizeGate organizerResizeGate=new();
    private readonly Dictionary<string,WindowResizeGate> windowResizeGates=new();
    private bool PauseWindowDraw(string name)
    {
        if(name==retrieverWindow?.WindowName){
            if(!IsResizingWindow(organizerResizeGate))return false;
            DrawWindowWithLauncher(DrawOrganizerResizeNotice);
            return true;
        }
        if(!windowResizeGates.TryGetValue(name,out var gate))windowResizeGates[name]=gate=new();
        if(!IsResizingWindow(gate))return false;
        ImGui.TextDisabled("Resizing…");
        return true;
    }
    private static bool IsResizingWindow(WindowResizeGate gate)
    {
        var size=ImGui.GetWindowSize();var cursor=ImGui.GetMouseCursor();
        var resize=cursor is ImGuiMouseCursor.ResizeNwse or ImGuiMouseCursor.ResizeNesw or ImGuiMouseCursor.ResizeEw or ImGuiMouseCursor.ResizeNs;
        var position=ImGui.GetWindowPos();var mouse=ImGui.GetMousePos();
        resize&=WindowResizeGate.OnBorder(mouse.X-position.X,mouse.Y-position.Y,size.X,size.Y);
        return gate.Update(size.X,size.Y,ImGui.IsMouseDown(ImGuiMouseButton.Left),resize,Environment.TickCount64);
    }
    private void DrawOrganizerWindow()
    {
        DrawWindowWithLauncher(DrawRetriever);
    }
    private void DrawOrganizerResizeNotice()
    {
        ImGui.TextDisabled("Resizing…");
        windowStatus=organizeRunning?organizeStatus:retrievalRun.Running?retrievalRun.Status:chestRunning?chestStatus:"Release to show Organizer";
    }
}
