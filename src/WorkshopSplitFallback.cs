using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private void CaptureSplitGather(SplitWorkshopRun run,RetrievalEntry[] request,
        IReadOnlyDictionary<uint,uint>? other)
    {
        // Unrelated primary orders can also gain stock while this list is
        // enabled. Only exclusive workshop gains are eligible for entrusting.
        run.LoadLimits=request.Where(e=>e.Quantity>0 && (other?.GetValueOrDefault(e.ItemId)??0)==0)
            .ToDictionary(e=>e.ItemId,e=>e.Quantity);
        run.BeforeGather=WorkshopMaterialReturn.Snapshot(
            run.LoadLimits.Keys.Select(id=>new WorkshopMaterialFloor(id,0,0)).ToArray(),SplitGatherBags());
    }

    // No project, Artisan list or turn-in is created for a gathering load.
    // A saved idle checkpoint stays on the real queue until it can resume.
    private bool HandleSplitPurchases(SplitWorkshopRun run,SplitRead read)
    {
        var q=run.Queue;
        var purchases=read.Purchases!;
        if(!config.EnableRetriever || !config.EnableWorkshop || !config.WorkshopDepositParts ||
            !config.WorkshopEntrustLeftovers || run.Deferred is {} prior && prior.Quality!=workshopWithdrawQuality)
            throw new InvalidOperationException("Check workshop storage, settings and quality before continuing.");
        if(purchases.BlockingTypes==0)
        {
            run.AwaitingPurchases=false;
            run.PurchaseNote="";
            run.AheadRemaining=long.MaxValue;
            run.ExpectedStock.Clear();
            if(run.Deferred is not {} saved)return false;
            workshopSplit=null;
            ResumeWorkshopBatch(q,saved,null);
            return true;
        }

        run.PurchaseNote=SplitPurchaseStatus(purchases);
        if(run.Gathered)
        {
            StoreSplitGatheredLoad(run);
            return true;
        }

        var selected=read.Selected;
        if(!WorkshopStockSettled(selected.Plan.Rows.Select(r=>r.ItemId)))
            throw new InvalidOperationException("Wait for workshop bags and crystal counts to settle.");

        // Detect an unrefreshed retainer page even if different items made
        // progress. A missing receipt must never trigger a duplicate trip.
        if(run.ExpectedStock.Count>0)
        {
            var unavailable=selected.Plan.Rows.FirstOrDefault(r=>r.Missing>0 &&
                run.ExpectedStock.TryGetValue(r.ItemId,out long need) && r.Available<need);
            if(unavailable!=null)
            {
                HoldSplitPurchases(run,"Confirm stored "+unavailable.Name+" before gathering more.");
                return true;
            }
            run.ExpectedStock.Clear();
        }
        var can=WorkshopGatherCheck(GatherBuddyLoaded());
        var store=WorkshopCapacityRetainers(q.Character,DateTimeOffset.UtcNow,
            id=>CrystalStorage.IsItem(id)?9999:OrganizerStackLimit(id),[]);
        var next=WorkshopSplitFallbackPolicy.Next(selected,WorkshopReturnBags(),RetrievalBagTotals(),
            id=>OrganizerStackLimit(id),workshopBatchReserve,can,q.MaterialBufferPercent,read.Other,run.AheadRemaining,
            store.Total>0 && store.Known==store.Total?store.Slots:null);
        if(next==null)
        {
            bool pending=selected.Plan.Rows.Any(r=>r.IsRaw && !WorkshopFrames.IsFrame(r.ItemId) &&
                r.Missing>selected.MissingHq.GetValueOrDefault(r.ItemId) && can(r.ItemId));
            HoldSplitPurchases(run,pending?"Check storage, free slots and shared GBR orders.":"Gathering covered.");
            return true;
        }

        var plan=next.Materials.Plan;
        CaptureSplitGather(run,plan.Missing,read.Other);
        // Ignore the optional buffer for progress purposes. Retainer counts
        // may be partial and we must see new stock for every required target.
        foreach(var row in selected.Plan.Rows)
            if(run.LoadLimits.TryGetValue(row.ItemId,out int count))
                run.ExpectedStock[row.ItemId]=checked(row.Available+
                    Math.Min(count,Math.Max(0,row.Missing-selected.MissingHq.GetValueOrDefault(row.ItemId))));
        run.AwaitingPurchases=false;
        run.Waiting=false;
        run.Ahead=true;
        run.AheadLoads++;
        run.AheadRemaining=next.Remaining;
        StartSplitGather(plan,$"Workshop · gather ahead {run.AheadLoads} · {q.Name}",0);
        run.Gathering=run.Gathered=true;
        workshopStatus=$"Gathering ahead · load {run.AheadLoads} · {plan.Missing.Length} materials · crafting on hold";
        return true;
    }

    private void StoreSplitGatheredLoad(SplitWorkshopRun run)
    {
        run.Waiting=false;
        if(!BeginSplitGatherStorage(run))SplitGatherStored(run,DateTimeOffset.UtcNow);
    }

    private void SplitGatherStored(SplitWorkshopRun run,DateTimeOffset now)
    {
        run.BeforeGather=[];
        run.LoadLimits.Clear();
        run.Ahead=run.Gathered=run.Preparing=false;
        run.Waiting=true;
        run.Ready=now.AddSeconds(3);
        run.WaveLimit=run.TurnLimit=int.MaxValue;
        run.PriorCrafts=long.MaxValue;
        ResetWorkshopMaterialPreviews();
        workshopStatus="Gathered load accounted for · checking remaining materials";
    }

    private void HoldSplitPurchases(SplitWorkshopRun run,string note)
    {
        run.Waiting=run.AwaitingPurchases=true;
        run.RecheckAt=DateTimeOffset.UtcNow.AddSeconds(30);
        workshopStatus=note+" Rechecking purchases every 30s.";
    }

    // A purchase can disappear between the trip home and the final Artisan
    // review. Park only an idle cycle with no outputs or receipts in flight.
    private bool DeferSplitForPurchases(WorkshopCycle cycle,WorkshopArtisanBatch batch)
    {
        if(workshopSplit is not {Automatic:true,Gathered:true,Returning:false} run ||
            cycle.Stage!=BatchStage.Review || cycle.Lists!=0 || cycle.ListId!=0 || cycle.Outputs.Length!=0 ||
            cycle.Recovery!=null || cycle.FollowUp!=WorkshopBatchFollowUp.Artisan ||
            cycle.Queue!=run.Queue || !WorkshopQueueBook.CanSwitch(run.Queue) ||
            !batch.Window.Remaining.SequenceEqual(cycle.Remaining) || batch.Materials.Plan.Missing.Length==0)
            return false;
        var plan=ReadSplitPurchases(run.Queue,cycle.Quality,currentOnly:true);
        if(!plan.Lines.Any(r=>r.Required>0 && batch.Materials.Plan.Missing.Any(m=>m.ItemId==r.Item)))return false;
        RememberWorkshopBatch();
        var saved=run.Queue.BatchCheckpoint;
        if(saved is not {SplitRun:true,SplitReturning:false,VerifyFrames:false,Lists:0,ListId:0} ||
            saved.Stage!=nameof(BatchStage.Review) || saved.Start!=cycle.Start ||
            !saved.Remaining.SequenceEqual(cycle.Remaining))return false;
        run.Deferred=saved;
        run.PurchaseNote=SplitPurchaseStatus(plan);
        workshopCycle=null;
        run.Waiting=true;
        run.Ready=DateTimeOffset.UtcNow.AddSeconds(1);
        workshopStatus="Crafting on hold · storing the gathered load";
        return true;
    }

    private void DrawSplitPurchaseWait(SplitWorkshopRun run)
    {
        if(run.PurchaseNote.Length==0)return;
        ImGui.TextWrapped(run.PurchaseNote);
        if(!Player.IsLoaded || Player.ContentId!=run.Queue.Character || splitGatherStorage!=null ||
            workshopJourney!=null || !FleetBagsLoaded() || StorageOperationsPending())return;
        if(ImGui.SmallButton("Where Is Cheap · missing purchases"))
        {
            try{OpenSplitShopping(run.Queue,ReadSplitPurchases(run.Queue,workshopWithdrawQuality,currentOnly:true));}
            catch(Exception ex){workshopStatus=ex.Message;}
        }
        WorkshopInfoHover("Recheck purchases for the blocked group without interrupting gathering. No automatic spending.");
        if(!run.AwaitingPurchases)return;
        ImGui.SameLine();
        if(ImGui.SmallButton("Recheck now"))run.RecheckAt=default;
    }
}
