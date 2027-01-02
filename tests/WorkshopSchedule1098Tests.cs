using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Policy=EquinoxCompanion.WorkshopSchedulePolicy;

internal static class WorkshopSchedule1098Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Workshop schedule · "+why);
            checks++;
        }
        const long now=1_800_000_000;
        Dictionary<string,VisitSample[]> history=[];
        void Samples(string kind,string id,int units,params int[] seconds)=>
            history[new TimedVisit(kind,id,units).Key]=seconds.Select(s=>new VisitSample(now-60,s)).ToArray();
        WorkshopDue Fleet(int after,string fc="FC",string actor="A",bool here=false,int hold=0)=>
            new(true,fc,actor,here,now+after,now+hold);
        WorkshopDue Bell(int after,string actor="B",bool here=false,int hold=0)=>
            new(false,actor,actor,here,now+after,now+hold);
        Policy.Schedule Build(WorkshopDue[] events,int warning=15,bool incomplete=false)=>
            Policy.Build(new(now,events,incomplete),history,warning);

        Check(Build([]).Project(40,now) is {Seconds:40,Added:0,Partial:false},"watchers off");
        Check(Build([],incomplete:true).Project(40,now) is {Seconds:40,Partial:true,Unmeasured:0},"missing schedule");
        Check(Build([Fleet(0) with{Return=0},Bell(0) with{Return=-1}]).Stops.Length==0,"ignore absent timers");
        var unknown=Build([Bell(20),Fleet(700)]);
        Check(unknown.Project(20,now) is {Bells:0,Fleets:0,Partial:false},"a stop at finish cannot interrupt");
        Check(unknown.Project(21,now) is {Seconds:21,Bells:1,Unmeasured:1,Partial:true},"missing history is not a measured zero");
        Check(unknown.Project(800,now) is {Unmeasured:2,Added:0,Fleets:1,Bells:1},"unknown visits remain visible");
        Check(Build([Bell(-30)]).Project(0,now) is {Seconds:0,Bells:0,Partial:false},"zero crafts left");

        // Reuse one schedule for both horizons. Earlier visits may bring a
        // second and then a third visit inside the projected completion time.
        Samples("ventures-here","B",1,42,40,39);
        var horizons=Build([Bell(230,here:true),Bell(30,here:true),Bell(140,here:true)]);
        Check(horizons.Project(60,now) is {Seconds:100,Added:40,Bells:1,Partial:false},"current load");
        Check(horizons.Project(100,now) is {Seconds:140,Bells:1},"extension ends exactly at next visit");
        Check(horizons.Project(101,now) is {Seconds:181,Bells:2},"first interruption crosses second return");
        Check(horizons.Project(151,now) is {Seconds:271,Bells:3},"all loads include chained interruptions");
        Check(horizons.Project(60,now).Seconds==100,"group projection does not consume current load stops");
        Check(Build([Bell(10,here:true)],incomplete:true).Project(20,now) is
            {Seconds:60,Unmeasured:0,Partial:true},"known duration survives partial roster");

        Samples("fleet-switch","FC",1,50,55,60);
        Samples("fleet-switch","FC",2,80,85,90);
        Samples("fleet-here","FC",1,21,20,19);
        var fleet=Build([Fleet(40)]);
        Check(fleet.Stops.Single().At==now+55 && fleet.Project(55,now).Fleets==0,"crafting continues through warning");
        Check(fleet.Project(56,now) is {Seconds:111,Added:55,Fleets:1},"warning is not time spent away");
        Check(Build([Fleet(-60)],4).Stops.Single().At==now+4,"remaining warning on overdue fleet");
        Check(Build([Fleet(0)],-3).Stops.Single().At==now && Build([Fleet(0)],90).Stops.Single().At==now+15,"warning bounds");
        Check(Build([Fleet(0),Fleet(300)],3).Stops.Select(s=>s.At-now).SequenceEqual(new long[]{3,315}),"later rounds use full warning");
        Check(Build([Fleet(-30,hold:90)]).Stops.Single().At==now+105,"fleet retry gate precedes warning");
        Check(Build([Bell(-30,hold:90)]).Stops.Single().At==now+90,"venture retry gate");
        Check(Build([Bell(120,hold:60)]).Stops.Single().At==now+120,"retry cannot move a return earlier");
        Check(Build([Fleet(10,here:true)]).Project(30,now).Added==20,"same operator uses local visit history");
        Check(Build([Fleet(40),Fleet(55)]).Project(56,now) is {Fleets:1,Added:85},"two vessels share a visit through warning");
        Check(Build([Fleet(40),Fleet(40)]).Project(56,now).Added==85,"same time can identify two boats");
        Check(Build([Fleet(40),Fleet(40,"Other","C")]).Project(56,now) is
            {Fleets:2,Added:55,Unmeasured:1},"different FCs in one round retain separate histories");

        var here=Build([Bell(10,here:true),Bell(100,here:true)]);
        Check(here.Stops.Length==2 && here.Stops[0].At==now+10,"logged-in character does not wait for a group");
        Check(Build([Bell(10),Bell(100)]).Stops.Single().At==now+100,"remote bell waits until both are ready");
        Check(Build([Bell(10),Bell(800)]).Stops[0].At==now+610,"remote wait expires ten minutes after first return");
        Check(Build([Bell(10),Bell(20),Bell(30),Bell(50),Bell(800)]).Stops[0].At==now+50,
            "three ready wait for a fourth returning in the grouping window");
        Samples("ventures-switch","B",3,90,95,100);
        var simultaneous=Build([Bell(10),Bell(10),Bell(10),Bell(800)]);
        Check(simultaneous.Stops[0].At==now+10 && simultaneous.Project(11,now) is
            {Added:95,Bells:1,Partial:false},"three simultaneous retainers meet the grouping threshold");

        Samples("ventures-switch","B",1,65,60,55);
        var priority=Build([Bell(10),Fleet(310)]);
        Check(priority.Project(310,now) is {Fleets:0,Bells:0},"bell yields to a fleet within five minutes");
        Check(priority.Stops[0].Fleet && !priority.Stops[1].Fleet && priority.Stops.All(s=>s.At==now+325),
            "fleet first, then an unrelated bell");
        Check(priority.Project(326,now) is {Fleets:1,Bells:1,Added:115},"two separate visit durations");
        Check(Build([Bell(10),Fleet(311)]).Stops[0].At==now+10,"fleet outside priority window");
        Check(Build([Fleet(550),Bell(10),Fleet(260)]).Stops.Single(s=>!s.Fleet).At==now+565,
            "a second nearby fleet keeps a waiting bell deferred");

        Samples("ventures-joint","B",2,24,25,26);
        var joint=Build([Bell(10),Bell(90),Bell(800),Fleet(40,actor:"B")]);
        Check(joint.Stops.Length==3 && joint.Stops[1].At==now+110 && !joint.Stops[1].Fleet,
            "matching operator checks retainers returning during the FC visit");
        Check(joint.Project(55,now) is {Fleets:0,Bells:0},"finishing before the FC visit also avoids its joint bell");
        Check(joint.Project(56,now) is {Fleets:1,Bells:1,Added:80,Partial:false},
            "joint duration avoids charging another login");
        Check(joint.Stops[2].At==now+800 && joint.Stops[2].Seconds==60,"future venture remains a separate trip");
        Check(Build([Fleet(40,actor:"B"),Bell(10,hold:300)]).Stops.Single(s=>!s.Fleet).At==now+300,
            "joint visit respects the venture hold");

        history.Clear();
        Samples("ventures-switch","X",1,28,29,30);
        Samples("ventures-switch","Y",1,31);
        Check(Build([Bell(0)]).Project(1,now).Unmeasured==1,"too few comparable samples");
        Samples("ventures-switch","Y",1,31,32);
        Check(Build([Bell(0)]).Project(1,now) is {Added:30,Partial:false},"comparable median across characters");
        Check(Build([Bell(0,here:true)]).Project(1,now).Unmeasured==1,"different visit type cannot supply history");
        Check(Build([Bell(0),Bell(0)]).Project(1,now).Unmeasured==1,"different workload cannot supply history");
        Samples("ventures-switch","B",1,39,40,41);
        Check(Build([Bell(0)]).Project(1,now).Added==40,"exact history takes precedence");
        history.Clear();
        Samples("ventures-switch","X",1,10,12,13);
        Samples("ventures-switch","Y",1,300,400);
        Check(Build([Bell(0)]).Project(1,now).Unmeasured==1,"unreliable comparable times");
        Console.WriteLine($"PASS Workshop schedule · {checks} checks");
    }
}
