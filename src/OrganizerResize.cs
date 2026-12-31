using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private readonly WindowResizeGate organizerResizeGate=new();
    private bool PauseWindowDraw(string name)
    {
        // Keep submitting the same child windows, tabs and open popups every
        // frame. Throttle optional Organizer reads during a drag, never drawing.
        if(name==retrieverWindow?.WindowName)IsResizingWindow(organizerResizeGate);
        var size=ImGui.GetWindowSize();
        return !WindowResizeGate.CanDraw(size.X,size.Y);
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
}
