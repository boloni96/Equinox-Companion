namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Target includes whatever GBR counted at launch. Requested is only
    // the extra amount on this load, including any shared order adjustment.
    private sealed record SplitLiveRow(uint Item,string Name,long Have,long Goal,long Requested)
    {
        internal long Left=>Math.Max(0L,Goal-Have);
        internal long RequestLeft=>Math.Min(Requested,Left);
    }

    private sealed record SplitLiveSample(SplitLiveRow[] Rows,DateTimeOffset At,bool Combined,
        double? ActiveEta,string Learning,bool BagsOnly)
    {
        internal long Goal {get;}=Rows.Sum(r=>r.Goal);
        internal long Have {get;}=Rows.Sum(r=>Math.Min(r.Goal,r.Have));
        internal long Left=>Goal-Have;
        internal long Requested {get;}=Rows.Sum(r=>r.Requested);
        internal long RequestLeft {get;}=Rows.Sum(r=>r.RequestLeft);
    }

    // Reuse the framework timer's completed, validated scan. No second
    // inventory read, GBR reflection or Allagan Tools calls on the draw path.
    private void PublishSplitLiveCounts(TimerRead scan,WorkshopEstimate clock,DateTimeOffset now)
    {
        if(scan.Split is not {} session || session!=splitGatherSession)return;
        session.Live=null;
        if(session.List is not {} list || clock.Owner!=session.Owner || clock.Kind!="GBR" ||
            clock.Pause.Length!=0 || scan.Fallback!=null ||
            !ReferenceEquals(session.Manager,scan.Manager) || !scan.Primary.Matches(session.Targets))return;
        // Keep showing the measured bag increase if GBR cannot verify
        // retainer counts. This estimate is never a completion receipt.
        bool local=scan.Saved || scan.BagsOnly;
        var rows=new SplitLiveRow[list.Materials.Length];
        for(int i=0;i<rows.Length;i++)
        {
            var material=list.Materials[i];
            var source=material.Source;
            if(!scan.Bags.TryGetValue(source.ItemId,out long bags) || bags<0)return;
            long have=local?bags:bags+scan.Retained.GetValueOrDefault(source.ItemId);
            long goal=local?(long)session.InitialBags.GetValueOrDefault(source.ItemId)+source.Quantity:material.Target;
            rows[i]=new(source.ItemId,source.Name,have,goal,source.Quantity);
        }
        // The rate belongs to the full primary list. Other enabled items
        // contribute to that rate but never to this load's displayed totals.
        session.Live=new(rows,now,session.Run.Combined,local?null:clock.ActiveEta,local?"Bag changes only":clock.Learning,local);
    }

    private SplitLiveSample? ReadSplitLiveCounts()
    {
        if(splitGatherSession is not {Live:{} live} session || workshopSplit is not {Gathering:true} ||
            !Player.IsLoaded || Player.ContentId!=session.Owner || session.StoppedAt!=default ||
            gatherStorageTrip?.Owner==session.Owner || config.FleetGatherResumeCharacter==session.Owner ||
            workshopClock is not {Kind:"GBR",Pause:""} clock || clock.Owner!=session.Owner ||
            workshopOtherList || DateTimeOffset.UtcNow-live.At>TimeSpan.FromSeconds(6))return null;
        return live;
    }
}
