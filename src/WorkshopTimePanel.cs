namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record WorkshopTimeView(WorkshopEstimate Clock,DateTimeOffset At,WorkshopCycle? Cycle,
        int ListId,string Group,WorkshopSplitProgress.GroupReading? All,
        WorkshopSchedulePolicy.Estimate? Current,WorkshopSchedulePolicy.Estimate? Total);
    private WorkshopTimeView? workshopTime;
    private WorkshopSchedulePolicy.Schedule? workshopSchedule;
    private DateTimeOffset scheduleRefresh;
    private (ulong Owner,string Pairing,FleetWatch? Fleet,string Ventures,long Revision) scheduleSource;

    private void ClearWorkshopTime()
    {
        workshopTime=null;
        workshopSchedule=null;
        scheduleSource=default;
    }

    private bool TimingSplit(WorkshopCycle cycle,WorkshopEstimate clock)=>
        clock.Kind=="Artisan" && cycle.Character==clock.Owner && workshopRejoin==null && artisanPause==null &&
        cycle is {Stage:BatchStage.Crafting,ListId:>0,UserPaused:false} && cycle.ReadyAt==default &&
        workshopSplit is {Preparing:true,Returning:false} run && ReferenceEquals(cycle.Queue,run.Queue) &&
        ReferenceEquals(run.Queue.Items,run.Source) && run.Queue.Completed==run.Done &&
        run.Group.Length>0 && cycle.Remaining.FirstOrDefault()?.WorkshopGroup==run.Group;

    // Called only after the framework thread has sampled a live list. Keep
    // roster reads and timing history out of the drawing and report paths.
    private void RefreshWorkshopTime(WorkshopEstimate clock,DateTimeOffset now)
    {
        if(clock.Pause!="" || clock.Kind is not ("Artisan" or "GBR"))
        {
            ClearWorkshopTime();
            return;
        }
        WorkshopSplitProgress.GroupReading? all=null;
        WorkshopCycle? cycle=null;
        string group="";
        if(workshopCycle is {} candidate && TimingSplit(candidate,clock))
        {
            all=WorkshopSplitProgress.GroupTime(candidate.ListId,candidate.Counts,clock,clock.Owner,candidate.LaterCrafts);
            if(all!=null){cycle=candidate;group=workshopSplit!.Group;}
        }

        var source=(clock.Owner,config.PairingKey,fleetWatch,ventureWatcher,ventureRevision);
        bool watching=fleetWatch!=null || ventureWatcher.Length>0;
        if(!watching || clock.ActiveEta is not >0 && all?.ActiveSeconds is not >0)
            workshopSchedule=null;
        else if(workshopSchedule==null || source!=scheduleSource || now>=scheduleRefresh)
        {
            scheduleSource=source;
            scheduleRefresh=now.AddSeconds(10);
            try
            {
                var warning=fleetWatch?.Warning;
                var plan=ReadWorkshopSchedule(now);
                workshopSchedule=WorkshopSchedulePolicy.Build(plan,config.VisitTimings??[],
                    warning?.Started==true ? warning.Remaining(now) : FleetStartWarning.Duration);
            }
            catch(Exception)
            {
                // A stale roster or malformed timing cannot invalidate live
                // progress, change the route, or discard the active pace.
                workshopSchedule=new([],true);
            }
        }
        WorkshopSchedulePolicy.Estimate? Project(double? active)=>active is >0
            ? workshopSchedule?.Project(active.Value,now.ToUnixTimeSeconds()):null;
        workshopTime=new(clock,now,cycle,cycle?.ListId??0,group,all,Project(clock.ActiveEta),Project(all?.ActiveSeconds));
    }

    private WorkshopTimeView? ReadWorkshopTime()
    {
        var view=workshopTime;
        if(view==null || view.Clock!=workshopClock || view.Clock.Pause!="" ||
            view.Clock.Owner!=Player.ContentId || DateTimeOffset.UtcNow-view.At>TimeSpan.FromSeconds(8))return null;
        if(view.Cycle is {} cycle && (cycle!=workshopCycle || cycle.ListId!=view.ListId ||
            workshopSplit?.Group!=view.Group || !TimingSplit(cycle,view.Clock)))return null;
        if(workshopSchedule!=null && (fleetWatch!=scheduleSource.Fleet || ventureWatcher!=scheduleSource.Ventures ||
            config.PairingKey!=scheduleSource.Pairing))return null;
        return view;
    }

    private object? WorkshopTimeReport()
    {
        if(ReadWorkshopTime() is not {All:{} all} view)return null;
        return new {view.At,view.Group,view.ListId,view.Cycle!.LaterCrafts,all.Left,all.ActiveSeconds,
            current=view.Current,groupEstimate=view.Total};
    }

    private static string WorkshopTimeText(double? active,WorkshopSchedulePolicy.Estimate? estimate)
    {
        if(active==null)return "Learning pace";
        if(active<=0)return "Finishing…";
        double seconds=estimate?.Seconds??active.Value;
        if(seconds>=3600)seconds=Math.Ceiling(seconds/60)*60;
        return "~"+WorkshopEstimate.Duration(seconds,true)+(estimate?.Partial==true?"*":"");
    }

    private static string WorkshopVisitDetail(WorkshopSchedulePolicy.Estimate? estimate,DateTimeOffset sample)
    {
        if(estimate==null)return "";
        if(estimate is {Fleets:0,Bells:0,Incomplete:false})return "\nNo recorded visits due before this finishes.";
        string text=$"\nScheduled visits · {estimate.Fleets} FC · {estimate.Bells} bell";
        if(estimate.Added>0)text+=" · +"+WorkshopEstimate.Duration(estimate.Added);
        if(estimate.Partial)
        {
            text+="\n* Partial time";
            if(estimate.Unmeasured>0)text+=$" · learning duration for {estimate.Unmeasured} visits";
            if(estimate.Incomplete)text+=" · some timers unavailable";
        }
        else if(estimate.Seconds<31536000)
            text+="\nWith visits · ~"+WorkshopEstimate.Duration(estimate.Seconds)+" · "+DisplayTime.Local(sample.AddSeconds(estimate.Seconds));
        return text;
    }

    private static string WorkshopGroupLine(WorkshopTimeView view)=>
        $"{view.Group} · all loads · {view.All!.Left:N0} crafts left · "+WorkshopTimeText(view.All.ActiveSeconds,view.Total);

    private static string WorkshopGroupDetail(WorkshopTimeView view)
    {
        string text=WorkshopGroupLine(view);
        if(view.All?.ActiveSeconds is >0 and <31536000)
        {
            double seconds=view.All.ActiveSeconds.Value;
            text+="\nCrafting alone · ~"+WorkshopEstimate.Duration(seconds)+" · "+DisplayTime.Local(view.At.AddSeconds(seconds));
        }
        return text+WorkshopVisitDetail(view.Total,view.At)+
            "\nUses this load’s crafting pace. Excludes storage, gathering, purchases and turn-ins.";
    }
}
