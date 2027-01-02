using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Gathering ahead has no Artisan outputs or collection receipts. Keep
    // this operation independent of WorkshopCycle and the saved batch.
    private sealed class SplitGatherStorage(SplitWorkshopRun run,WorkshopSplitDeposit deposit,
        string house,DateTimeOffset now)
    {
        internal readonly SplitWorkshopRun Run=run;
        internal WorkshopSplitDeposit Deposit=deposit;
        internal readonly string House=house;
        internal readonly WorkshopStationExit Exit=new();
        internal DateTimeOffset Until=now.AddMinutes(3),Next;
        internal RetrieverPort? Port;
        internal int Attempts,Pass;
        internal readonly WorkshopReceiptRecheck Receipt=new();
        internal DateTimeOffset VerifyAt;
        internal bool Opened;
    }
    private SplitGatherStorage? splitGatherStorage;

    private ChestStack[] SplitGatherBags()
    {
        var bags=WorkshopReturnBags();
        var crystals=ReadChestContainer(2001);
        if(crystals.Length!=18 || crystals.Any(s=>s.Container!=2001 || s.Item!=(uint)s.Slot+2 ||
            s.Quantity is <0 or >9999 || s.Hq))
            throw new InvalidOperationException("Wait for the crystal inventory to load.");
        return [..bags,..crystals];
    }

    private void CheckSplitGatherStorage(SplitWorkshopRun run,string house,RetrieverPort? port)
    {
        var q=run.Queue;
        if(!config.EnableWorkshop || !config.EnableRetriever || !config.WorkshopEntrustLeftovers ||
            !config.WorkshopDepositParts || !Player.IsLoaded || !ReferenceEquals(workshopSplit,run) ||
            !run.Automatic || run.Company==0 || Player.HomeWorld.RowId!=run.World ||
            !run.Matches(WorkshopSaved(),Player.ContentId,FrameCompany(),Player.CurrentWorld.RowId) ||
            !WorkshopQueueBook.CanSwitch(q) || !ReferenceEquals(q.BatchCheckpoint,run.Deferred) ||
            Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] ||
            Conditions[ConditionFlag.LoggingOut] || Conditions[ConditionFlag.InCombat] ||
            Conditions[ConditionFlag.BoundByDuty] || house.Length==0 || WorkshopHouse()!=house ||
            q.House.Length!=0 && q.House!=house || !OwnFleetWorkshop())
            throw new InvalidOperationException("Character, FC workshop, queue or settings changed. Check gathered materials.");
        if(port!=null && port!=organizePort || organizeRunning && port==null ||
            workshopCycle!=null || workshopReturn!=null || workshopJourney!=null || frameRun!=null ||
            workshopRunning || workshopCombinedStage!=0 || workshopWithdrawalPending ||
            sellerRun.Running || TraderRunning || gearRouting || armoireRunning || retrievalRun.Running ||
            chestRunning || retainerGilRunning || craftingWithdrawalPending || VentureBusy || fleetRun!=null ||
            assignedLogin!=null || gatherStorageTrip!=null || splitGatherSession!=null ||
            GatherBuddyLoaded() && AutoGatherEnabled() || ActiveSynthesis())
            throw new InvalidOperationException("Another task took control. Check gathered materials before resuming.");
    }

    private bool BeginSplitGatherStorage(SplitWorkshopRun run)
    {
        if(splitGatherStorage!=null || !Player.IsLoaded || !FleetBagsLoaded() || StorageOperationsPending())
            throw new InvalidOperationException("Wait for the last inventory transfer before storing gathered supplies.");
        string house=WorkshopHouse();
        CheckSplitGatherStorage(run,house,null);
        var excluded=Enumerable.Range(1,40).Select(i=>WeeklyItem((ushort)i)).ToHashSet();
        excluded.Add(SubmarineKits.Credit);
        excluded.UnionWith(run.Queue.Items.Select(e=>e.ItemId));
        // LoadLimits excludes items shared with other enabled GBR lists.
        var deposit=WorkshopSplitDeposit.Capture(run.BeforeGather,SplitGatherBags(),run.LoadLimits,excluded);
        if(deposit.Start.Length==0)return false;
        // A projection can skip a bell trip only if no ordinary gain can
        // merge or fit. For any partial fit let Organizer use live stacks
        // before keeping the remaining units. Crystals always need receipts.
        if(run.Deferred==null && run.Resuming==null &&
            !deposit.Start.Any(row=>CrystalStorage.IsItem(row.Item)) &&
            SplitRetainers(run.Queue.Character) is {} inventory &&
            SplitFit(inventory,deposit.Normal,deposit.High).CanKeepWhole &&
            WorkshopReturnBags().Count(s=>s.Item==0)>workshopBatchReserve)
        {
            if(!deposit.Matches(SplitGatherBags(),0))
                throw new InvalidOperationException("Gathered materials changed before the bag check.");
            run.KeptInBags=deposit.Units;
            run.CurrentGroupOnly=true;
            return false;
        }
        if(config.UseRetainerAssignments.Contains(Player.ContentId) &&
            !StorageAssignments.HasSelections(config.RetainerAssignments.GetValueOrDefault(Player.ContentId)??[],
                config.RetrievalPresets))
            throw new InvalidOperationException("Assign retainer destinations before storing gathered materials.");
        splitGatherStorage=new(run,deposit,house,DateTimeOffset.UtcNow);
        workshopStatus="Storing new gathering supplies with retainers";
        return true;
    }

    private void CancelSplitGatherStorage(string reason)
    {
        if(splitGatherStorage is not {} job)return;
        splitGatherStorage=null;
        if(job.Port!=null && job.Port==organizePort && organizeRunning)StopOrganize(reason);
        if(workshopWalking){workshopWalking=false;StopIndependentWalk(reason);}
        if((job.Opened || job.Attempts>0) && !organizeRunning && Player.IsLoaded &&
            Player.ContentId==job.Run.Queue.Character && VisibleFollowAddon("RetainerList"))
            CloseSellerAddon("RetainerList");
    }

    // Hold the same Organizer pass while its acknowledged slot changes
    // reach the aggregate inventory. Never turn a mismatch into a new route.
    private bool GatherDepositReady(SplitGatherStorage job,DateTimeOffset now,bool withReceipts)
    {
        if(now<job.VerifyAt)return false;
        if(job.Receipt.Ready(job.Deposit.Matches(SplitGatherBags(),job.Pass,withReceipts?organizerEntrusted:null),now,
            "Gathered materials disagree with the last deposit. Check NQ and HQ bag counts."))return true;
        job.VerifyAt=now.AddMilliseconds(250);
        workshopStatus="Rechecking gathering deposits against bag counts";
        return false;
    }

    private unsafe bool TickSplitGatherStorage(SplitWorkshopRun run,DateTimeOffset now)
    {
        var job=splitGatherStorage;
        if(job==null || job.Run!=run || now>job.Until)
            throw new InvalidOperationException("Gathered material storage expired. Verify the last retainer visit.");
        CheckSplitGatherStorage(run,job.House,job.Port);
        if(organizeRunning)
        {
            if(organizePending==null && FleetBagsLoaded() && !StorageOperationsPending() &&
                !GatherDepositReady(job,now,true))return false;
            workshopStatus="Storing gathered materials · "+organizeStatus;
            return false;
        }
        if(now<job.Next || !FleetBagsLoaded() || StorageOperationsPending() || HelperInCutscene() ||
            VisibleFollowAddon("Request") || VisibleFollowAddon("SelectYesno"))return false;
        if(VisibleFollowAddon("FreeCompanyChest")){CloseSellerAddon("FreeCompanyChest");return false;}
        if(job.Port!=null)
        {
            var request=job.Deposit.Request(job.Pass);
            if(!organizerFinished || organizerDeferred!=0 || organizePending!=null)
                throw new InvalidOperationException("Retainers did not confirm the gathered load. Check the last transfer. "+organizeStatus);
            if(!GatherDepositReady(job,now,true))return false;
            if(job.Port.Pause.RestorePending)return false;
            if(!VisibleFollowAddon("RetainerList") && AtSummoningBell)
            {
                var active=CurrentRetainerIdentity();
                if(active!=0 && RetrieverActive(active))job.Port.Close(active);
                return false;
            }
            if(organizerEntrusted.Count!=request.Count || request.Any(p=>organizerEntrusted.GetValueOrDefault(p.Key)!=p.Value))
            {
                if(run.Deferred!=null || run.Resuming!=null ||
                    !WorkshopSplitFallbackPolicy.CapacityRemainder(request,organizerEntrusted,organizeUnmoved,organizerUnassigned) ||
                    WorkshopReturnBags().Count(s=>s.Item==0)<=workshopBatchReserve)
                    throw new InvalidOperationException("Retainers did not confirm the entire gathered load. Check assignments and space. "+organizeStatus);
                job.Deposit=job.Pass==0?job.Deposit.Limit(organizerEntrusted,job.Deposit.High):
                    job.Deposit.Limit(job.Deposit.Normal,organizerEntrusted);
                run.KeptInBags+=organizeUnmoved;
                run.CurrentGroupOnly=true;
            }
            job.Pass++;
            job.Port=null;
            job.Until=now.AddSeconds(25);
        }
        if(!GatherDepositReady(job,now,false))return false;
        while(job.Pass<2 && job.Deposit.Request(job.Pass).Count==0)job.Pass++;
        if(job.Pass==2)
        {
            if(VisibleFollowAddon("RetainerList")){CloseSellerAddon("RetainerList");return false;}
            if(AtSummoningBell)return false;
            splitGatherStorage=null;
            return true;
        }
        if(SellerAddon("RetainerList")==null || !AtSummoningBell || !RetainerToolsContext())
        {
            if(job.Opened || AtSummoningBell || VisibleFollowAddon("RetainerList") ||
                Objects.LocalPlayer is not {} self || !WorkshopStationClear(job.Exit,now,"Storing gathered materials"))
                return false;
            var bell=WorkshopSummoningBell(self.Position);
            if(!ApproachWorkshopTarget(bell,4,now))return false;
            if(++job.Attempts>3)throw new InvalidOperationException("Could not open the FC workshop summoning bell.");
            HousingInteract(bell);
            job.Next=now.AddSeconds(3);
            return false;
        }
        var manager=RetainerManager.Instance();
        if(manager==null || !manager->IsReady)return false;
        job.Opened=true;
        if(!ReadSellerRetainers().Any())throw new InvalidOperationException("No retainers available for gathered materials.");
        var amounts=job.Deposit.Request(job.Pass);
        var quality=job.Pass==0?RetrievalQuality.NqOnly:RetrievalQuality.HqOnly;
        var route=new StorageRoute(StorageRouting.Bags,StorageAutoRouting.AllRetainers,[],amounts.Keys.ToArray(),
            Quality:quality,Amounts:amounts);
        retrievalError="";
        StartStorageRouting([route],true,temporarySelection:true);
        if(!organizeRunning || organizePort==null)
            throw new InvalidOperationException(retrievalError.Length>0?retrievalError:"Gathered material storage could not start.");
        job.Port=organizePort;
        job.Until=now.AddMinutes(20);
        return false;
    }
}
