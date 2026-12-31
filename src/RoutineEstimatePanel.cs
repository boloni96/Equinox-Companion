namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Work is sampled on the framework thread. Drawing uses only the cached
    // text, including during a logout, and never reads the workshop or bell.
    private void TickRoutineEstimates(DateTimeOffset now)
    {
        if(ventureRun is {Clock:{} ventures} run)
        {
            ventures.Tick(now,run.Stage==VStage.WaitFleet?"Submarines":
                run.SteeringSince!=default?"Manual movement":run.TimingHold);
            if(now>=ventures.Refresh)ReadVentureTimer(run,ventures,now);
        }
        if((fleetTour?.Clock??fleetRun?.Clock) is {} fleet)
        {
            fleet.Tick(now,VentureWithFleet?"Ventures":fleetRun?.TimingHold??fleetTour?.TimingHold??"");
            if(now>=fleet.Refresh)ReadFleetTimer(fleet,now);
        }
    }

    private void ReadVentureTimer(VRun run,RoutineEstimate clock,DateTimeOffset now)
    {
        clock.Refresh=now.AddSeconds(1);
        long stamp=now.ToUnixTimeSeconds();
        var pending=new List<TimedVisit>();
        foreach(var c in run.Stops)
        {
            if(pending.Count==0 && clock.Current is {} started){pending.Add(started);continue;}
            var mode=run.Request.AtBell?"bell":run.Request.Joint?"joint":
                pending.Count==0 && c.ContentId==run.Owner.ToString()?"here":"switch";
            int due=VSnapshot(c.Id)?.Rows.Count(r=>r.Job>0 && VOrder(VK(c.Id,r)) is {Enabled:true} order &&
                (r.Task==0?order.Mode!=VentureMode.Collect:r.Return>0 && r.Return<=stamp))??0;
            var visit=new TimedVisit("ventures-"+mode,c.Id,due);
            if(pending.Count==0)
            {
                run.StartingSkipped=run.Skipped;
                clock.Begin(visit,now);
            }
            pending.Add(visit);
        }
        if(pending.Count>0 && run.BellTotal>0)pending[0]=pending[0] with{Units=run.BellTotal};
        ReadVisitTimer(clock,now,pending,"character",run.Returning?"Returning":"",clock.ProjectVisit(run.BellTotal));
    }

    private void ReadFleetTimer(RoutineEstimate clock,DateTimeOffset now)
    {
        clock.Refresh=now.AddSeconds(1);
        var pending=new List<TimedVisit>();
        var run=fleetRun;
        var tour=fleetTour;
        long stamp=now.ToUnixTimeSeconds();
        if(tour!=null)
        {
            // Use the tour's current index without starting a cache rebuild.
            var index=tour.TimingIndex;
            int Due(string fc)=>RecordedTourTimers(tour.WorkshopTimers,index,fc,now,prune:false).Values.Count(t=>
                tour.CatchingUp?SubmarineVoyagePolicy.ReturnedDuringRound(tour.StartedAt,stamp,t):t<=stamp);
            var seen=new HashSet<string>();
            foreach(var c in tour.Stops)
            {
                bool current=pending.Count==0 && (run!=null || tour.Switching.Length>0);
                if(seen.Contains(c.FcId) || !current && tour.FinishedCompanies.Contains(c.FcId))continue;
                if(current && clock.Current is {} started){seen.Add(c.FcId);pending.Add(started);continue;}
                int due=Due(c.FcId);
                if(!current && due==0 && !(config.AutoRegisterSubmarines && !tour.CatchingUp &&
                    index?.NextRegistrationCost(c.FcId)!=null && FleetOperator(c).Registration))continue;
                seen.Add(c.FcId);
                bool here=pending.Count==0 && tour.Switching.Length==0 && c.ContentId==Player.ContentId.ToString();
                var visit=new TimedVisit(here?"fleet-here":"fleet-switch",c.FcId,due);
                if(current)clock.Begin(visit,now);
                pending.Add(visit);
            }
        }
        else if(run!=null)
        {
            if(clock.Current==null)clock.Begin(new(run.Only!=null?"one-sub":"one-fleet",run.Fc,
                run.Only!=null?1:run.RoundSize),now);
            if(clock.Current is {} direct)pending.Add(direct);
        }
        // Live supply planning knows the true size of this workshop round.
        // Waypoints, collected reports and unconfirmed departures earn no time.
        double? local=null;
        if(run!=null && pending.Count>0 && run.RoundSize>0)
        {
            pending[0]=pending[0] with{Units=run.RoundSize};
            if(!run.HadSkippedVessel)local=clock.ProjectVisit(run.RoundSize);
        }
        string state=tour?.Returning==true?"Returning":pending.Count==0?"Checking returns":
            pending.Count==1 && run is {Step:FleetStep.Closing} or {FinalDeposit:true}?"Finishing":"";
        ReadVisitTimer(clock,now,pending,"FC",state,local);
    }

    private void ReadVisitTimer(RoutineEstimate clock,DateTimeOffset now,List<TimedVisit> pending,
        string unit,string state,double? local)
    {
        clock.Refresh=now.AddSeconds(1);
        var forecast=clock.Forecast(config.VisitTimings??=new(),pending,now.ToUnixTimeSeconds(),local);
        string elapsed=WorkshopEstimate.Duration(Math.Floor(clock.Active),true);
        string left=$"{pending.Count} {unit}"+(pending.Count==1?"":"s")+" left";
        string line=state!=""?state:left;
        string time=clock.Pause!=""?"Paused":state!=""?"":forecast.Seconds switch
        {
            null=>"Learning pace",<=0=>"Updating estimate",{} eta=>"~"+WorkshopEstimate.Duration(eta,true)+" left"
        };
        string tip=$"{line} · {elapsed} active · {WorkshopEstimate.Duration(clock.Breaks,true)} paused";
        if(clock.Pause!="")tip+="\nPaused · "+clock.Pause;
        if(state=="")
        {
            if(forecast.Seconds is >0 and <31536000 && clock.Pause=="")
                tip+="\nEstimated end of visits · "+DisplayTime.Local(now.AddSeconds(forecast.Seconds.Value))+" (before the trip home)";
            tip+=$"\nRecent history matches {forecast.Matched}/{pending.Count} visits directly and {clock.ComparableVisits} by trip type and workload. Other visits use this run’s pace.";
            if(pending.Count>0 && pending[0].Units>0)
                tip+=$"\nCurrent visit · {forecast.Samples} matching samples. The median applies from {VisitHistory.Minimum} onward.";
        }
        string active=elapsed+" active";
        clock.Reading=(line,time==""?active:time,tip,time==""?"":active);
    }
}
