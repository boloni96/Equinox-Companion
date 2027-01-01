namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Only exists on the pause that interrupted a running Companion list.
    // A saved queue or an idle Lists stop alone cannot authorize recovery.
    private sealed record PausedWorkshopCraft(WorkshopCycle Cycle,SplitWorkshopRun? Split,int ListId,
        WorkshopReconnectPolicy Guard,WorkshopBatchCheckpoint? Prior,int Reserve);

    private bool TryReplanWorkshopHandoff(ArtisanPause pause,ArtisanActivity state,DateTimeOffset now,string issue,bool waiting)
    {
        if(pause.Workshop is not {} held || !ReferenceEquals(artisanPause,pause) ||
            !ReferenceEquals(workshopCycle,held.Cycle) || !ReferenceEquals(workshopSplit,held.Split) ||
            pause.KeepPaused || !pause.CrossedLogin || !pause.Confirmed || state.List || state.Repeat ||
            !state.StopRequested)return false;
        var cycle=held.Cycle;
        var q=cycle.Queue;
        bool same=cycle is {Stage:BatchStage.Crafting,UserPaused:false,FollowUp:WorkshopBatchFollowUp.Artisan} &&
            cycle.ListId==held.ListId && cycle.Character==pause.Owner && cycle.Quality==workshopWithdrawQuality &&
            held.Reserve==workshopBatchReserve && ReferenceEquals(q.BatchCheckpoint,held.Prior) &&
            q.SplitPause==null && WorkshopQueueBook.CanSwitch(q) && held.Prior is not {VerifyFrames:true} &&
            held.Prior is not {SplitReturning:true};
        if(!same || Player.CurrentWorld.RowId!=cycle.World || Player.HomeWorld.RowId!=cycle.World ||
            !config.EnableWorkshop || !config.EnableRetriever || !config.WorkshopDepositParts ||
            workshopJourney!=null || WorkshopInProgress || Reconnecting(q))return false;
        // If the list changed during our return, let that trip settle first.
        // Never launch another journey on top of a pending estate transition.
        if(waiting)return pause.Return is {Active:true};
        if(pause.Return is {Active:true} trip)
        {
            if(!OwnFleetWorkshop() || trip.Walk.Length>0 && !trip.OwnsWalk(independentNavigationRun,independentGoal))
                return false;
            EndArtisanMovement(pause,"Back in the workshop · checking inventory");
        }
        if(pause.ReplanDeadline==default)pause.ReplanDeadline=now.AddSeconds(45);
        if(FrameCompany()==0 || !FleetBagsLoaded() || StorageOperationsPending() || retrievalCatalog==null ||
            VisibleFollowAddon("RecipeNote") || ArtisanRead("IsBusy"))
        {
            artisanStatus="Waiting for workshop inventory and Artisan after the character switch";
            return now<pause.ReplanDeadline;
        }
        var fc=FrameCompany();
        bool verified=held.Guard.Matches(WorkshopSaved(),Player.ContentId,cycle.World,fc) &&
            (held.Split==null || held.Split.Matches(q,Player.ContentId,fc,cycle.World));
        if(!state.CanReplanWorkshop(pause.Task,pause.Confirmed,pause.CrossedLogin,pause.KeepPaused,
            same,pause.SameOrClearedSelection(),verified) || GatherBuddyLoaded() && AutoGatherEnabled())return false;

        // Freeze the interrupted load before giving up either controller.
        // The ordinary resume path checks complete outputs and subtracts live
        // inventory before creating any new work. Never replay the old index.
        RememberWorkshopBatch();
        if(q.BatchCheckpoint is not {Stage:"Crafting",VerifyFrames:false,SplitReturning:false} saved ||
            ReferenceEquals(saved,held.Prior) || saved.ListId!=held.ListId || saved.Outputs.Length==0 ||
            !saved.Matches(q,Player.ContentId,cycle.World,fc) || saved.SplitThroughGroup!=q.SplitThroughGroup)
            return false;
        artisanPause=null;
        workshopCycle=null;
        workshopSplit=null;
        artisanNext=default;
        try
        {
            ReleaseIdleWorkshopStop(q,state,pause);
            RecordTravelPrompt("Workshop inventory recovery",new{issue,saved.ListId,saved.ListPosition,
                saved.Start,saved.End,saved.SplitPreparation,saved.SplitWaves,saved.SplitThroughGroup});
            ResumeWorkshopBatch(q,saved,null);
            if(workshopSplit is {} restored && held.Split is {} prior)
                restored.Gc=prior.Gc;
            if(workshopCycle!=null || workshopSplit!=null)
                ArtisanNotice("Workshop resumed after the character switch · checking remaining crafts from inventory.");
            else ArtisanNotice(workshopStatus);
        }
        catch(Exception e)
        {
            workshopStatus="Workshop recovery · "+e.Message;
            NoteWorkshopResumeFailure(q,saved,e.Message,"Artisan return");
            ArtisanNotice(workshopStatus);
        }
        return true;
    }
}
