namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private object? workshopPreparationScope;
    private WorkshopQueueSave? lastWorkshopResumeQueue;
    private object? lastWorkshopResumeFailure;

    // Keep the click-time evidence even if the main status is replaced, a
    // checkpoint is cleared, or the travel history rolls over before export.
    private void NoteWorkshopResumeFailure(WorkshopQueueSave q,WorkshopBatchCheckpoint? saved,string reason,
        string action,bool recoverAll=false,bool stopAtEnd=false)
    {
        try
        {
            var detail=new{at=DateTimeOffset.UtcNow,action,reason,q.Character,q.Name,q.Completed,
                group=WorkshopPolicy.Next(q)?.WorkshopGroup,savedStage=saved?.Stage,recoverAll,stopAtEnd,
                savedId=saved?.ListId,savedPosition=saved?.ListPosition,
                savedCount=saved?.Counts?.Sum(x=>(long)x),
                splitList=splitGatherSession?.Run.GeneratedName,queueList=workshopGatherOwner?.Session.Run.GeneratedName,
                artisan=CaptureDiagnosticState("Artisan handoff",ArtisanHandoffSnapshot)};
            lastWorkshopResumeFailure=detail;
            lastWorkshopResumeQueue=q;
            RecordTravelPrompt("Workshop resume blocked",detail);
        }
        catch(Exception error){Log.Debug(error,"Workshop resume details unavailable");}
    }

    private object? WorkshopSealReport()
    {
        // Copy effective group quantities now. An export may finish while
        // another character purchases stock or refreshes a shared request.
        var plan=workshopHelp;
        if(plan==null && workshopPreparation==null)return null;
        return new {
            prepared=workshopPreparation==null?null:workshopPreparationScope,
            allocated=workshopPreparation?.Rows.Where(r=>VentureMaterialPolicy.UnitSeals(r.ItemId)>0)
                .Select(r=>new {r.ItemId,r.Name,r.Required,r.Bags,r.Retainers,r.Available,r.Missing}).ToArray(),
            shared=plan==null?null:new {
                plan.OwnerName,plan.Queue,plan.At,plan.Projects,plan.Issue,
                materials=plan.Rows.Where(r=>VentureMaterialPolicy.UnitSeals(r.Item)>0)
                    .Select(r=>new {r.Item,r.Name,r.Bags,r.Stored,r.Missing,left=plan.Remaining(r.Item)}).ToArray(),
                orders=plan.Orders.ToArray(),
                outstanding=plan.ValidOrders()?WorkshopPurchaseOrders.Offers(plan.SealNeeds(),plan.Orders,false).ToArray():null}
        };
    }

    // A retainer or fleet handoff can put a different character on screen.
    // Snapshot the owning queue and cached progress, without polling GBR,
    // Artisan or the visiting character's bags on the export path.
    private static object? SplitPauseReport(WorkshopQueueSave q)
    {
        if(q.SplitPause is not {} s)return null;
        return new {s.Group,s.Stage,s.Automatic,s.Through,s.StopAfter,s.Completed,s.Waves,s.AheadLoads,
            s.Quality,s.Reserve,s.WaveLimit,s.TurnLimit,s.Ahead,s.Gathering};
    }

    private object? SplitRecoveryReport()
    {
        var run=workshopSplit;
        var pending=workshopRejoin;
        var q=run?.Queue ?? pending?.Guard.Queue;
        q??=workshopGatherOwner?.Queue;
        if(q==null && config.FleetGatherResumeCharacter!=0)
            q=config.WorkshopQueues.FirstOrDefault(x=>x.Character==config.FleetGatherResumeCharacter);
        if(q==null)q=config.WorkshopQueues.FirstOrDefault(x=>x.Character==Player.ContentId &&
            (x.SplitPause!=null || x.BatchCheckpoint?.SplitRun==true));
        q??=lastWorkshopResumeQueue;
        if(q==null)return null;
        var saved=q.BatchCheckpoint;
        var capture=splitGatherSession?.Owner==q.Character ? splitGatherSession : null;
        return new {
            q.Name,q.Character,q.World,q.Completed,total=q.Items.Sum(x=>(long)x.Quantity),
            q.SplitThroughGroup,q.SplitGcVisit,
            lastResumeFailure=lastWorkshopResumeFailure,
            wholeQueueList=workshopGatherOwner?.Session.Run.GeneratedName,
            active=run!=null, rejoining=pending!=null, paused=run==null?SplitPauseReport(q):null,
            gatherBookmark=q.SplitPause?.PendingList, following=capture?.Run.GeneratedName,
            handedOff=config.FleetGatherResumeCharacter==q.Character,
            stage=run==null?null:SplitProgress(run), group=run?.Group,automatic=run?.Automatic,
            stopAfter=run?.StopAfter, waves=run?.Waves, aheadLoads=run?.AheadLoads,
            estimatedCraftingLoads=run is {Preparing:true}?run.EstimatedLoads:null,
            craftingTime=run is {Preparing:true}?WorkshopTimeReport():null,
            awaitingPurchases=run?.AwaitingPurchases, purchaseNote=run?.PurchaseNote,
            gcVisit=run?.Gc.Active,gcNote=run?.Gc.Note,
            checkpoint=saved?.SplitRun==true?new {saved.Stage,saved.Start,saved.End,saved.Completed,
                saved.SplitThroughGroup,saved.SplitWaves,saved.SplitEstimatedLoads,saved.SplitLaterCrafts,saved.SplitAheadLoads,
                saved.ListId,saved.ListPosition,saved.VerifyFrames}:null,
            gathering=capture==null?null:new {targets=capture.Targets.Select(t=>new {t.Id,t.Goal,t.Count}).ToArray(),
                left=capture.Live?.Left,sample=capture.Live?.At,restarts=capture.Recovery.Attempts,
                recovery=capture.RecoveryStatus}
        };
    }
}
