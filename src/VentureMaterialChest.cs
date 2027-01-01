namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Only a live material run may request travel. Price previews, explicit
    // Venture purchases and helper bags never acquire a chest journey.
    private bool BeginMaterialChestCheck(VRun run,DateTimeOffset now,Guid expected=default,bool split=false)
    {
        if(run.Owner==0 || run.Returning || run.Visit!=null || run.PriceCheck!=null ||
            run.MaterialChest!=null || run.CheckedMaterialChests.Contains(run.Owner))return false;
        var cfg=SupplyFor(run.Target.Id);
        if(!HasMaterialBudget(run,cfg) || WorkshopHelpScope() is not {} scope ||
            scope.Buyer!=run.Owner || scope.Actor.Id!=run.Target.Id || scope.Person.Id!=run.Request.Person)return false;
        var funds=SupplyFunds();
        if(funds.Company<=0 || funds.Rank<9 || funds.Balance<0 || funds.Balance>funds.Max ||
            funds.Max-cfg.KeepSeals<200 || cfg.MaterialDailySeals-MaterialSealsToday(run.Target.Id)<200 ||
            funds.Balance-cfg.KeepSeals<200 && (!cfg.Deliver || expected!=Guid.Empty))return false;
        try
        {
            var plan=ScopedPlan(scope,WorkshopHelpFile.Read<WorkshopHelpPlan>(scope.Path));
            if(expected!=Guid.Empty && plan?.Id!=expected || plan?.Pending.ContainsKey(run.Owner)==true)return false;
            var q=config.WorkshopQueues.FirstOrDefault(x=>x.Character==run.Owner);
            bool pending=q!=null && q.Completed<q.Items.Sum(x=>x.Quantity);
            if(!MaterialChestPolicy.NeedsLocalStorage(run.Owner,plan?.Owner??0,pending,cfg.WorkshopMaterials,
                cfg.MaterialTargets.Desired().Values.Any(n=>n>0),split || expected!=Guid.Empty))return false;
            var key=pending?WorkshopHelpPlan.Key(q!):"";
            if(plan!=null && (!pending || plan.Signature!=key))return false;
            var missing=MaterialChestPages(scope.Actor,now);
            run.CheckedMaterialChests.Add(run.Owner);
            run.ChestPlan=plan?.Id??Guid.Empty;
            run.ChestQueue=key;
            if(missing.Length==0)
            {
                // A manual visit may already have fixed the stock while the
                // published queue still shows the previous page warning.
                if(plan!=null && (plan.Issue.Length>0 || !plan.Fresh(now)))RecheckChestDemand(run,now);
                return false;
            }
            run.MaterialChest=new(run.Owner,FrameCompany(),Player.HomeWorld.RowId,missing,now);
            run.Deadline=now.AddMinutes(7);
            ventureStatus=run.Target.Name+" · checking FC chest · tabs "+string.Join(", ",missing.Select(p=>p-19999));
            VentureNote(run.Target.Name,ventureStatus);
            return true;
        }
        catch(InvalidOperationException)
        {
            // No verified scope to travel for. The ordinary quote reports the
            // exact missing prerequisite and cannot buy against unknown stock.
            return false;
        }
    }

    // Refresh the owner's published shortage immediately after the read. A
    // cached "refresh tab" issue can otherwise outlive the trip until the next
    // background poll. Never replace a new plan or erase another buyer's hold.
    private void RecheckChestDemand(VRun run,DateTimeOffset now)
    {
        if(WorkshopHelpScope() is not {} scope || scope.Buyer!=run.Owner ||
            scope.Actor.Id!=run.Target.Id || scope.Person.Id!=run.Request.Person ||
            MaterialChestPages(scope.Actor,now).Length!=0)
            throw new InvalidOperationException("Could not verify the refreshed FC chest inventory.");
        var q=config.WorkshopQueues.FirstOrDefault(x=>x.Character==run.Owner);
        string key=q!=null && q.Completed<q.Items.Sum(x=>x.Quantity)?WorkshopHelpPlan.Key(q):"";
        var plan=ScopedPlan(scope,WorkshopHelpFile.Read<WorkshopHelpPlan>(scope.Path));
        if(key!=run.ChestQueue || (plan?.Id??Guid.Empty)!=run.ChestPlan)
            throw new InvalidOperationException("Workshop list changed during the chest check.");
        RefreshWorkshopHelp();
        if(plan==null)return;
        if(q==null || plan.Owner!=run.Owner || plan.Signature!=key || plan.Pending.ContainsKey(run.Owner))
            throw new InvalidOperationException("Check the workshop owner, queue and pending receipts.");
        var update=OwnerNeeds(scope,q,plan,now);
        update.Check(scope.Person.Id,run.ChestPlan,now);
        workshopHelp=WorkshopHelpFile.Update<WorkshopHelpPlan>(scope.Path,current=>{
            var prior=ScopedPlan(scope,current);
            if(prior==null || prior.Owner!=run.Owner || prior.Id!=plan.Id || prior.Signature!=key ||
                prior.Quality!=plan.Quality || prior.Pending.ContainsKey(run.Owner) || prior.At>now)
                throw new InvalidOperationException("Shared materials changed during the chest check.");
            return update with{Helpers=prior.Helpers,Pending=prior.Pending};
        });
        workshopHelpRead=null;
        workshopHelpMessage="";
    }

    private void TickVentureMaterialChest(VRun run,MaterialChestVisit visit,DateTimeOffset now)
    {
        var split=IsWorkshopGcTrip(run)?workshopSplit:null;
        try
        {
            if(now>=run.Deadline || run.Owner!=visit.Owner || IsWorkshopGcTrip(run) &&
                (split==null || !ReferenceEquals(split.Gc.Trip,run) || !split.Queue.SplitGcVisit))
                throw new InvalidOperationException("FC chest check expired or cancelled.");
            if(!TickMaterialChestVisit(visit,now) || !VentureInventorySettled() ||
                StorageOperationsPending() || !FleetBagsLoaded())
            {
                ventureStatus=run.Target.Name+" · "+visit.Status;
                return;
            }
            if(split!=null && !WorkshopGcOwner(split,run))
                throw new InvalidOperationException("The original workshop queue changed.");
            RecheckChestDemand(run,now);
            run.MaterialChest=null;
            ventureStatus=run.Target.Name+" · FC chest checked · recalculating materials";
            if(split!=null)
            {
                split.Gc.Released=split.Gc.ReplanAfterChest=true;
                split.Gc.Note=ventureStatus;
                StopVentures(ventureStatus);
                return;
            }
            // Resume Prepare or Leave, with no pre-authorized offer or gear.
            run.Started=now;
            run.Deadline=now.AddSeconds(run.Stage==VStage.Leave?40:180);
            run.Next=now.AddSeconds(1);
            VentureNote(run.Target.Name,ventureStatus);
        }
        catch(InvalidOperationException e)
        {
            string reason="GC materials on hold · "+e.Message;
            RememberGcStockCheck(run.Target.Id,SupplyFor(run.Target.Id),reason);
            supplyRetry[run.Target.Id]=now.AddMinutes(20);
            if(split!=null && ReferenceEquals(split.Gc.Trip,run))
            {
                split.Gc.Released=true;
                split.Gc.ReplanAfterChest=false;
                split.Gc.Note=reason;
            }
            StopVentures(reason);
        }
    }
}
