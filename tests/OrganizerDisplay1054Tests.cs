using EquinoxCompanion;
using System.Runtime.CompilerServices;

internal static class OrganizerDisplay1054Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        var checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Organizer display · "+label);
            checks++;
        }

        var gate=new WindowResizeGate();
        Check(!gate.Update(720,500,false,false,1000),"initial frame");
        Check(!gate.Update(720,515,true,false,1010),"content height changed while another control was clicked");
        Check(!gate.Update(704,515,true,false,1020),"scrollbar or column width changed");
        Check(gate.Update(704,515,true,true,1030)&&WindowResizeGate.CanDraw(704,515),
            "grip pauses optional reads and keeps the window visible");
        Check(gate.Update(600,400,true,false,1040)&&WindowResizeGate.CanDraw(600,400),
            "drag stays visible after leaving the border");
        Check(gate.Update(600,400,false,false,1060),"settle after release");
        Check(gate.Update(610,400,true,false,1100)&&!gate.Update(610,400,true,false,1160),
            "a new click during settling does not restart the old drag");
        Check(!WindowResizeGate.CanDraw(0,500)&&!WindowResizeGate.CanDraw(720,-1)&&
            !WindowResizeGate.CanDraw(float.NaN,500)&&!WindowResizeGate.CanDraw(720,float.PositiveInfinity),
            "invalid geometry is skipped");
        Check(gate.Update(0,500,false,false,1170)&&!gate.Update(720,500,true,false,1180),
            "recover from transient invalid geometry during a click");

        RetrievalEntry[] plan=[new(123,"Example",2)];
        var scope=new OrganizerPreviewScope(1,plan,RetrievalQuality.NqOnly);
        Check(scope.Matches(1,plan,RetrievalQuality.NqOnly),"same preview survives background refresh");
        Check(!scope.Matches(2,plan,RetrievalQuality.NqOnly),"owner changed");
        Check(!scope.Matches(0,plan,RetrievalQuality.NqOnly),"logged out");
        Check(!scope.Matches(1,plan.ToArray(),RetrievalQuality.NqOnly),"plan replaced under the same name");
        Check(!scope.Matches(1,plan,RetrievalQuality.HqOnly),"quality changed on another tab");
        Console.WriteLine($"Organizer display 1054 · {checks} checks passed");
    }
}
