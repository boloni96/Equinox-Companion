using EquinoxCompanion;
using System.Runtime.CompilerServices;

internal static class RoutineStory1069Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int count=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new Exception("Routine dialogue · "+why);
            count++;
        }
        var t=DateTimeOffset.UnixEpoch;
        var gate=new RoutineStoryGate();
        object run=new();
        bool Observe(int ms,bool talk=false,bool scene=false)=>gate.Observe(run,7,408,9,talk,scene,t.AddMilliseconds(ms));
        bool Click(int ms,string text="Intro",bool blocked=false,int last=-2000)=>
            gate.Advance(text,blocked,t.AddMilliseconds(ms),t.AddMilliseconds(last));
        Check(!gate.Observe(null,7,408,9,true,true,t) && !Click(1000),"idle");
        Check(!Observe(0,true,true) && !Observe(1500,true,true) && !gate.CanOpen(t.AddSeconds(3)),"pre-existing scene and page");
        Check(!Observe(1600) && Observe(1700,true) && !Click(1700) && !Click(2490),"owner needs a new page");
        Check(!Click(2600,blocked:true) && !Click(2770) && Click(3500),"text input and other modals");
        Check(!Click(3800) && !Click(4900) && Click(5500),"bounded retry");
        Check(Click(7500) && !Click(8600,blocked:true) && !Click(11000),"blocker cannot reset retry cap");
        Check(!Click(11500,"next") && !Click(12400,"next",last:12000) && Click(13000,"next"),"specialist click cooldown");
        Check(!gate.Observe(new object(),7,408,9,true,false,t) && !gate.Matches(run,7,408,9),"new owner");
        Check(!Observe(0) && !gate.Matches(run,7,0,9) && !gate.Matches(run,8,408,9) &&
            !gate.Matches(run,7,408,10),"world character and territory");
        Check(Observe(100,scene:true) && !gate.CanOpen(t) && gate.CanOpen(t.AddSeconds(1)),"wait for movie");
        for(int i=1;i<=5;i+=2)
        {
            var at=t.AddSeconds(i);
            Check(gate.CanOpen(at) && gate.Escape.Armed(at)==at.AddMilliseconds(250) && !gate.CanOpen(at.AddSeconds(1)),"short scene pulse");
        }
        Check(!gate.CanOpen(t.AddSeconds(12)) && !gate.Confirm(false,true) && !gate.Confirm(true,false),"no extra pulses or wrong menu");
        Check(gate.Confirm(true,true) && !gate.Confirm(true,true) && !Click(13000),"late verified prompt only once");
        Check(!Observe(13500) && Observe(13750,scene:true) && !gate.Confirm(true,true),"one-frame flicker");
        Check(!Observe(14000) && !Observe(14800) && !gate.Confirmed && !gate.Scene && gate.Escape.Pulses==0,"movie ended");
        Check(Observe(15000,scene:true) && !gate.Observe(null,7,408,9,false,true,t) && !gate.Active &&
            !gate.CanOpen(t.AddSeconds(19)) && !gate.Confirm(true,true),"stop during skip");
        Check(!gate.Observe(run,0,408,9,true,false,t) && !gate.Observe(run,7,408,0,true,false,t),"unloaded");
        Check(HelperCutscenePolicy.Menu("Skip cutscene?",["Yes.","No."]) &&
            !HelperCutscenePolicy.Menu("Spend seals?",["Yes.","No."]) &&
            !HelperCutscenePolicy.Menu("Skip cutscene?",["No.","Yes."]),"prompt and choice order");
        var labels=new Dictionary<string,string>();
        string[] quick=[
            "Quick exploration ventures are brief assignments in which you dispatch your retainer without instruction.",
            "The items your retainer procures on these ventures can range from worthless to priceless.",
            "Moreover, the experience your retainer receives for completing a quick exploration venture is determined by their level.",
            "Although it is impossible to predict the results of these ventures, the potential benefits should not be underestimated."];
        bool Match(RetainerPage p,string text,int job=5,int expected=5,bool talk=true)=>
            RetainerMenuPolicy.Information(p,job,expected,"Emerald'","",text,labels,talk);
        foreach(var page in new[]{RetainerPage.Menu,RetainerPage.VentureMenu,RetainerPage.VentureReturn,RetainerPage.VentureSent})
            foreach(string line in quick)Check(Match(page,line.Replace(" ","\n ")),"recorded "+page);
        for(int n=1;n<=4;n++)labels["ABOUT_FORTUNE_TASK_"+n]="Translated "+n;
        Check(labels.Values.All(line=>Match(RetainerPage.VentureReturn,line)),"localized explanation across return");
        Check(!Match(RetainerPage.VentureReturn,quick[2]+" Proceed?") && !Match(RetainerPage.VentureReturn,quick[2],talk:false) &&
            !Match(RetainerPage.VentureSent,quick[2],16,5) && !Match(RetainerPage.Menu,quick[2],0,0) &&
            !Match(RetainerPage.ClassResult,quick[2]),"identity role action and full page");
        Console.WriteLine($"PASS routine dialogue and cutscenes 1069 · {count} checks");
    }
}
