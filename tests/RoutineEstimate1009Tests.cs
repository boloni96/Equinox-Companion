using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Newtonsoft.Json;

internal static class RoutineEstimate1009Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Routine estimate · "+label);
            checks++;
        }
        var start=DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        long stamp=start.ToUnixTimeSeconds();
        var main=new TimedVisit("Ventures","main",10);
        var alt=new TimedVisit("Ventures","alt",2);
        var unknown=alt with{Units=0};
        var history=new Dictionary<string,VisitSample[]>();
        VisitHistory.Record(history,main,70,stamp-3);
        VisitHistory.Record(history,main,800,stamp-2);
        Check(VisitHistory.Typical(history,main,stamp)==(null,2),"two visits are still learning");
        VisitHistory.Record(history,main,50,stamp-1);
        Check(VisitHistory.Typical(history,main,stamp)==(70,3),"three visits use the median despite one long delay");
        var snapshot=new Dictionary<string,VisitSample[]>(history);
        VisitHistory.Record(history,main,81,stamp);
        Check(VisitHistory.Typical(history,main,stamp)==(75.5,4) &&
            VisitHistory.Typical(snapshot,main,stamp)==(70,3),"even median and detached save snapshot");
        var json=JsonConvert.SerializeObject(history,new JsonSerializerSettings{TypeNameHandling=TypeNameHandling.Objects});
        var saved=JsonConvert.DeserializeObject<Dictionary<string,VisitSample[]>>(json)!;
        Check(VisitHistory.Typical(saved,main,stamp)==(75.5,4),"learned times survive a local save and reload");
        Check(VisitHistory.Typical(saved,main with{Units=2},stamp).Count==0 &&
            VisitHistory.Typical(saved,main with{Id="alt"},stamp).Count==0 &&
            VisitHistory.Typical(saved,main with{Kind="Submarines"},stamp).Count==0,
            "separate workloads, characters and routines");
        Check(VisitHistory.Typical(saved,main,stamp-2)==(null,2) &&
            VisitHistory.Typical(saved,main,stamp+28*86400)==(null,1) &&
            VisitHistory.Typical(saved,main,stamp+28*86400+1)==(null,0),
            "ignore future samples and expire visits after 28 days");
        Check(!VisitHistory.Record(saved,unknown,30,stamp) &&
            !VisitHistory.Record(saved,main with{Id=""},30,stamp) &&
            new[]{4.99,1800.1,double.NaN,double.PositiveInfinity}.All(s=>!VisitHistory.Record(saved,main,s,stamp)) &&
            VisitHistory.Typical(saved,main,stamp).Count==4,"reject invalid timing and workload data");
        var bounded=new Dictionary<string,VisitSample[]>();
        for(int i=0;i<12;i++)VisitHistory.Record(bounded,main,5+i,stamp+i);
        Check(VisitHistory.Typical(bounded,main,stamp+12)==(12,9),"retain the nine most recent visits per workload");
        for(int i=1;i<=VisitHistory.MaxGroups;i++)
            VisitHistory.Record(bounded,alt with{Id=i.ToString()},1800,stamp+12+i);
        Check(bounded.Count==VisitHistory.MaxGroups && VisitHistory.Typical(bounded,main,stamp+2000).Count==0,
            "bound saved groups and evict the oldest");

        foreach(int seconds in new[]{35,40,45})VisitHistory.Record(history,alt,seconds,stamp);
        var route=new RoutineEstimate(start);
        route.Begin(main,start);
        Check(route.Forecast(history,[main,alt],stamp)==(115.5,2,4),"whole route uses both matching histories");
        route.Tick(start.AddSeconds(15),"Manual movement");
        route.Tick(start.AddSeconds(35),"Manual movement");
        Check(route.Active==15 && route.Breaks==20 && route.Pause=="Manual movement" &&
            route.Forecast(history,[main,alt],stamp+35).Seconds==100.5,"pause freezes progress and countdown");
        route.Tick(start.AddSeconds(40));
        route.Tick(start.AddSeconds(32),"Stale pause");
        Check(route.Active==15 && route.Breaks==25 && route.Pause=="","resume once and ignore older ticks");
        Check(route.Finish(history,start.AddSeconds(85),10) && route.Active==60 &&
            VisitHistory.Typical(history,main,stamp+85)==(70,5),"record only active seconds for the finished visit");
        route.Begin(alt,start.AddSeconds(85));
        route.Tick(start.AddSeconds(95));
        Check(route.Active==70 && route.Forecast(history,[alt],stamp+95)==(30,1,3),
            "the character switch counts and character 2/2 still has work remaining");
        route.Begin(alt,start.AddSeconds(95));
        route.Tick(start.AddSeconds(105));
        Check(route.Forecast(history,[alt],stamp+105).Seconds==20,"reopening the bell keeps the same visit");
        route.Tick(start.AddSeconds(135));
        Check(route.Forecast(history,[alt],stamp+135).Seconds==0 &&
            route.Forecast(history,[alt,main],stamp+135).Seconds==70,
            "an overdue visit cannot consume another character's time");
        Check(route.Finish(history,start.AddSeconds(135),2) && route.Current==null &&
            route.Forecast(history,[],stamp+135).Seconds==null,"no pending work estimate on return");
        route.Tick(start.AddSeconds(150));
        Check(route.Active==125 && route.Breaks==25,"return travel keeps elapsed time running");

        var retry=new RoutineEstimate(start);
        var fresh=new Dictionary<string,VisitSample[]>();
        retry.Begin(alt,start);
        Check(!retry.Finish(fresh,start.AddSeconds(90),0) && fresh.Count==0 &&
            retry.Forecast(fresh,[alt],stamp+90).Seconds==null,"a skipped stop teaches no pace");
        retry.Begin(alt,start.AddSeconds(90));
        Check(retry.Finish(fresh,start.AddSeconds(120),1) &&
            VisitHistory.Typical(fresh,alt with{Units=1},stamp+120).Count==1 &&
            VisitHistory.Typical(fresh,alt,stamp+120).Count==0,
            "retry learns only confirmed units under the actual workload");
        Check(!retry.Finish(fresh,start.AddSeconds(121),1) &&
            VisitHistory.Typical(fresh,alt with{Units=1},stamp+121).Count==1,
            "duplicate completion cannot teach twice");
        retry.Begin(main,start.AddSeconds(125));
        retry.Tick(start.AddSeconds(135));
        Check(retry.Forecast(fresh,[main,alt],stamp+135)==(350,0,0),
            "fallback projects per confirmed unit, excluding skip and between-visit delays");
        Check(retry.Forecast(fresh,[main,alt],stamp+135,80).Seconds==130 &&
            retry.Forecast(snapshot,[main],stamp+135,80).Seconds==60,
            "current local estimate takes precedence over run pace while exact history wins");
        Check(retry.Forecast(fresh,[main,unknown],stamp+135).Seconds==null &&
            new RoutineEstimate(start).Forecast(fresh,[main],stamp+135).Seconds==null,
            "unknown work prevents a partial forecast and a new run starts without prior live pace");
        retry.Discard();
        Check(retry.Current==null && !retry.Finish(fresh,start.AddSeconds(180),10) &&
            VisitHistory.Typical(fresh,main,stamp+180).Count==0,"discard an interrupted visit even if a late receipt arrives");
        retry.Begin(alt,start.AddSeconds(180));
        retry.Tick(start.AddSeconds(190));
        Check(retry.Active==190 && retry.VisitSeconds==10 && retry.Forecast(fresh,[alt],stamp+190).Seconds==50,
            "requeued work has a fresh timer while the run keeps elapsed time and successful pace");
        var live=new RoutineEstimate(start);
        live.Begin(main,start);
        live.Confirm("one",start.AddSeconds(30));
        live.Confirm("one",start.AddSeconds(35));
        Check(live.Confirmed==1 && live.ProjectVisit(2)==60 && live.ProjectVisit(10)==null,
            "collect and reassign count once and one receipt cannot multiply login time across ten retainers");
        live.Tick(start.AddSeconds(36),"Game activity");
        live.Tick(start.AddSeconds(46));
        live.Confirm("two",start.AddSeconds(50));
        Check(live.Confirmed==2 && live.ProjectVisit(10)==120 && live.ProjectVisit(2)==null,
            "second confirmation isolates pace after login and excludes pauses");
        Check(live.Finish(fresh,start.AddSeconds(60),live.Confirmed) &&
            VisitHistory.Typical(fresh,main with{Units=2},stamp+60).Count==1 && live.Confirmed==0,
            "collection-only visit can be learned without a fresh assignment");
        live.Confirm("late",start.AddSeconds(61));
        Check(live.Confirmed==0 && live.ProjectVisit(4)==null,"late receipt does not leak to the next stop");
        Console.WriteLine($"PASS Companion 1009 · {checks} routine timing checks");
    }
}
