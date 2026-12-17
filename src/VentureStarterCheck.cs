using FFXIVClientStructs.FFXIV.Client.Game;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private VentureRetainer? PendingStarterRow(SharedCharacter owner,VentureRetainer[] rows)
    {
        var cid=owner.Id;
        if(!VS.Review.Contains(cid))return null;
        VentureRetainer? match=null;
        foreach(var row in rows)
        {
            var job=VentureStarterPolicy.ReviewJob(VS,cid,row);
            uint item=VentureSupplyPolicy.Starter(job).Item;
            if(item==0 || !VentureStarterPolicy.Matches(VS,cid,owner.ContentId,row,job,item,SearchItemName(item)))continue;
            if(match!=null)return null;
            match=row;
        }
        return match;
    }
    private bool CanCheckStarter(SharedCharacter owner)=>VS.Review.Contains(owner.Id) &&
        VSnapshot(owner.Id) is {} data && PendingStarterRow(owner,data.Rows)!=null;
    private bool CanCheckPreparation(SharedCharacter owner)=>CanCheckPurchase(owner) || CanCheckStarter(owner);

    // Capture the previous report before the new gear scan replaces it.
    // A previous success is a reason to inspect an empty hand, never a reason
    // to replace equipment, buy anything, or change an existing class.
    private Dictionary<string,int> PriorStarterChoices(SharedCharacter c)
    {
        Dictionary<string,int> result=[];
        if(VSnapshot(c.Id) is not {} data || !VS.GearReports.TryGetValue(c.Id,out var report))return result;
        foreach(var row in data.Rows)
        {
            int job=VentureStarterPolicy.AssignedJob(VS,c.Id,row);
            if(job==0)continue;
            var item=VentureSupplyPolicy.Starter(job).Item;
            if(item!=0 && report.Lines.Contains($"{row.Name} · {VentureJob(job)} · {SearchItemName(item)} · starter equipped and verified"))
                result[VK(c.Id,row)]=job;
        }
        return result;
    }
    private int RunStarterJob(VRun run,VentureRetainer row)
    {
        var cid=run.Target.Id;
        string key=VK(cid,row);
        if(VS.Prepare.TryGetValue(key,out var job))return job;
        if(run.StarterOnly && run.ReviewPlan?.Key==key)return VentureStarterPolicy.ReviewJob(VS,cid,row);
        return run.Request.PriorStarters?.GetValueOrDefault(key)==row.Job ? VentureStarterPolicy.AssignedJob(VS,cid,row):0;
    }
    private VentureStarterReview? StarterReviewFor(SharedCharacter c)=>
        VS.Review.Contains(c.Id) && VSnapshot(c.Id) is {} data && PendingStarterRow(c,data.Rows) is {} first
            ?VentureStarterPolicy.Review(VS,c.Id,c.ContentId,data.Rows,first,PriorStarterChoices(c)):null;

    private string StarterReviewText(SharedCharacter c)
    {
        const string check="Verify the interrupted starter at the bell";
        if(StarterReviewFor(c) is not {Remaining.Length:>0} review || VSnapshot(c.Id) is not {} data)
            return check+" · owned item only";
        var names=review.Remaining.Select(x=>data.Rows.First(r=>VK(c.Id,r)==x.Key).Name+" · "+VentureJob(x.Job));
        return check+", then check earlier equips and finish saved classes with owned gear only. No shopping.\n"+string.Join("\n",names);
    }

    private void LeaveStarterCheck(VRun run,DateTimeOffset now)
    {
        if(VS.Review.Contains(run.Target.Id))
        {
            if(!run.ReviewHolds.Contains(run.Target.Name))run.ReviewHolds.Add(run.Target.Name);
        }
        else run.CheckedCharacters++;
        ReleaseVentureWork(run);
        if(!run.Request.AtBell)CloseSellerAddon("RetainerList");
        run.Go(VStage.Leave,now,40);
    }

    private void ReopenStarter(VRun run,VentureRoster roster,DateTimeOffset now)
    {
        var cid=run.Target.Id;
        var row=PendingStarterRow(run.Target,roster.Rows);
        int job=row==null?0:VentureStarterPolicy.ReviewJob(VS,cid,row);
        if(row==null || row.Job!=job || row.Task!=0 || row.Level<1 ||
            run.StarterOnly && !run.StarterVerified && (run.ReviewPlan is not {} plan ||
                plan.Owner!=run.Target.ContentId || plan.Key!=VK(cid,row) || plan.Job!=job) ||
            VentureSupplyPolicy.Cap(VS.Owners.GetValueOrDefault(cid),job)<1 ||
            Player.ContentId.ToString()!=run.Target.ContentId)
        {
            if(now-run.Started<TimeSpan.FromSeconds(5))return;
            VentureNote(run.Target.Name,"Starter on hold · could not verify the same idle retainer and class");
            LeaveStarterCheck(run,now);
            return;
        }
        run.Port??=new(this){Character=Player.ContentId,World=Player.CurrentWorld.RowId};
        if(!run.Port.Prepare())return;
        run.Row=row;run.Id=VK(cid,row);run.Retainer=ulong.Parse(row.Id);
        run.PrepJob=job;run.Starter=VentureSupplyPolicy.Starter(job).Item;
        run.ClassConfirmed=default;run.RecheckingStarter=true;run.PrepStage=4;
        run.StarterSample=null;
        run.Go(VStage.Select,now);
        ventureStatus=row.Name+" · checking the previous starter move";
    }

    private void HoldStarter(VRun run,DateTimeOffset now,string reason)
    {
        VentureNote(run.Target.Name,run.Row.Name+" · starter on hold · "+reason);
        run.EndStarterVisit=true;
        run.Go(VStage.Close,now);
    }

    private void FinishStarter(VRun run,DateTimeOffset now,int job,uint hand,bool moved)
    {
        var cid=run.Target.Id;
        if(moved){SupplyVerified(cid);run.Equipped++;}
        run.Starters++;
        VS.Prepare.Remove(run.Id);
        ventureDirty=true;
        string detail=run.Row.Name+" · "+VentureJob(job)+" · "+SearchItemName(hand)+
            (moved?" · starter equipped and verified":" · existing main hand verified");
        VentureNote(run.Target.Name,detail);
        if(run.Gear.Checked)
        {
            run.Gear.Lines.Add(detail);
            VS.GearReports[cid]=new(SupplyNow,run.Gear.Lines.ToArray(),run.Gear.Price,run.Gear.Outcome);
        }
        else if(run.StarterOnly && VS.GearReports.TryGetValue(cid,out var report))
            VS.GearReports[cid]=report with{At=SupplyNow,Lines=[..report.Lines,detail]};
        CaptureVentures(run.Target,now);
        run.RecheckingStarter=false;
        if(run.StarterOnly && !run.StarterVerified)
        {
            run.StarterVerified=moved && !VS.Review.Contains(cid) && run.ReviewPlan is {} plan &&
                plan.Key==run.Id && plan.Job==job && plan.Owner==Player.ContentId.ToString();
            run.EndStarterVisit=!run.StarterVerified || run.ReviewPlan!.Remaining.Length==0;
            if(!run.EndStarterVisit)VentureNote(run.Target.Name,"Starter verified · continuing saved classes with owned gear");
        }
        run.Go(VStage.Close,now);
        if(moved)SaveConfiguration();
    }

    private unsafe void CheckStarterHand(VRun run,DateTimeOffset now,int job,uint hand,InventoryManager* inv)
    {
        var cid=run.Target.Id;
        var item=run.Starter;
        var prior=VS.PendingStarters.GetValueOrDefault(cid);
        bool pending=run.PrepStage==4;
        if(pending!=VS.Review.Contains(cid) || run.Owner!=Player.ContentId ||
            (pending && !VentureStarterPolicy.Matches(VS,cid,Player.ContentId.ToString(),run.Row,job,item,SearchItemName(item))))
            throw new InvalidOperationException("Starter receipt or retainer changed.");
        if(StorageOperationsPending())
        {
            run.StarterSample=null;
            ventureStatus=run.Row.Name+" · waiting for inventory changes";
            return;
        }
        // Read the active retainer and the exact source twice after the class
        // dialogue. SelectString can appear before equipment is ready to move.
        int held=GearCount(item);
        if(held<0)return;
        var eligible=StarterSlots(item);
        var (bag,slot)=eligible.FirstOrDefault();
        bool rebind=prior!=null && VentureStarterPolicy.Rebind(prior,run.RecheckingStarter,hand,held,eligible.Count);
        if(prior!=null && !rebind){bag=(InventoryType)prior.Bag;slot=prior.Slot;}
        uint source=0;
        if(prior!=null || eligible.Count!=0)
        {
            if(bag is not (InventoryType.Inventory1 or InventoryType.Inventory2 or InventoryType.Inventory3 or
                InventoryType.Inventory4 or InventoryType.ArmoryMainHand))
                throw new InvalidOperationException("Invalid starter source container.");
            var container=inv->GetInventoryContainer(bag);
            if(container==null || !container->IsLoaded || container->Items==null || slot>=container->Size)return;
            source=container->Items[slot].ItemId;
        }
        var sample=(hand,source,held,(int)bag,(int)slot);
        if(run.StarterSample!=sample)
        {
            run.StarterSample=sample;run.StarterStableSince=now;
            ventureStatus=run.Row.Name+" · checking "+SearchItemName(item);
            TraceRetainerNavigation($"Starter check · job {job} · hand {hand} · {bag} slot {slot} item {source} · held {held}");
            return;
        }
        if(now-run.StarterStableSince<TimeSpan.FromMilliseconds(550))return;
        uint label=EquipmentMenu(run.Retainer);
        if(label==0 || (label==2389)!=(hand==0))
        {
            ventureStatus=run.Row.Name+" · waiting for the menu and main hand to agree";
            return;
        }
        bool available=source==item && eligible.Contains((bag,slot)) && held>0;
        if(prior!=null)
        {
            var outcome=VentureStarterPolicy.Observe(prior,hand,source,held,false,available,run.RecheckingStarter,now.ToUnixTimeSeconds());
            if(outcome==StarterOutcome.Wait)return;
            if(outcome==StarterOutcome.Verified){FinishStarter(run,now,job,hand,true);return;}
            if(outcome==StarterOutcome.Reopen)
            {
                run.RecheckingStarter=run.RefreshStarter=true;
                VentureNote(run.Target.Name,run.Row.Name+" · rechecking the main hand and source at the bell");
                run.Go(VStage.Close,now);
                return;
            }
            bool previousMenu=!prior.GearWindow && run.RecheckingStarter && available && hand==0 &&
                held==prior.Before && (rebind || prior.Bag==(int)bag && prior.Slot==slot);
            if(outcome!=StarterOutcome.Retry && !previousMenu)
            {HoldStarter(run,now,"equipment or source could not be verified");return;}
        }
        else if(hand!=0)
        {
            // Legacy starter reviews have no source slot. Only the exact
            // intended item on the same retainer can satisfy that review.
            if(pending && hand!=item){HoldStarter(run,now,"another main hand is equipped");return;}
            FinishStarter(run,now,job,hand,pending);
            return;
        }
        if(!available || hand!=0 || !RetrieverActive(run.Retainer))
        {
            if(pending){HoldStarter(run,now,"the original item is unavailable or protected");return;}
            throw new InvalidOperationException("Starting item no longer available.");
        }
        int attempt=prior is {GearWindow:true}?prior.Attempts+1:1;
        StartEquipment(run,new(run.Row,job,bag,slot,item,held,attempt,null,now),now);
    }
}
