using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private void CaptureSplitGather(SplitWorkshopRun run,RetrievalEntry[] request,
        IReadOnlyDictionary<uint,uint>? other)
    {
        // Unrelated primary orders can also gain stock while this list is
        // enabled. Only exclusive workshop gains are eligible for entrusting.
        var carry=run.LoadLimits;
        var prior=run.BeforeGather;
        run.LoadLimits=request.Where(e=>e.Quantity>0 && (other?.GetValueOrDefault(e.ItemId)??0)==0)
            .ToDictionary(e=>e.ItemId,e=>e.Quantity);
        run.BeforeGather=WorkshopMaterialReturn.Snapshot(
            run.LoadLimits.Keys.Select(id=>new WorkshopMaterialFloor(id,0,0)).ToArray(),SplitGatherBags());
        if(run.Resuming!=null && carry.Count>0)
        {
            var floors=run.BeforeGather.ToDictionary(f=>f.Item);
            foreach(var floor in prior)
            {
                floors[floor.Item]=floor;
                run.LoadLimits[floor.Item]=checked(run.LoadLimits.GetValueOrDefault(floor.Item)+carry[floor.Item]);
            }
            run.BeforeGather=floors.Values.ToArray();
        }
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
        // A purchase may arrive while the last load is being deposited.
        // Check its stock before either the regular or gather-ahead path can
        // request it again. Once unblocked, only the current group matters.
        var selected=purchases.BlockingTypes==0?read.All:read.Selected;
        if(run.ExpectedStock.Count>0)
        {
            var unavailable=selected.Plan.Rows.FirstOrDefault(r=>r.Missing>0 &&
                run.ExpectedStock.TryGetValue(r.ItemId,out long need) && r.Available<need);
            if(unavailable!=null)
            {
                var now=DateTimeOffset.UtcNow;
                if(now>=run.RecheckAt)
                    throw new InvalidOperationException("Verify stored "+unavailable.Name+" on the retainer before resuming.");
                run.PurchaseNote=purchases.BlockingTypes==0?"":SplitPurchaseStatus(purchases);
                run.Waiting=true;
                run.Ready=now.AddSeconds(10);
                workshopStatus="Checking stored "+unavailable.Name+" again in 10s.";
                return true;
            }
            run.ExpectedStock.Clear();
        }
        // A later group can already have all its gathered raw materials on
        // retainers from an earlier trip. Do not require a redundant GBR list.
        if(purchases.BlockingTypes>0 && !run.Gathered && q.SplitGcVisit)
        {
            if(run.Gc.StoredGroup!=run.Group && OwnFleetWorkshop() && WorkshopHouse().Length>0 &&
                read.All.Plan.Missing.All(item=>q.AutoFrames && WorkshopFrames.IsFrame(item.ItemId) ||
                    purchases.Lines.Any(line=>line.Item==item.ItemId && line.Required>=item.Quantity)))
                run.Gc.StoredGroup=run.Group;
            if(TrySplitGcVisit(run,read))return true;
        }
        if(purchases.BlockingTypes==0)
        {
            run.AwaitingPurchases=false;
            run.PurchaseNote="";
            run.AheadRemaining=long.MaxValue;
            if(run.Deferred is not {} saved)return false;
            if(!run.Gathered && GatherDeferredSplit(run,saved,read))return true;
            workshopSplit=null;
            ResumeWorkshopBatch(q,saved,null);
            if(workshopSplit is {} resumed && ReferenceEquals(resumed.Queue,q))resumed.Gc=run.Gc;
            return true;
        }

        run.PurchaseNote=SplitPurchaseStatus(purchases);
        if(run.Gathered)
        {
            StoreSplitGatheredLoad(run);
            return true;
        }

        if(!WorkshopStockSettled(selected.Plan.Rows.Select(r=>r.ItemId)))
            throw new InvalidOperationException("Wait for workshop bags and crystal counts to settle.");
        var can=WorkshopGatherCheck(GatherBuddyLoaded());
        var store=WorkshopCapacityRetainers(q.Character,DateTimeOffset.UtcNow,
            id=>CrystalStorage.IsItem(id)?9999:OrganizerStackLimit(id),[]);
        var next=WorkshopSplitFallbackPolicy.Next(selected,WorkshopReturnBags(),RetrievalBagTotals(),
            id=>OrganizerStackLimit(id),workshopBatchReserve,can,q.MaterialBufferPercent,read.Other,run.AheadRemaining,
            store.Total>0 && store.Known==store.Total?store.Slots:null);
        if(run.Resuming is {} paused && run.LoadLimits.Count>0 && (next==null || !paused.Gathering))
        {
            // Previously collected goods can fill the last slot. Reclaim
            // space inside the workshop before looking for another load.
            run.Waiting=run.Gathered=run.Ahead=true;
            run.Ready=DateTimeOffset.UtcNow.AddSeconds(1);
            workshopStatus="Returning with the remaining gathered materials · "+run.Group;
            return true;
        }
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
        var fresh=plan.Missing.ToDictionary(m=>m.ItemId,m=>m.Quantity);
        foreach(var row in selected.Plan.Rows)
            if(fresh.TryGetValue(row.ItemId,out int count) && run.LoadLimits.ContainsKey(row.ItemId))
                run.ExpectedStock[row.ItemId]=checked(row.Available+
                    Math.Min(count,Math.Max(0,row.Missing-selected.MissingHq.GetValueOrDefault(row.ItemId))));
        run.AwaitingPurchases=false;
        run.Waiting=false;
        run.Ahead=true;
        if(run.AheadLoads==0 || run.Resuming is not {Ahead:true,Gathering:true})run.AheadLoads++;
        run.AheadRemaining=next.Remaining;
        StartSplitGather(plan,$"Workshop · gather ahead {run.AheadLoads} · {q.Name}",0);
        run.Gathering=run.Gathered=true;
        workshopStatus=$"Gathering ahead · load {run.AheadLoads} · {plan.Missing.Length} materials · crafting on hold";
        return true;
    }

    // The purchase gate can clear before the saved load has its raw inputs.
    // Gather once for that exact load. Its return goes through the ordinary
    // checkpoint review, including the original quality and output checks.
    private bool GatherDeferredSplit(SplitWorkshopRun run,WorkshopBatchCheckpoint saved,SplitRead read)
    {
        var q=run.Queue;
        if(!saved.Matches(q,Player.ContentId,Player.CurrentWorld.RowId,FrameCompany()) ||
            saved.SplitThroughGroup!=q.SplitThroughGroup || !saved.Remaining.SequenceEqual(read.Window.Remaining))
            throw new InvalidOperationException("Check the original saved batch before gathering.");
        if(read.All.Plan.Missing.Length==0)return false;
        var batch=saved.SplitPreparation
            ? (saved.SplitWaveLimit<run.WaveLimit?ReadSplitGroup(q,saved.SplitWaveLimit).Wave:read.Wave)
            : ReadWorkshopBatch(saved.End-saved.Start);
        if(batch==null || batch.Count!=saved.End-saved.Start || !batch.Window.Remaining.SequenceEqual(saved.Remaining))
            throw new InvalidOperationException("The saved load changed. Review the batch before gathering.");
        var plan=batch.Materials.Plan;
        var can=WorkshopGatherCheck(GatherBuddyLoaded());
        if(!plan.Missing.Any(e=>can(e.ItemId) && !WorkshopFrames.IsFrame(e.ItemId)))return false;
        if(!batch.Space.Fits)throw new InvalidOperationException(WorkshopBatchBlock(batch,q.AutoFrames));
        if(!WorkshopStockSettled(plan.Rows.Select(r=>r.ItemId)))
            throw new InvalidOperationException("Wait for workshop bags and crystal counts to settle.");
        var request=WorkshopGatherList.WithBuffer(plan,q.MaterialBufferPercent,read.Other).Missing
            .Where(e=>can(e.ItemId)).ToArray();
        CaptureSplitGather(run,request,read.Other);
        if(saved.SplitPreparation)
            saved.SplitWaveLimit=Math.Min(saved.SplitWaveLimit,plan.Steps.Sum(s=>s.Crafts));
        StartSplitGather(plan,$"Workshop · {run.Group} · saved load",q.MaterialBufferPercent);
        run.Waiting=false;
        run.Gathering=run.Gathered=true;
        workshopStatus="Gathering remaining materials for the saved load · "+run.Group;
        return true;
    }

    private void StoreSplitGatheredLoad(SplitWorkshopRun run)
    {
        run.Waiting=false;
        if(!BeginSplitGatherStorage(run))SplitGatherStored(run,DateTimeOffset.UtcNow);
    }

    private void SplitGatherStored(SplitWorkshopRun run,DateTimeOffset now)
    {
        run.Gc.StoredGroup=run.Group;
        run.BeforeGather=[];
        run.LoadLimits.Clear();
        run.Ahead=run.Gathered=run.Preparing=false;
        run.Waiting=true;
        run.Ready=now.AddSeconds(3);
        // No purchase polling runs during receipt verification.
        if(run.ExpectedStock.Count>0)run.RecheckAt=now.AddMinutes(2);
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
}
