using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private readonly WindowResizeGate organizerResizeGate=new();
    private readonly Dictionary<string,WindowResizeGate> resizeGates=[];
    private readonly List<Window> temporarySizeLocks=[];
    private bool windowSizesLocked;
    private string lastResizeWindow="";
    private DateTimeOffset lastResizeAt;
    private int resizeDrags;
    private ImGuiWindowFlags SizeLockFlag=>windowSizesLocked?ImGuiWindowFlags.NoResize:ImGuiWindowFlags.None;

    // Set flags before Begin. Do not persist a temporary lock in the user's
    // layout, or remove flags that belong to Dalamud or a fixed overlay.
    private void DrawSizedWindows(WindowSystem system)
    {
        if(!windowSizesLocked){system.Draw();return;}
        try
        {
            var items=system.Windows;
            for(int i=0;i<items.Count;i++)
            {
                if(items[i] is not Window w ||
                    (w.Flags&(ImGuiWindowFlags.NoResize|ImGuiWindowFlags.AlwaysAutoResize))!=0)continue;
                temporarySizeLocks.Add(w);
                w.Flags|=ImGuiWindowFlags.NoResize;
            }
            system.Draw();
        }
        finally
        {
            foreach(var w in temporarySizeLocks)w.Flags&=~ImGuiWindowFlags.NoResize;
            temporarySizeLocks.Clear();
        }
    }

    private bool PauseWindowDraw(string name)
    {
        // A click on a tab or popup can change layout. Require an edge press
        // on this exact window AND actual movement before substituting a cheap
        // preview. Never remove the host of an open popup from the frame.
        if(!resizeGates.TryGetValue(name,out var gate))
            resizeGates[name]=gate=name==retrieverWindow?.WindowName?organizerResizeGate:new WindowResizeGate();
        var size=ImGui.GetWindowSize();
        var mouseDown=!windowSizesLocked && ImGui.IsMouseDown(ImGuiMouseButton.Left);
        bool edge=false;
        if(mouseDown && ImGui.IsMouseClicked(ImGuiMouseButton.Left) &&
            ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem))
        {
            var mouse=ImGui.GetMousePos()-ImGui.GetWindowPos();
            var cursor=ImGui.GetMouseCursor();
            edge=WindowResizeGate.IsResizeEdge(mouse.X,mouse.Y,size.X,size.Y,
                cursor==ImGuiMouseCursor.ResizeEw,cursor==ImGuiMouseCursor.ResizeNs,
                cursor is ImGuiMouseCursor.ResizeNwse or ImGuiMouseCursor.ResizeNesw);
        }
        var frame=ImGui.GetFrameCount();
        gate.Sample(size.X,size.Y,mouseDown,edge,Environment.TickCount64,frame);
        if(edge && gate.Active){lastResizeWindow=name;lastResizeAt=DateTimeOffset.UtcNow;resizeDrags++;}
        if(!WindowResizeGate.CanDraw(size.X,size.Y))return true;
        if(!gate.Preview(escapePopupWasOpen))return false;
        ImGui.TextDisabled($"Resizing · {size.X:0} × {size.Y:0}");
        return true;
    }

    private bool ResizingContent=>resizeGates.TryGetValue(measuredWindow,out var g) && g.Active;

    private void DrawOrganizerWindow()
    {
        DrawWindowWithLauncher(DrawRetriever);
    }
}
