namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Sample once for the entire roster, including other characters on the
    // same client. An idle purchase monitor can still receive helper stock.
    private bool CanShopAhead()=>VentureRecoveryPolicy.CanShopAhead(
        workshopSplit is {AwaitingPurchases:false} || workshopCycle!=null || workshopRejoin!=null,
        workshopGatherOwner!=null || gcGatherRun!=null || gatherStorageTrip!=null ||
            config.FleetGatherResumeCharacter!=0 || gatherHandoff.Holding,
        artisanPause!=null || gcCraftRun!=null,
        ()=>GatherBuddyLoaded() && AutoGatherEnabled(),
        ()=>ActiveSynthesis() || ArtisanInstalled() && ReadArtisan().Task!=ArtisanTask.None);

    private bool CanAddMaterialTrip(VRun run)=>
        run.Request.Action!=SupplyAction.Normal || IsWorkshopGcTrip(run) || CanShopAhead();

    private bool DeferQueuedShopping(VRun run,DateTimeOffset now)
    {
        if(run.Stage!=VStage.Prepare || run.Returning || run.MaterialStops.Count==0 ||
            !run.MaterialStops.ContainsKey(run.Target.Id) || !Player.IsLoaded || run.Owner!=Player.ContentId ||
            CanAddMaterialTrip(run))return false;
        int removed=VentureRecoveryPolicy.DeferShopStops(run.Stops,run.MaterialStops,
            cid=>VentureDue(cid,now,false,false,run.Verify.ContainsKey(cid),includeMaterials:false));
        if(removed==0)return false;
        run.Count-=removed;
        run.Returning=run.Stops.Count==0;
        bool home=run.Returning && CurrentSharedCharacter()?.Id==run.Origin.Id;
        SaveVentureProgress(run,now,finished:home);
        if(home)StopVentures("Workshop shopping deferred during gathering or crafting");
        return home;
    }

    // Only a published, still-short queue can wake an otherwise idle character.
    // Use the existing cached snapshot for scheduling. Never hit disk per
    // candidate or use a different Journal person's stock or seal balance.
    private bool SharedMaterialStop(string cid,DateTimeOffset now,out Guid id)
    {
        id=Guid.Empty;
        if(workshopHelp is not {} plan || !CanShareWorkshopHelp() || workshopHelpMessage.Length>0 ||
            supplyRetry.GetValueOrDefault(cid)>now || ventureRetry.GetValueOrDefault(cid)>now ||
            VS.Review.Contains(cid) || VS.VentureQuestNeeded.Contains(cid) || VS.BellResults.ContainsKey(cid) ||
            VSnapshot(cid) is not {} data || data.Free<5 || VentureReturnChangesRate(cid,data) ||
            config.SharedRoster?.People.FirstOrDefault(p=>p.Id==plan.Person) is not {} person ||
            person.Characters.FirstOrDefault(c=>c.Id==cid) is not {} actor ||
            !ulong.TryParse(actor.ContentId,out var buyer) ||
            !data.Rows.Any(r=>r.Job>0 && VOrder(VK(cid,r)).Enabled))return false;
        var cfg=SupplyFor(cid);
        if(!cfg.Enabled || !cfg.BuyMaterials || !cfg.WorkshopMaterials)return false;
        var funds=VS.Owners.GetValueOrDefault(cid);
        if(!VentureRecoveryPolicy.ShopDue(plan,person.Id,buyer,now,cfg,Forecast(cid,data),funds,
            MaterialSealsToday(cid),VS.Recovering.Contains(cid),VS.Review.Contains(cid),supplyRetry.GetValueOrDefault(cid)))
            return false;
        id=plan.Id;
        return true;
    }

    private void StartSharedMaterialStop(VRun run,DateTimeOffset now,Guid expected)
    {
        var cid=run.Target.Id;
        if((!VentureInventorySettled() || VentureSpace()<0) && now-run.Started<TimeSpan.FromSeconds(20))
        {
            ventureStatus=run.Target.Name+" · checking bags for shared materials";
            return;
        }
        if(Player.CurrentWorld.RowId==Player.HomeWorld.RowId && VentureSpace()>=5 &&
            !VS.Review.Contains(cid) && supplyRetry.GetValueOrDefault(cid)<=now &&
            now>=ventureRetry.GetValueOrDefault(cid))
        {
            if(WaitForVentureAccess(run,now,false))return;
            if(BeginMaterialChestCheck(run,now,expected))return;
            SupplyObserve(cid);
            var funds=SupplyFunds();
            if(funds.Company>0 && funds.Max>=funds.Balance &&
                NextVentureMaterial(run,funds.Balance,[],true,expected) is {} material)
            {
                StartWorkshopShop(run,now,funds.Company,funds.Balance,material);
                return;
            }
        }
        if(run.Stage!=VStage.Prepare)return;
        supplyRetry[cid]=now.AddMinutes(20);
        VentureNote(run.Target.Name,"Shared materials skipped · no verified purchase within remaining demand and budget");
        run.Go(VStage.Leave,now,40);
    }

    // A standalone visit has no permission to turn in gear, buy Ventures or
    // meet personal stock targets. Keep the same plan ID through every batch.
    private void StartWorkshopShop(VRun run,DateTimeOffset now,int company,int seals,VentureMaterialQuote quote)
    {
        run.Supplied=true;
        run.PendingDelivery=run.SupplyAfterPost=false;
        run.Visit=new(company,true,false,default)
        {
            Material=quote,PreferMaterials=true,Seals=seals,SharedPlan=quote.Plan,WorkshopKey=quote.WorkshopKey
        };
        run.Visit.To(SupplyPhase.Reach,now);
        run.Go(VStage.Supplies,now,300);
        ventureStatus=run.Target.Name+" · shopping for shared workshop materials";
        VentureNote(run.Target.Name,$"Shared workshop · checking {quote.Amount:N0} × {quote.Name} at the quartermaster"+MaterialOrderLabel(quote));
    }
}
