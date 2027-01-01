using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;
using D=EquinoxCompanion.SubmarineDelivery;
using W=EquinoxCompanion.WeeklySparePlan;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Uses the same ready-page and retainer identity checks as frame collection.
    // Deposit quantities are deltas. Pickups are absolute targets of tradable NQ stock.
    private sealed class PartStorage(bool deposit,Dictionary<uint,int> quantities)
    {
        internal readonly bool Deposit=deposit;
        internal readonly Dictionary<uint,int> Goals=quantities;
        internal Dictionary<uint,int> KeepChest=[];
        // KeepChest counts down as pages are visited. A new survey must
        // reserve the full home allocation starting at the first tab.
        internal Dictionary<uint,int> HomeReserve=[];
        internal SpareDelivery? Delivery;
        internal int Confirmed;
        internal bool Done;
        internal string Last="";
    }

    private void StartPartStorage(WorkshopQueueSave q,PartStorage work,DateTimeOffset now)
    {
        if(!OwnFleetWorkshop() || FrameCompany()==0 || !Player.IsLoaded || q.Character!=Player.ContentId ||
            Player.CurrentWorld.RowId!=Player.HomeWorld.RowId || frameRun!=null || FrameConflict())
            throw new InvalidOperationException("Return to your FC workshop and finish other storage work first.");
        if(work.Deposit && !WorkshopPolicy.CanDeposit(q,config.WorkshopDepositParts))
            throw new InvalidOperationException("Finished part deposit is disabled or awaiting verification.");
        if(!work.Deposit){work.HomeReserve=new(work.KeepChest);work.Delivery=spareDraft;}
        var j=new FrameJob(q,FrameCompany(),WorkshopHouse(),[]){Storage=work};
        frameRun=j;workshopRunning=true;workshopActive=q;workshopSingleDelivery=false;
        PauseWorkshop(true);
        FrameStage(j,FrameStep.CloseCraft,now);
    }

    private unsafe bool MoveWorkshopStock(FrameJob j,PartStorage work,ulong holder,ChestStack[] slots,DateTimeOffset now)
    {
        if(holder>1 && !RetrieverActive(holder))throw new InvalidOperationException("The active retainer changed.");
        var bags=FrameBags();
        bool deposit=work.Deposit;
        if(j.Pending is {} pending){
            ChestStack At(ChestStack[] all,ChestStack slot)=>all.Single(s=>s.Container==slot.Container && s.Slot==slot.Slot);
            var source=At(deposit?bags:slots,pending.Source);
            var destination=At(deposit?slots:bags,pending.Destination);
            if(!ChestTransferPlanner.Confirmed(pending,source,destination))return false;
            if(!destination.CanDeposit)throw new InvalidOperationException("Unexpected binding on the transferred part. Check your inventory.");
            j.Pending=null;j.Sample=null;j.Deadline=now.AddMinutes(2);
            work.Confirmed+=pending.Quantity;
            uint item=pending.Source.Item;
            work.Last=holder==WorkshopFrames.Chest?"FC tab "+((deposit?destination:pending.Source).Container-19999):StorageRetainerName(holder);
            if(deposit){
                if(j.Queue.PendingDeposit!=item || j.Queue.DepositInFlight<=0)
                    throw new InvalidOperationException("The workshop receipt changed. Check stored parts.");
                j.Queue.PendingDeposit=0;j.Queue.DepositInFlight=0;work.Done=true;SaveConfiguration();
            }
            RecordTravelPrompt(deposit?"Stored workshop part":"Collected delivery stock",new{holder,work.Last,pending});
            return false;
        }
        if(holder==WorkshopFrames.Chest){
            liveChestRecords[(Player.ContentId,j.Company,j.World,slots[0].Container)]=(now,slots.Where(s=>s.Item!=0 && s.Quantity>0)
                .Select(s=>new StorageStack(s.Item,s.Quantity,s.Hq,SearchItemName(s.Item),
                    [new StoragePosition(s.Slot+1,s.Quantity,!s.CanDeposit,s.CanDeposit)],!s.CanDeposit,s.CanDeposit)).ToArray());
        }
        if(work.Done)return true;
        var tradable=bags.Where(s=>s.Item==0 || s.CanDeposit && !s.Hq).ToArray();
        if(deposit && !config.WorkshopDepositParts)
            throw new InvalidOperationException("Finished part deposits are off. The part stays in bags.");
        if(deposit && (j.Queue.PendingDeposit==0 || !work.Goals.ContainsKey(j.Queue.PendingDeposit)))
            throw new InvalidOperationException("The pending workshop part changed. Review the queue before resuming.");
        if(deposit && !tradable.Any(s=>s.Item==j.Queue.PendingDeposit))
            throw new InvalidOperationException("The finished tradable part is missing. Review bags and the last transfer before resuming.");
        if(!deposit && work.Goals.All(p=>tradable.Where(s=>s.Item==p.Key).Sum(s=>s.Quantity)>=p.Value)){
            work.Done=true;return true;
        }
        var left=work.KeepChest;
        var sources=!deposit && holder==WorkshopFrames.Chest && work.KeepChest.Count>0
            ?WeeklySparePlan.PickupSources(slots,work.KeepChest,out left):slots;
        var move=deposit?ChestTransferPlanner.Send(tradable,slots,work.Goals,RetrievalQuality.NqOnly):
            ChestTransferPlanner.Withdraw(sources.Where(s=>s.CanDeposit).ToArray(),tradable,work.Goals,RetrievalQuality.NqOnly);
        if(move==null){work.KeepChest=left;return true;}
        if(StorageOperationsPending())return false;
        EnsureChestMove();
        if(deposit){
            j.Queue.DepositInFlight=tradable.Where(s=>s.Item==move.Source.Item).Sum(s=>s.Quantity);
            SaveConfiguration();
        }
        j.Pending=move;j.PendingUntil=now.AddSeconds(15);
        chestMove!(InventoryManager.Instance(),(InventoryType)move.Source.Container,(ushort)move.Source.Slot,
            (InventoryType)move.Destination.Container,(ushort)move.Destination.Slot,move.Quantity);
        return false;
    }

    private void FinishPartStorage(FrameJob j,PartStorage work,DateTimeOffset now)
    {
        if(j.Pending!=null)throw new InvalidOperationException("A storage transfer is still pending.");
        frameRun=null;RequestStorageRefresh();
        if(!work.Deposit){
            if(spareDraft!=null)spareDraft.Pickup=null;
            roundStockRefresh=default;
            var bags=FrameBags().Where(s=>s.CanDeposit && !s.Hq).ToArray();
            var missing=work.Goals.Select(p=>(p.Key,Left:p.Value-bags.Where(s=>s.Item==p.Key).Sum(s=>s.Quantity)))
                .Where(p=>p.Left>0).Select(p=>$"{p.Left} × {SearchItemName(p.Key)}").ToArray();
            deliveryNotice=missing.Length==0?"Delivery stock collected. Review the live totals before starting.":
                "Still missing from accessible storage · "+string.Join(", ",missing);
            StopWorkshop(deliveryNotice);return;
        }
        if(!work.Done || j.Queue.PendingDeposit!=0)
            throw new InvalidOperationException("No free space in accessible FC tabs or enabled retainers. The part is still in bags. Free space and resume.");
        if(WorkshopBatchStored(j.Queue)){FinishWorkshopBatch(j.Queue);return;}
        if(WorkshopPolicy.Next(j.Queue)==null){StopWorkshop("Queue complete · last part stored on "+work.Last);return;}
        StartWorkshop(true,resumePrepared:true);
    }

    private bool WorkshopCargoBlocked(WorkshopDeliveryBoundary? boundary=null)
    {
        var q=config.WorkshopQueues.FirstOrDefault(x=>x.Character==Player.ContentId);
        if(boundary!=null)return !boundary.Matches(q) || !Player.IsLoaded || !FleetBagsLoaded() ||
            WorkshopUiBusy || workshopSplit!=null || workshopJourney!=null || workshopReturn!=null || frameRun!=null ||
            fleetRun!=null || HasSpareTransfer(Player.ContentId) || StorageOperationsPending() ||
            !CanOpenKitDelivery;
        if(q==null)return false;
        if(!WorkshopQueueBook.CanSwitch(q) || q.FrameBases>0)return true;
        if(WorkshopPolicy.Next(q)==null)return false;
        var parts=Enumerable.Range(1,40).Select(i=>WeeklyItem((ushort)i)).ToHashSet();
        return q.Items.SelectMany(e=>Enumerable.Repeat(e.ItemId,e.Quantity)).Skip(q.Completed).Any(parts.Contains);
    }

    private sealed record PickupView(string Company,DateTimeOffset At,long Revision,object? Locations,
        int RightsRevision,int FirstTab,RetrieverStock[]? Retainers,WorkshopPartPlan.PickupRecords Records);

    // A freshly opened tab may contain more than the recorded stock. If the
    // carrier is short at home, leave those additional copies in the FC as
    // well. KeepBags already excludes every copy allocated to KeepChest.
    private static Dictionary<uint,int> PickupHomeStock(UpgradeLoad? load,Func<uint,int> held)
    {
        if(load==null)return [];
        var keep=new Dictionary<uint,int>(load.KeepChest);
        foreach(var item in load.KeepBags){
            int shortfall=item.Quantity-held(item.ItemId);
            if(shortfall>0)keep[item.ItemId]=keep.GetValueOrDefault(item.ItemId)+shortfall;
        }
        return keep;
    }

    private WorkshopPartPlan.PickupRecords PickupLocations(SpareDelivery draft,SharedCharacter source)
    {
        // Use the same owner and merged pages as the plan. Never walk the entire
        // storage history per item or on every frame while the preview is open.
        var now=DateTimeOffset.UtcNow;
        var cache=draft.Pickup;
        var retainers=retrievalPreviewOwner==Player.ContentId?retrievalStock:null;
        var locations=config.SharedRoster?.ItemLocations;
        if(cache!=null && cache.Company==source.FcId && now<cache.At.AddSeconds(2))return cache.Records;
        long revision=DiscoveryReads().GatherStorageRevision;
        if(cache!=null && cache.Company==source.FcId && cache.Revision==revision &&
            cache.RightsRevision==fcAccessRevision && cache.FirstTab==config.WorkshopChestTab &&
            ReferenceEquals(cache.Locations,locations) && cache.Retainers==retainers && now<cache.At.AddSeconds(30))
            return cache.Records;
        var records=new WorkshopPartPlan.PickupRecords();
        var access=DisplayFleetAccess(source);
        var load=draft.Upgrade??draft.SpareHome;
        var pages=load?.PickupPages??RecordedSparePages();
        if(load!=null)load.PickupPages=null;
        records.Chest(pages,source.FcId,W.Fresh(access.ChestAt,now)?access.ChestMask:null,
            config.WorkshopChestTab,PickupHomeStock(load,id=>RoundOnHand(source.Id,new(id,false))??0),now);
        if(retainers!=null){
            var wanted=draft.Rows.SelectMany(r=>r.Goal).Select(i=>i.ItemId).ToHashSet();
            foreach(var r in retainers.Where(r=>!r.Hq && wanted.Contains(r.Item)))
                records.Retainer(r.Item,"Retainer "+r.Holder,r.Quantity,W.Fresh(r.At,now));
        }
        draft.Pickup=new(source.FcId,now,revision,locations,fcAccessRevision,config.WorkshopChestTab,retainers,records);
        return records;
    }

    private void DrawPartPickup(DeliveryItem[] missing,Dictionary<TradeItemKey,DeliveryItemEvidence> evidence)
    {
        if(missing.Length==0 || spareDraft is not {} draft || CurrentSharedCharacter() is not {} carrier)return;
        if(frameRun?.Storage!=null){ImGui.TextWrapped(workshopStatus);return;}
        var records=PickupLocations(draft,carrier);
        ImGui.Separator();
        ImGui.TextWrapped($"Still needed for this route · {missing.Sum(i=>(long)i.Quantity)} · {carrier.Name} checks storage on pickup.");
        ImGui.BeginDisabled(WorkshopUiBusy || !CanOpenKitDelivery || !Player.IsLoaded);
        if(ImGui.Button("Collect missing cargo · FC tabs + retainers")){
            var queue=WorkshopSaved();
            CheckFrameStart(queue,false);
            if(queue.PendingDeposit!=0 || queue.PendingCollection!=0)
                throw new InvalidOperationException("Finish the pending workshop receipt before picking up deliveries.");
            var bags=FrameBags();
            var goals=D.Sum(missing).ToDictionary(i=>i.ItemId,i=>i.Quantity+
                bags.Where(s=>s.Item==i.ItemId && s.CanDeposit && !s.Hq).Sum(s=>s.Quantity));
            int space=missing.Sum(i=>{
                var rows=bags.Where(s=>s.Item==i.ItemId && s.CanDeposit && !s.Hq).ToArray();
                int limit=Math.Max(1,(int)(DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>()
                    .GetRowOrDefault(i.ItemId)?.StackSize??1));
                return (Math.Max(0,i.Quantity-rows.Sum(s=>s.Limit-s.Quantity))+limit-1)/limit;
            });
            if(bags.Count(s=>s.Item==0)<space)
                throw new InvalidOperationException($"Need {space} free bag slots. Free space or select fewer FCs for this round.");
            workshopQueueRun=false;
            var work=new PartStorage(false,goals);
            if((draft.Upgrade??draft.SpareHome) is {} load){
                RefreshRoundStock(true);
                if(roundLiveRecipient!=carrier.Id || roundLiveBags==null || roundStock==null ||
                    FrameCompany().ToString()!=carrier.FcId || HasSpareTransfer(Player.ContentId))
                    throw new InvalidOperationException("Check the carrier, home FC and active swaps before pickup.");
                if(draft.Upgrade==null)ValidateSpareReview(draft.Review);
                var refreshed=draft.Upgrade==null?PreparedParts([]):
                    PreparedParts(queue.UpgradeBatches,load.Combined,load.PreferOwn,load.Boundary);
                if(refreshed.Stamp!=load.Stamp)
                    throw new InvalidOperationException("Fleet or FC stock changed. Reopen prepared deliveries before pickup.");
                work.KeepChest=PickupHomeStock(refreshed,id=>bags.Where(s=>s.Item==id && !s.Hq).Sum(s=>s.Quantity));
            }
            StartPartStorage(queue,work,DateTimeOffset.UtcNow);
        }
        ImGui.EndDisabled();
        bool split=ImGui.CollapsingHeader("Quantities by recipient");
        foreach(var item in missing){
            var info=evidence[new(item.ItemId,item.Hq)];
            string amount=info.Gaps.Any(g=>!g.Held.HasValue)?"Up to ":"";
            DrawItemLine(item.ItemId,$"{amount}{item.Quantity} × {DeliveryItemLabel(item)} · {info.Summary()} · "+
                records.Describe(item.ItemId,item.Quantity),item.Hq);
            if(!split)continue;
            ImGui.Indent();
            foreach(var gap in info.Gaps){
                var member=draft.Rows.FirstOrDefault(r=>r.Member.Id==gap.Recipient)?.Member.Label??"Recipient";
                string held=gap.Held is int n?$"{n} held":"bags unverified";
                ImGui.TextWrapped($"{member} · {held} · {gap.Assigned} allocated · {gap.Short} still needed"+
                    (gap.Earlier>0?$" · {gap.Earlier} used by earlier stops":"")+
                    (gap.Protected>0?$" · {gap.Protected} held for other upgrades":""));
            }
            ImGui.Unindent();
        }
    }
}
