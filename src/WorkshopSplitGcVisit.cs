namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // This permission belongs to one stored load and its queue. It cannot
    // start a general cleanup, another character's route or a market sale.
    private sealed class SplitGcState
    {
        internal string StoredGroup="",Attempted="",Note="",Signature="";
        internal VRun? Trip;
        internal bool Active=>Trip!=null;
        internal bool Released,OfficerTried;
        internal string CheckedGroup="";
        internal bool ReplanAfterChest;
        internal Guid Plan;
        internal DateTimeOffset Until;
        internal readonly Dictionary<uint,int> Goals=[];
    }

    // Keep the transaction fence even if a queue is detached while travelling.
    private VRun? splitGcTrip;
    private bool IsWorkshopGcTrip(VRun trip)=>ReferenceEquals(splitGcTrip,trip);

    private bool WorkshopGcOwner(SplitWorkshopRun run,VRun trip)
    {
        var q=run.Queue;
        return ReferenceEquals(run.Gc.Trip,trip) && IsWorkshopGcTrip(trip) &&
            q.SplitGcVisit && run.Automatic && config.EnableWorkshop && config.EnableRetriever &&
            config.WorkshopDepositParts && config.WorkshopEntrustLeftovers &&
            Player.IsLoaded && trip.Owner==Player.ContentId && Player.HomeWorld.RowId==run.World &&
            run.Matches(WorkshopSaved(),Player.ContentId,FrameCompany(),Player.CurrentWorld.RowId) &&
            ReferenceEquals(q.BatchCheckpoint,run.Deferred) && WorkshopQueueBook.CanSwitch(q) &&
            run.Gc.Attempted==run.Group && WorkshopHelpPlan.Key(q)==run.Gc.Signature &&
            WorkshopHelpScope() is {} scope && scope.Actor.Id==trip.Target.Id && scope.Person.Id==trip.Request.Person;
    }

    // Quotes also go through the current signed-in owner's stock allocation
    // and the ordinary daily seal, reserve, rank, inventory and receipt gates.
    private int WorkshopGcUnits(VRun trip,Guid plan,uint item)
    {
        if(workshopSplit is not {} run || plan!=run.Gc.Plan ||
            !run.Gc.Goals.TryGetValue(item,out int goal) || !WorkshopGcOwner(run,trip))return 0;
        int held=MaterialBagCount(item);
        return held<0?0:Math.Max(0,goal-held);
    }

    // Value only payable whole units. Recheck after each officer receipt and
    // immediately before confirmation so helper purchases can stop deliveries.
    private bool WorkshopGcNeedsSeals(VRun trip,int seals)
    {
        var cfg=SupplyFor(trip.Target.Id);
        var funds=SupplyFunds();
        if(!cfg.Deliver || !cfg.WorkshopMaterials || !HasMaterialBudget(trip,cfg) ||
            funds.Rank<9 || funds.Balance!=seals || funds.Max<=cfg.KeepSeals ||
            !VentureInventorySettled())return false;
        try
        {
            var needs=WorkshopPurchaseNeeds(true);
            return WorkshopSplitGcPolicy.NeedsSeals(seals,funds.Max,cfg.KeepSeals,cfg.MaterialDailySeals,
                MaterialSealsToday(trip.Target.Id),WorkshopPurchaseOrders.Offers(needs.Missing,needs.Orders,true),
                id=>trip.Visit?.UnavailableMaterials.Contains(id)==true?0:WorkshopGcUnits(trip,needs.Id,id),
                MaterialBags(),id=>OrganizerStackLimit(id));
        }
        catch(InvalidOperationException){return false;}
    }

    // Spend existing seals at the quartermaster first. The officer gets
    // one pass, with only verified non-marketable drops, on this same trip.
    private bool TryWorkshopGcOfficer(VRun trip,SupplyVisit visit,int seals,DateTimeOffset now)
    {
        if(workshopSplit is not {} run || run.Gc.OfficerTried || !RewardInventoryReady(now) ||
            !WorkshopGcNeedsSeals(trip,seals))return false;
        run.Gc.OfficerTried=true;
        var approved=VentureMarket.Approve(SupplyPreview(trip.Target.Id,delivery:trip),null,null,
            trip.Owner,run.World).Where(p=>p.Automatic && !p.StoreReward).ToArray();
        if(approved.Length==0)return false;
        visit.Approved=approved;
        visit.SwitchOfficer(true,now);
        ventureStatus="Workshop · checking verified Expert Delivery rewards";
        return true;
    }

    private bool TrySplitGcVisit(SplitWorkshopRun run,SplitRead read)
    {
        var gc=run.Gc;
        var q=run.Queue;
        if(!WorkshopSplitGcPolicy.Eligible(q,run.Automatic,run.Group,gc.StoredGroup,gc.Attempted) ||
            gc.Active || run.Gathered || run.Gathering ||
            read.Purchases is not {BlockingTypes:>0} pending)return false;
        var required=pending.Lines.Where(l=>WorkshopSplitGcPolicy.Required(l)>0).ToArray();
        if(required.Length==0)return false;
        gc.StoredGroup="";
        gc.Attempted=run.Group;
        gc.Released=gc.OfficerTried=false;
        gc.Goals.Clear();
        gc.Note="GC skipped · check Venture preparation, seal limits and available gear.";
        var now=DateTimeOffset.UtcNow;
        if(!ventureSynced || VentureBusy || VentureDuty() || !VentureInventorySettled() ||
            !OwnFleetWorkshop() || WorkshopHouse().Length==0 || q.House.Length>0 && WorkshopHouse()!=q.House ||
            splitGatherStorage!=null || splitGatherSession!=null || workshopJourney!=null || workshopCycle!=null ||
            WorkshopResumeBlocker()!=null || FleetPriorityState(now,false)!=false ||
            GatherBuddyLoaded() && AutoGatherEnabled() || ActiveSynthesis() || artisanPause!=null ||
            WorkshopHelpScope() is not {} scope || scope.Buyer!=q.Character)return false;
        var actor=scope.Actor;
        var cfg=SupplyFor(actor.Id);
        var funds=SupplyFunds();
        if(!cfg.Enabled || !cfg.BuyMaterials || !cfg.WorkshopMaterials || funds.Company<=0 ||
            funds.Rank<9 || funds.Balance<0 || funds.Balance>funds.Max || cfg.KeepSeals>=funds.Max ||
            VS.Review.Contains(actor.Id) || VS.BellResults.ContainsKey(actor.Id) ||
            MaterialSealsToday(actor.Id)>=cfg.MaterialDailySeals || VentureSpace()<5)return false;
        var request=new VRequest(++ventureRevision,actor.Id,scope.Person.Id,[actor.Id],false,false,false,
            SupplyAction.Cleanup,Batch:[]);
        var trip=new VRun(request,actor,[actor]){Owner=q.Character,Supplied=true};
        if(!HasMaterialBudget(trip,cfg))return false;
        try
        {
            // The old shopping snapshot may include items already in that
            // tab. Rebuild the group after the read before setting any goal.
            if(gc.CheckedGroup!=run.Group && BeginMaterialChestCheck(trip,now,split:true))
            {
                gc.CheckedGroup=run.Group;
                gc.Signature=WorkshopHelpPlan.Key(q);
                gc.Trip=splitGcTrip=trip;
                gc.Until=now.AddMinutes(8);
                trip.Go(VStage.Supplies,now,420);
                SetYesAlreadyPause(ref ventureDialoguePause,"EquinoxCompanion.Ventures",true);
                ventureRun=trip;
                run.Waiting=run.AwaitingPurchases=false;
                workshopStatus=gc.Note=ventureStatus;
                return true;
            }
            var needs=WorkshopPurchaseNeeds(true);
            gc.Plan=needs.Id;
            gc.Signature=WorkshopHelpPlan.Key(q);
            foreach(var line in required)
            {
                int held=MaterialBagCount(line.Item);
                if(held>=0)gc.Goals[line.Item]=checked(held+WorkshopSplitGcPolicy.Required(line));
            }
            if(gc.Goals.Count==0)return false;
            gc.Trip=splitGcTrip=trip;
            if(!WorkshopGcOwner(run,trip))return false;
            if(NextVentureMaterial(trip,funds.Balance,[],sharedPlan:gc.Plan) is {} quote)
                StartWorkshopShop(trip,now,funds.Company,funds.Balance,quote);
            else
            {
                trip.Visit=new(funds.Company,true,true,default){SharedPlan=gc.Plan};
                if(!TryWorkshopGcOfficer(trip,trip.Visit,funds.Balance,now))return false;
                trip.Go(VStage.Supplies,now,300);
            }
            SetYesAlreadyPause(ref ventureDialoguePause,"EquinoxCompanion.Ventures",true);
            ventureRun=trip;
            gc.Until=now.AddMinutes(20);
            gc.Note="GC visit · required materials for "+run.Group;
            run.Waiting=run.AwaitingPurchases=false;
            run.PurchaseNote=SplitPurchaseStatus(pending);
            workshopStatus=ventureStatus;
            return true;
        }
        catch(InvalidOperationException e){gc.Note="GC skipped · "+e.Message;return false;}
        finally
        {
            if(!ReferenceEquals(ventureRun,trip)){gc.Trip=null;splitGcTrip=null;}
        }
    }

    private bool TickSplitGcVisit(SplitWorkshopRun run,DateTimeOffset now)
    {
        var gc=run.Gc;
        if(gc.Trip is not {} trip)
        {
            if(gc.Attempted!=run.Group)gc.Note="";
            return false;
        }
        if(now>gc.Until || !VoyagesPaired || !run.Queue.SplitGcVisit ||
            !config.EnableWorkshop || !config.EnableRetriever)
            throw new InvalidOperationException("Workshop GC visit interrupted. Check the last receipt.");
        if(ReferenceEquals(ventureRun,trip))
        {
            if(trip.Stage==VStage.Leave && trip.Skipped>0 && !VS.Review.Contains(trip.Target.Id))
            {
                gc.Released=true;
                gc.Note="Workshop GC · "+trip.LastSkip;
                StopVentures(gc.Note);
                return true;
            }
            if(trip.Stage!=VStage.Supplies)
                throw new InvalidOperationException("Check the last GC action before resuming.");
            workshopStatus=ventureStatus;
            return true;
        }
        if(!gc.Released || VS.Review.Contains(trip.Target.Id) || VisibleFollowAddon("SelectYesno") ||
            VisibleFollowAddon("GrandCompanySupplyReward") || VisibleFollowAddon("ShopExchangeCurrencyDialog") ||
            VisibleFollowAddon("GrandCompanyExchange") || VisibleFollowAddon("GrandCompanySupplyList"))
            throw new InvalidOperationException("GC visit stopped · "+ventureStatus);
        if(VentureBusy || VisibleFollowAddon("FreeCompanyChest") || !FleetBagsLoaded() || StorageOperationsPending() || WorkflowTravelActive())return true;
        if(!WorkshopGcOwner(run,trip))
            throw new InvalidOperationException("Check the original crafter and workshop queue.");
        gc.Trip=null;
        splitGcTrip=null;
        if(gc.ReplanAfterChest)
        {
            gc.ReplanAfterChest=false;
            gc.Attempted="";
            gc.StoredGroup=run.Group;
        }
        workshopStatus="Checking remaining materials after the GC visit";
        run.Waiting=true;
        run.Ready=now.AddSeconds(2);
        run.AheadRemaining=long.MaxValue;
        ResetWorkshopMaterialPreviews();
        if(WorkshopHouse().Length==0)BeginWorkshopJourney(run.Queue,0,splitReturn:true);
        else if(!OwnFleetWorkshop() || run.Queue.House.Length>0 && run.Queue.House!=WorkshopHouse())
            throw new InvalidOperationException("Return to the original workshop.");
        return true;
    }

    private void StopSplitGcVisit(SplitWorkshopRun run)
    {
        if(run.Gc.Trip is not {} trip)return;
        if(ReferenceEquals(ventureRun,trip))StopVentures("Workshop GC visit stopped · check the last receipt");
        if(IsWorkshopGcTrip(trip))splitGcTrip=null;
        run.Gc.Trip=null;
    }
}
