using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using EquinoxCompanion;
using P=EquinoxCompanion.WindowSizePolicy;

internal static class WindowResize1065Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool condition,string name)
        {
            if(!condition)throw new InvalidOperationException("Window resize · "+name);
            checks++;
        }
        Check(P.Locked(0,true) && !P.Locked(0,false),"active work vs idle timers");
        Check(P.Locked(P.Always,true) && P.Locked(P.Always,false),"always");
        Check(!P.Locked(P.Never,true) && !P.Locked(P.Never,false),"manual");
        Check(P.Locked(100,true) && !P.Locked(100,false),"old or unknown setting");
        bool Edge(float x,float y,bool h=false,bool v=false,bool d=false)=>
            WindowResizeGate.IsResizeEdge(x,y,686,726,h,v,d);
        Check(Edge(683,723,d:true),"Auto Ventures grip");
        Check(Edge(3,300,true) && Edge(684,350,true),"side grips");
        Check(Edge(150,724,v:true) && Edge(170,2,v:true),"horizontal grips");
        Check(!Edge(670,423,true) && !Edge(300,724,true),"column cursor and scroll bar");
        Check(!Edge(674,722) && !Edge(300,300,d:true),"ordinary click and table");
        Check(!Edge(719,707,d:true) && !Edge(float.NaN,25,true),"outside");
        var a=new WindowResizeGate();
        var b=new WindowResizeGate();
        a.Sample(686,726,false,false,100,1);
        a.Sample(686,726,true,true,105,2);
        Check(a.Active && !a.Preview(false),"grip press alone never flashes");
        a.Sample(622,698,true,false,111,3);
        Check(a.Preview(false) && !a.Preview(true),"real drag without hiding open popup");
        b.Sample(560,480,true,false,111,3);
        b.Sample(560,481,true,false,121,4);
        Check(!b.Active && !b.Preview(false),"independent windows");
        a.Sample(622,698,true,false,121,4);
        Check(a.Preview(false),"hold still after dragging");
        a.Sample(622,698,false,false,128,5);
        Check(a.Active && !a.Preview(false),"contents return on release before optional reads");
        a.Sample(600,698,true,false,141,6);
        Check(!a.Preview(false),"ordinary click during settle");
        a.Sample(602,698,true,false,300,7);
        Check(!a.Active && !a.Preview(false),"click or layout never extends settling");
        a.Sample(602,696,true,true,305,8);
        a.Sample(610,696,true,false,312,12);
        Check(!a.Active && !a.Preview(false),"close and reopen during drag");
        foreach(float font in new float[]{12,17,26,34})
        {
            var width=Math.Max(32,font+8);
            float gutter=P.Gutter(font),offset=P.LauncherOffset(370,width,font);
            Check(offset+width+gutter<=370 && gutter>=font*1.35f,"launcher outside grip");
            Check(P.StatusWidth(370,width,6,font)+6<=offset,"status before launcher");
            Check(P.StatusWidth(20,width,6,font)==0 && P.LauncherOffset(20,width,font)==0,"narrow footer");
        }
        Check(P.SkipRow(-250,42,0,600,70) && P.SkipRow(720,52,0,600,70),"offscreen rows");
        Check(!P.SkipRow(-61,58,0,600,70) && !P.SkipRow(560,80,0,600,70),"nearby rows");
        Check(!P.SkipRow(790,0,0,600,70) && !P.SkipRow(790,float.NaN,0,600,70),"unknown rows must measure");
        Check(!CallbackStallMonitor.Due(0,100,0,6100),"outside callback");
        Check(!CallbackStallMonitor.Due(1,100,0,5099) && CallbackStallMonitor.Due(1,100,0,5100),"draw threshold");
        Check(CallbackStallMonitor.Due(2,100,0,7000) && !CallbackStallMonitor.Due(2,100,100,7200),"one entry per stall");
        // The release runner has the entire tree. Catch future standalone
        // windows that bypass the shared wrapper, including rarely opened tools.
        if(File.Exists(Path.Combine("src","EquinoxCompanion.csproj")))
        {
            int managed=0,direct=0,modals=0;
            var windows=new Regex(@"\bclass\s+\w+(?:\([^)]*\))?\s*:\s*Window\b");
            var draws=new Regex(@"override\s+(?:unsafe\s+)?void\s+Draw\(\)\s*=>\s*\w+\.MeasureWindow\(");
            var raw=new Regex(@"ImGui\.Begin\([^;\n]+\bref\s+\w+[^;\n]*");
            var modal=new Regex(@"ImGui\.BeginPopupModal\([^;\n]*");
            foreach(var path in Directory.EnumerateFiles("src","*.cs"))
            {
                var source=File.ReadAllText(path);
                int count=windows.Matches(source).Count;
                if(count>0)
                {
                    Check(draws.Matches(source).Count>=count,"all window draw methods protected in "+path);
                    managed+=count;
                }
                foreach(Match m in raw.Matches(source))
                {
                    Check(m.Value.Contains("SizeLockFlag") || m.Value.Contains("NoResize") || m.Value.Contains("AlwaysAutoResize"),
                        "standalone window has a size policy in "+path);
                    direct++;
                }
                foreach(Match m in modal.Matches(source))
                {
                    Check(m.Value.Contains("SizeLockFlag") || m.Value.Contains("NoResize") || m.Value.Contains("AlwaysAutoResize"),
                        "modal has a size policy in "+path);
                    modals++;
                }
            }
            Console.WriteLine($"PASS Resize coverage · {managed} managed windows · {direct} standalone · {modals} modals");
        }
        Console.WriteLine($"PASS Window resize 1065 · {checks} checks");
    }
}
