using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class WorkflowTimer1042Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why){
            if(!ok)throw new InvalidOperationException("Activity timer · "+why);
            checks++;
        }
        var zero=DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var clock=new WorkflowClock(zero,"route");
        void Leg(int second,int done,string stage,string pause="",int total=4,bool skip=false)=>
            clock.Sample(zero.AddSeconds(second),"Delivery",pause,done,total,"leg",stage,skip);
        Leg(0,0,"Outbound","Waiting for second client");
        Leg(30,0,"Outbound");
        Check(clock.Active==0 && clock.Breaks==30 && clock.Left==null,"waiting on ALT");
        Leg(70,1,"Handoff");
        Check(clock.Active==40 && clock.Left==120 && clock.Reading?.Units=="Handoff","one confirmed leg");
        Leg(80,1,"Handoff","Checking both inventories");
        Leg(140,1,"Handoff","Checking both inventories");
        Check(clock.Left==110 && clock.Breaks==90 && clock.Reading?.Time=="Paused","pause freezes ETA");
        Leg(142,1,"Handoff");
        Leg(152,2,"Return");
        Check(clock.Active==60 && clock.Breaks==92 && clock.Left==60,"automatic return leg");
        Leg(155,2,"Return",total:5);
        Check(clock.Left==87 && clock.Active==63,"unloading adds a leg without resetting time");
        Leg(145,0,"Old");
        Check(clock.Phase=="Return" && clock.Done==2,"older sample");
        Leg(160,3,"Return",total:5,skip:true);
        Check(clock.Left==60,"skipped stop cannot teach pace");
        Leg(200,5,"Return",total:5);
        Check(clock.Left==null && clock.Active==108,"finished");
        var late=new WorkflowClock(zero,"late");
        late.Sample(zero,"Delivery","",3,7);
        late.Sample(zero.AddSeconds(5),"Delivery","",3,7);
        Check(late.Left==null && late.Active==5,"joining a run does not invent three times");
        var open=new WorkflowClock(zero,null);
        open.Sample(zero,"Travel");
        open.Sample(zero.AddSeconds(45),"Travel");
        Check(open.Left==null && open.Reading?.Time=="45s active","unbounded activity shows elapsed only");
        var history=new Dictionary<string,VisitSample[]>();
        long now=zero.ToUnixTimeSeconds();
        void Add(string owner,params int[] seconds){
            foreach(int s in seconds)VisitHistory.Record(history,new("fleet-switch",owner,1),s,now);
        }
        var visit=new TimedVisit("fleet-switch","new",1);
        var timer=new RoutineEstimate(zero);
        Add("A",92,91,93,92,90);
        Check(timer.Forecast(history,[visit],now).Seconds==null,"one busy FC cannot supply pooled pace");
        Add("B",88,91,1230);
        var estimate=timer.Forecast(history,[visit],now);
        Check(estimate.Seconds==91.5 && timer.ComparableVisits==1 && estimate.Matched==0,"robust comparable estimate");
        Check(timer.Forecast(history,[visit with {Kind="fleet-here"}],now).Seconds==null &&
            timer.Forecast(history,[visit with {Units=2}],now).Seconds==null,"never mix trip types or quantities");
        Check(timer.Forecast(history,[visit],now,75).Seconds==75,"live observation before pooled pace");
        Add("new",105,110,115);
        Check(timer.Forecast(history,[visit],now,75).Seconds==110 && timer.ComparableVisits==0,"own median first");
        Check(timer.Forecast(history,[visit],now+28*86400+1).Seconds==null,"expiry");
        history.Clear();Add("A",20,30,40);Add("B",100,140,160);
        Check(timer.Forecast(history,[visit],now).Seconds==null,"unstable comparison stays unknown");
        Console.WriteLine($"Workflow timers 1042 · {checks} checks passed");
    }
}
