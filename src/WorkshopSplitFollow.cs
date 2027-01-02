namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private void TrackSplitGather(SplitWorkshopRun run)
    {
        run.Gathering=run.Gathered=true;
        if(splitGatherSession is {} session && run.Automatic)
        {
            session.Guard=new(run.Queue,run.World,run.Company);
            session.Quality=workshopWithdrawQuality;
            session.Reserve=workshopBatchReserve;
            session.KeepOthers=config.KeepEnabledGatherLists;
        }
        // The active list can outlive the game plugin and its in-memory session.
        // Persist a resume button only. Loading the queue never starts anything.
        try{RememberStoppedSplit(run,tracking:true);}
        catch(Exception e){Log.Debug(e,"Could not bookmark the running workshop list");}
    }

    private bool ResumeActiveWorkshopList(WorkshopSplitPause? saved)
    {
        if(saved is not {Tracking:true,PendingList.Length:>0,LiveGoals.Count:>0} ||
            !GatherBuddyLoaded() || GatherRuntime() is not {} runtime)return false;
        return !GatherListStart.PreviousOrdersRestored(SplitGatherManager(runtime),saved.PendingList,saved.OtherOrders);
    }

    // Legacy loads have no saved target vector. Use the current group's gross
    // recipe tree, since a finished ingredient can have zero live shortage.
    // Do not count the running workshop list as a separate user request.
    private Dictionary<uint,int> LegacySplitScope(SplitWorkshopRun run)
    {
        if(retrievalCatalog==null)throw new InvalidOperationException("Wait for the workshop recipes to load.");
        var phase=ReadWorkshopPhase();
        var window=WorkshopBatchPolicy.Window(run.Queue,WeeklyItem,phase);
        if(window.GroupLength==0 || window.Remaining[0].WorkshopGroup!=run.Group)
            throw new InvalidOperationException("Check the active group before following GBR.");
        var supplies=WorkshopLivePolicy.Supplies(window.Remaining,window.GroupLength,retrievalCatalog.Projects,phase);
        var all=WorkshopBatchPolicy.Prepare(supplies.SelectMany(rows=>rows),0,[],[],[],RetrievalRecipes(),true);
        return WorkshopGatherList.WithBuffer(all.Plan,run.Queue.MaterialBufferPercent).Missing
            .GroupBy(r=>r.ItemId).ToDictionary(g=>g.Key,g=>g.Sum(r=>r.Quantity));
    }

    private void FollowSplitGather(SplitWorkshopRun run,WorkshopSplitPause? saved,bool running)
    {
        var q=run.Queue;
        if(!Player.IsLoaded || q.Character==0 || run.World==0 || run.Company==0 ||
            Player.CurrentWorld.RowId!=run.World || q.World!=0 && q.World!=run.World ||
            !run.Matches(WorkshopSaved(),Player.ContentId,FrameCompany(),Player.CurrentWorld.RowId) ||
            saved!=null && (!saved.Gathering || !saved.Matches(q,Player.ContentId,run.World,run.Company)))
            throw new InvalidOperationException("Check the original crafter, FC, group and home world. GBR unchanged.");
        if(running && workshopGatherOwner is {} standalone && ReferenceEquals(standalone.Queue,q))
            throw new InvalidOperationException("GBR is gathering for the whole queue. Pause it after this node, then start Big Split for "+run.Group+".");
        if(splitGatherSession!=null || workshopGatherOwner!=null || gatherStorageTrip!=null ||
            gcGatherRun!=null || gcCraftRun!=null || config.FleetGatherResumeCharacter!=0 ||
            GcRequestTurnInBusy || GcCapturePending || GcDeliveryActive || artisanPause!=null ||
            ArtisanInstalled() && ReadArtisan().Task!=ArtisanTask.None ||
            !FleetBagsLoaded() || StorageOperationsPending() || !GatherBuddyLoaded() ||
            GatherRuntime() is not {} runtime || TemporaryGatheringWork()!=null)
            throw new InvalidOperationException("Wait for inventory, storage and other jobs to settle, then resume. Leave GBR running.");
        var manager=SplitGatherManager(runtime);
        var legacy=saved is not {LiveGoals.Count:>0}?LegacySplitScope(run):null;
        var binding=GatherListStart.AttachWorkshop(manager,saved,run.Group,q.Name,legacy?.Keys.ToHashSet());
        var owned=binding.Run;
        var goals=owned.Verify(manager);
        var count=GatherEstimateReader.LiveCounter(runtime.Assembly.GetType("GatherBuddy.AutoGather.Extensions.GatherableExtensions"));
        if(count==null){
            var retainers=WorkshopGatherRetainers(true,out bool verified);
            if(!verified)throw new InvalidOperationException("Wait for GBR retainer counts before resuming. Gathering unchanged.");
            count=row=>(long)WorkshopGatherBagCount(row.Id)+(row.Count?retainers?.Invoke(row.Id)??0u:0u);
        }

        var other=owned.PreviousOrders;
        var materials=new List<WorkshopGatherList.Material>();
        bool complete=true;
        foreach(var row in goals)
        {
            long held=count(row);
            if(held<0)throw new InvalidOperationException("Wait for GatherBuddy stock counts.");
            int remaining=checked((int)Math.Max(0L,row.Goal-held));
            if(remaining>0)complete=false;
            if(other.GetValueOrDefault(row.Id)>=row.Goal)continue;
            if(legacy!=null && remaining>legacy.GetValueOrDefault(row.Id))
                throw new InvalidOperationException("The running GBR target exceeds this group's needs. Gathering unchanged.");
            materials.Add(new(new RetrievalEntry(row.Id,SearchItemName(row.Id),remaining),checked((int)row.Goal),false));
        }
        if(saved!=null)RestoreStoppedSplit(run,saved,attaching:true);
        else run.Waves=binding.Load-1;
        if(legacy!=null)run.ReplanOnReturn=true;
        if(run.Automatic)CaptureSplitGather(run,materials.Select(x=>x.Source).ToArray(),other);
        run.Resuming=null;
        var session=new SplitGatherSession(q.Character,owned,manager,goals){
            InitialBags=RetrievalBagTotals(quality:RetrievalQuality.NqOnly),
            List=new WorkshopGatherList(true,materials.ToArray(),[])};
        owned.Verify(SplitGatherManager(runtime));
        if(AutoGatherEnabled()!=running || Player.ContentId!=q.Character || TemporaryGatheringWork()!=null)
            throw new InvalidOperationException("GBR or the character changed. Recheck the current load.");
        if(run.Automatic && WorkshopStartArtisan(q,userStart:true) is {List:true} or {Repeat:true})
            throw new InvalidOperationException("Finish the current Artisan task first. Leave the matching GBR list running.");
        // Only an explicitly resumed, idle saved list may need the on switch.
        // No pause, toggle, import or target rewrite when GBR is already on.
        if(!running && !complete){
            var busy=Pi.GetIpcSubscriber<bool>(GatherBuddyIpc+"Automation.IsBusy");
            if(gatherHandoff.Holding || busy.HasFunction && busy.InvokeFunc())
                throw new InvalidOperationException("Wait for the current interaction to finish before restarting.");
            EnableAutoGather(true);
            if(!AutoGatherEnabled())throw new InvalidOperationException("GBR has not confirmed the restart.");
        }
        stoppedWorkshopLists.Remove(q);
        splitGatherSession=session;
        workshopSplit=run;
        TrackSplitGather(run);
        int removed=GatherListStart.PruneWorkshopCopies(manager,owned,binding.Title);
        string label=owned.GeneratedName.Length>0?owned.GeneratedName:binding.Title;
        workshopStatus=workshopGatherNotice="Following GBR · "+label+(removed>0?$" · {removed} old copies removed":"");
        PrintEquinox(workshopStatus);
    }
}
