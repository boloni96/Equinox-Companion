using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private Dalamud.Game.ClientState.Objects.Types.IGameObject WorkshopSummoningBell(Vector3 position)=>
        Objects.Where(o=>o.IsTargetable && o.ObjectKind is ObjectKind.EventObj or ObjectKind.EventNpc &&
            string.Equals(DataManager.GetExcelSheet<Lumina.Excel.Sheets.EObjName>(Dalamud.Game.ClientLanguage.English)
                .GetRowOrDefault(o.BaseId)?.Singular.ToString(),"summoning bell",StringComparison.OrdinalIgnoreCase))
            .OrderBy(o=>Vector3.DistanceSquared(position,o.Position)).FirstOrDefault()
            ??throw new InvalidOperationException("The workshop summoning bell is unavailable.");

    private ChestStack[] FrameBags()=>Enumerable.Range(0,4).SelectMany(i=>ReadChestContainer((uint)i)).ToArray();

    private static void SurveyFrames(FrameJob j,ulong holder,ChestStack[] slots)
    {
        foreach(var slot in slots.Where(s=>s.Item!=0 && s.Quantity>0)){
            bool original=j.Demand.Any(d=>d.Recipe.Normal==slot.Item);
            if(original || j.Demand.Any(d=>d.Recipe.Frame==slot.Item))
                j.Stock.Add(new(holder,slot.Item,slot.Quantity,original && !slot.CanDeposit));
        }
    }
    private void PlanFrameStock(FrameJob j,DateTimeOffset now)
    {
        var bags=FrameBags();
        SurveyFrames(j,WorkshopFrames.Bags,bags);
        int space=bags.Count(s=>s.Item==0);
        var demand=j.Demand;
        var automatic=!j.Recycle && j.Storage==null && workshopQueueRun &&
            workshopCycle is {Stage:BatchStage.TurnIn,FollowUp:WorkshopBatchFollowUp.Artisan} run &&
            run.Queue==j.Queue && run.Automatic && workshopBatchThrough==run.End;
        var reserve=FrameSpareReserve(j.Company.ToString(),j.Queue.Character,automatic);
        if(j.Recycle){
            var available=WorkshopFrames.Spendable(j.Stock.ToArray(),reserve);
            demand=j.Demand.Select(d=>d with{Quantity=Math.Min(
                d.Quantity-j.Received.GetValueOrDefault(d.Recipe.Modified),
                available.Where(s=>s.Item==d.Recipe.Normal && (!j.BoundOnly || s.Bound)).Sum(s=>s.Quantity))})
                .Where(d=>d.Quantity>0).ToArray();
            if(demand.Length==0){j.Batch=[];FrameStage(j,FrameStep.Finish,now);return;}
            // Limit each trip by bag capacity. The original selection remains a
            // hard upper bound across all visits, including mixed binding classes.
            int left=Math.Max(1,space-1);
            var window=new List<FrameDemand>();
            foreach(var d in demand){
                if(left==0)break;
                int count=Math.Min(left,d.Quantity);left-=count;
                window.Add(d with{Quantity=count});
            }
            j.Batch=demand.Select(d=>d with{Quantity=d.Quantity+j.Received.GetValueOrDefault(d.Recipe.Modified)}).ToArray();
            demand=window.ToArray();
        }
        var plan=WorkshopFrames.Allocate(demand,j.Stock.ToArray(),j.Recycle,j.BoundOnly,reserve);
        if(plan.Missing.Length>0){
            if(j.Recycle || j.ActiveProject)throw new InvalidOperationException("Provide the missing original for the active project · "+ExchangeItemName(plan.Missing[0].Recipe.Normal));
            var bases=plan.Missing.Select(m=>new RetrievalEntry(m.Recipe.Normal,retrievalCatalog!.Projects[m.Recipe.Normal].Name,m.Quantity)).ToArray();
            Dictionary<uint,int>? coverage=null;
            if(automatic)
            {
                var cycle=workshopCycle!;
                if(j.Queue!=workshopActive || j.Queue!=WorkshopSaved() || j.World!=cycle.World ||
                    cycle.Character!=Player.ContentId || cycle.Company!=0 && j.Company!=cycle.Company ||
                    j.House!=j.Queue.House || cycle.Quality!=workshopWithdrawQuality || !config.WorkshopDepositParts ||
                    j.Pending!=null || j.Sent || j.Parked.Count!=0 || j.UsingPort || ReadWorkshopPhase()!=null ||
                    !WorkshopBatchPolicy.CanReplanFrames(j.Queue,cycle.FollowUp,cycle.Start,cycle.End,
                        cycle.Remaining,WorkshopBatchPolicy.Window(j.Queue,WeeklyItem,null)))
                    throw new InvalidOperationException("Workshop or frame order changed. Verify the batch before adding originals.");
                coverage=WorkshopBatchPolicy.FrameCoverage(cycle.FrameCoverage,demand,plan.Missing);
            }
            WorkshopFrames.InsertBases(j.Queue,bases);
            // Moving an existing general project can change the order without
            // changing the queue length. Invalidate the old range in both cases.
            bool bounded=workshopBatchThrough!=null;
            if(bounded)
            {
                workshopCycle=null;
                j.Queue.BatchCheckpoint=null;
                workshopPinnedCount=0;
            }
            framesPreparedThrough=0;workshopPreparation=null;SaveConfiguration();
            RecordTravelPrompt("Queued missing frame originals",new{bases,automatic,
                stock=j.Stock,local=reserve.Local,outbound=reserve.Outbound,demand});
            if(coverage!=null)
            {
                ReplanFrameOriginals(j.Queue,coverage);
                return;
            }
            if(workshopBatchThrough!=null)
            {
                StopWorkshop("Extra frame originals needed · review the updated Artisan batch. Modified parts remain queued.");
                return;
            }
            FrameStage(j,FrameStep.Finish,now);return;
        }
        if(!j.Recycle)j.Batch=plan.AnotherPass?demand:[];
        foreach(var cost in plan.Trades)
            for(int i=0;i<cost.Quantity;i++)j.Costs.Enqueue(cost with{Quantity=1});
        foreach(var (item,count) in plan.Park){
            bool protectBound=!plan.Trades.Single(t=>t.Recipe.Normal==item).Bound;
            int toPark=count;
            foreach(var id in j.Room.Keys.OrderByDescending(k=>j.Room[k]).ToArray()){
                int slots=Math.Min(j.Room[id],toPark);
                if(slots==0)continue;
                j.Park.Add(new(id,item,slots,protectBound));j.Room[id]-=slots;toPark-=slots;
                if(toPark==0)break;
            }
            if(toPark>0)throw new InvalidOperationException("Make room on a personal retainer to protect spare copies of "+ExchangeItemName(item)+".");
        }
        j.Pulls.AddRange(plan.Pulls);
        // Each withdrawn part can need a whole slot. Leave room for the
        // supplier's first receipt before the original slot becomes free.
        if(space<plan.Pulls.Sum(p=>p.Quantity)+(j.Costs.Count>0?1:0))
            throw new InvalidOperationException("Free bag space for the selected originals and one frame, then resume.");
        RecordTravelPrompt("Workshop frame allocation",new{plan.Trades,plan.Pulls,plan.Park,j.BoundOnly,keepBoundPerNormal=1,reserve.Local,reserve.Outbound});
        FrameStage(j,FrameStep.PullBell,now);
    }

    private void ReplanFrameOriginals(WorkshopQueueSave queue,Dictionary<uint,int> coverage)
    {
        ReleaseWorkshopRun("Rechecking materials for frame originals");
        ResetWorkshopMaterialPreviews();
        workshopView=2;
        if(workshopSplit is {Automatic:true} split && ReferenceEquals(split.Queue,queue)){
            var next=WorkshopBatchPolicy.Window(queue,WeeklyItem,null);
            if(next.Current!=WorkshopChapter.Originals || next.Length<queue.FrameBases ||
                next.Remaining.Take(queue.FrameBases).Any(p=>p.Purpose!=WorkshopPurpose.FrameOriginal ||
                    p.WorkshopGroup!=split.Group))
                throw new InvalidOperationException("The new originals do not match this group. Check the schedule.");
            split.Source=queue.Items;split.Done=queue.Completed;split.Coverage=coverage;
            split.Total=queue.Items.Sum(e=>e.Quantity);
            split.WaveLimit=int.MaxValue;split.TurnLimit=queue.FrameBases;
            split.PriorCrafts=long.MaxValue;split.Gathered=split.Preparing=false;
            split.BeforeGather=[];
            split.Waiting=true;split.Ready=DateTimeOffset.UtcNow.AddSeconds(2);
            workshopStatus=$"Added {queue.FrameBases} frame originals · checking the next load";
            return;
        }
        var batch=ReadWorkshopBatch(queue.FrameBases);
        if(batch.Window.Current!=WorkshopChapter.Originals || batch.Count>queue.FrameBases ||
            batch.Window.Remaining.Take(batch.Count).Any(e=>e.Purpose!=WorkshopPurpose.FrameOriginal))
            throw new InvalidOperationException("Frame original order changed. Check the remaining projects.");
        SelectWorkshopBatch(batch);
        // Fresh floors leave the already-crafted modified turn-ins in bags.
        // Review allocates complete HQ/NQ sets and only requests the balance.
        BeginWorkshopCycle(batch,frameCoverage:coverage);
        RememberWorkshopBatch();
        workshopStatus=$"Replanned · {batch.Count} frame originals · checking existing materials";
        RecordTravelPrompt("Workshop frame batch replanned",new{queue.Completed,queue.FrameBases,
            batch.Count,batch.Space.Free,withdraw=batch.Materials.Plan.Withdraw.Length,
            crafts=batch.Materials.Plan.Steps.Sum(s=>(long)s.Crafts)});
    }
    private static bool FrameStable(FrameJob j,ChestStack[] slots)
    {
        if(j.Sample!=null && j.Sample.SequenceEqual(slots))return true;
        j.Sample=slots;return false;
    }
    private unsafe void TickFrameChest(FrameJob j,DateTimeOffset now)
    {
        bool scan=j.Step==FrameStep.SurveyChest;
        var next=scan?FrameStep.SurveyBell:FrameStep.Ready;
        if(!scan && !j.StageStarted && !j.Pulls.Any(p=>p.Holder==WorkshopFrames.Chest)){
            FrameStage(j,next,now);return;
        }
        var addon=SellerAddon("FreeCompanyChest");
        if(j.Closing){
            if(addon!=null){CloseSellerAddon("FreeCompanyChest");return;}
            j.ChestOwned=false;
            // Fully covered by existing frames. No original will be needed.
            if(j.Storage is {} stock){
                if(stock.Done || stock.Deposit && !config.WorkshopRetainerOverflow)next=FrameStep.Finish;
            }else if(scan && !j.Recycle && j.Demand.All(d=>RetrievalHeld(d.Recipe.Frame)+
                j.Stock.Where(s=>s.Item==d.Recipe.Frame).Sum(s=>s.Quantity)>=d.Quantity))next=FrameStep.Plan;
            FrameStage(j,next,now);return;
        }
        if(addon==null){
            if(j.Opened)throw new InvalidOperationException("The company chest closed unexpectedly.");
            if(now<j.ActionAt || Objects.LocalPlayer is not {} self)return;
            var chest=FindWorkshopChest(self.Position)??throw new InvalidOperationException("The company chest is unavailable.");
            if(ApproachWorkshopTarget(chest,4,now) && HousingInteract(chest)){
                j.ChestOwned=true;j.ActionAt=now.AddSeconds(3);
            }
            return;
        }
        if(!j.ChestOwned)throw new InvalidOperationException("Close the existing chest before starting the workshop.");
        if(!addon->IsReady || *((byte*)addon+0x4EC)!=0 || *((byte*)addon+0x4F4)!=0)return;
        if(!j.StageStarted){
            j.StageStarted=j.Opened=true;
            foreach(var tab in WorkshopPartPlan.StorageTabs(j.Storage==null?1:config.WorkshopChestTab,ChestAccess))j.Holders.Enqueue(tab);
            BeginChestPage(now);
        }
        if(j.Holders.Count==0 || !scan && j.Pending==null && !j.Pulls.Any(p=>p.Holder==WorkshopFrames.Chest)){
            if(!scan && j.Pulls.Any(p=>p.Holder==WorkshopFrames.Chest))throw new InvalidOperationException("FC chest stock or withdrawal access changed.");
            j.Closing=true;return;
        }
        var page=(uint)j.Holders.Peek();
        if(ChestAccess(page)!=3)throw new InvalidOperationException("FC chest tab permissions changed.");
        if(!ChestPageSelected(page,now) || !TryReadReadyCompanyChest(out var company,out var current,out var slots) ||
            current!=page || company!=j.Company || !FrameStable(j,slots))return;
        if(j.Storage is {} work){
            workshopStatus=(work.Deposit?"Storing finished part":"Collecting delivery stock")+" · FC tab "+(page-19999);
            if(!MoveWorkshopStock(j,work,WorkshopFrames.Chest,slots,now))return;
            if(work.Done)j.Closing=true;
        }else if(scan)SurveyFrames(j,WorkshopFrames.Chest,slots);
        else if(!FrameTransfers(j,WorkshopFrames.Chest,slots,now))return;
        j.Holders.Dequeue();j.Sample=null;BeginChestPage(now);j.Deadline=now.AddMinutes(1);
    }
    private unsafe void TickFrameBell(FrameJob j,DateTimeOffset now)
    {
        bool scan=j.Step==FrameStep.SurveyBell,restore=j.Step==FrameStep.Restore;
        var next=j.Storage!=null?FrameStep.Finish:scan?FrameStep.Plan:restore?FrameStep.Finish:FrameStep.PullChest;
        if(!j.StageStarted && !scan && (restore?j.Parked.Count==0:j.Park.Count==0 && !j.Pulls.Any(p=>p.Holder>1))){
            FrameStage(j,next,now);return;
        }
        if(j.Closing){
            if(SellerAddon("RetainerList")!=null){CloseSellerAddon("RetainerList");return;}
            if(Conditions[ConditionFlag.OccupiedSummoningBell])return;
            FrameStage(j,next,now);return;
        }
        if(!j.StageStarted){
            if(SellerAddon("RetainerList")==null){
                if(now<j.ActionAt || Conditions[ConditionFlag.OccupiedSummoningBell] || Objects.LocalPlayer is not {} self)return;
                var bell=WorkshopSummoningBell(self.Position);
                if(ApproachWorkshopTarget(bell,4,now) && HousingInteract(bell))j.ActionAt=now.AddSeconds(3);
                return;
            }
            if(!Conditions[ConditionFlag.OccupiedSummoningBell] || !SellerAddon("RetainerList")->IsReady)return;
            var manager=RetainerManager.Instance();
            if(manager==null || !manager->IsReady)return;
            var ids=ReadSellerRetainers().Select(r=>r.Id).Where(id=>id>1).Distinct().ToArray();
            if(ids.Length==0 && retrievalStock.Length>0)return;
            if(scan && retrievalStock.Any(s=>s.Retainer>1 && !ids.Contains(s.Retainer) &&
                j.Demand.Any(d=>s.Item==d.Recipe.Normal || s.Item==d.Recipe.Frame)))
                throw new InvalidOperationException("A recorded retainer with relevant stock is missing. Refresh retainers before continuing.");
            if(scan)foreach(var id in ids){
                // Frame surveys and spare part pickups only read ordinary slots.
                // Preserve room for parking. Deposits and restores still open
                // and verify the actual target before submitting a transfer.
                if(j.Storage?.Deposit!=true && EmptyOnRetainerList(id)){
                    if(j.Storage==null)j.Room[id]=175;
                    continue;
                }
                j.Holders.Enqueue(id);
            }
            else{
                var selected=restore?j.Parked:j.Park.Concat(j.Pulls).ToList();
                foreach(var id in selected.Select(p=>p.Holder).Where(x=>x>1).Distinct()){
                    if(!ids.Contains(id))throw new InvalidOperationException("The retainer list changed.");
                    j.Holders.Enqueue(id);
                }
            }
            retrievalPort.Character=Player.ContentId;retrievalPort.World=j.World;retrievalPort.Quality=RetrievalQuality.Any;
            retrievalPort.GearFilter=false;retrievalPort.TradeFilter=0;
            j.StageStarted=j.UsingPort=true;
        }
        if(!retrievalPort.ContextMatches || !retrievalPort.Prepare())return;
        if(j.Holders.Count==0){
            retrievalPort.Release();j.UsingPort=false;j.Closing=true;return;
        }
        var holder=j.Holders.Peek();
        workshopStatus=j.Storage is {} work?(work.Deposit?"Storing finished part on ":"Collecting from ")+StorageRetainerName(holder):
            "Frames · "+(scan?"checking ":restore?"restoring protected copies from ":"withdrawing from ")+StorageRetainerName(holder);
        switch(j.RetainerStep){
            case 0:if(retrievalPort.Select(holder))j.RetainerStep=1;return;
            case 1:if(retrievalPort.OpenInventory(holder))j.RetainerStep=2;return;
            case 2:
                if(!RetrieverActive(holder) || retrievalPort.Read(holder)==null)return;
                var slots=Enumerable.Range(10000,7).SelectMany(i=>ReadChestContainer((uint)i)).ToArray();
                if(!FrameStable(j,slots) || j.Pending==null && !CaptureRetainerBeforeClose())return;
                if(j.Storage is {} job){
                    if(!MoveWorkshopStock(j,job,holder,slots,now))return;
                }else if(scan){
                    SurveyFrames(j,holder,slots);j.Room[holder]=slots.Count(s=>s.Item==0);
                }else if(!FrameTransfers(j,holder,slots,now))return;
                j.RetainerStep=3;return;
            case 3:
                if(!RetrieverActive(holder) || !CaptureRetainerBeforeClose())return;
                j.RetainerStep=4;return;
            case 4:
                if(!retrievalPort.Close(holder))return;
                j.Holders.Dequeue();
                if(j.Storage?.Done==true)j.Holders.Clear();
                j.RetainerStep=0;j.Sample=null;j.Deadline=now.AddMinutes(1);return;
        }
    }

    // Match the current live slot and its binding at submission. At most one
    // transfer may be outstanding. A late or ambiguous receipt stops the run.
    private unsafe bool FrameTransfers(FrameJob j,ulong holder,ChestStack[] storage,DateTimeOffset now)
    {
        bool restore=j.Step==FrameStep.Restore;
        var bags=FrameBags();
        bool parking=j.Pending!=null?j.Parking:!restore && j.Park.Any(p=>p.Holder==holder);
        var requests=restore?j.Parked:parking?j.Park:j.Pulls;
        var from=parking?bags:storage;var to=parking?storage:bags;
        if(j.Pending is {} move){
            var src=from.Single(s=>s.Container==move.Source.Container && s.Slot==move.Source.Slot);
            var dst=to.Single(s=>s.Container==move.Destination.Container && s.Slot==move.Destination.Slot);
            if(!ChestTransferPlanner.Confirmed(move,src,dst))return false;
            var request=requests.First(p=>p.Holder==holder && p.Item==move.Source.Item &&
                p.Bound==(!move.Source.CanDeposit && j.Demand.Any(d=>d.Recipe.Normal==p.Item)));
            if(j.Demand.Any(d=>d.Recipe.Normal==dst.Item) && request.Bound==dst.CanDeposit)
                throw new InvalidOperationException("Unexpected binding after a part transfer.");
            requests.Remove(request);
            if(request.Quantity>move.Quantity)requests.Add(request with{Quantity=request.Quantity-move.Quantity});
            if(parking)j.Parked.Add(request with{Quantity=move.Quantity});
            j.Pending=null;j.Sample=null;j.Deadline=now.AddMinutes(1);
            RecordTravelPrompt("Confirmed frame stock move",new{holder,parking,restore,move});
            return false;
        }
        foreach(var p in requests.Where(p=>p.Holder==holder)){
            var original=j.Demand.Any(d=>d.Recipe.Normal==p.Item);
            var src=from.FirstOrDefault(s=>s.Item==p.Item && s.Quantity>0 && (!original || p.Bound!=s.CanDeposit));
            if(src==null){
                if(holder==WorkshopFrames.Chest)continue;
                throw new InvalidOperationException("Stock or binding changed for "+ExchangeItemName(p.Item)+". Check bags and resume.");
            }
            var dst=to.FirstOrDefault(s=>s.Item==p.Item && s.Hq==src.Hq && s.Quantity<s.Limit)??to.FirstOrDefault(s=>s.Item==0)
                ??throw new InvalidOperationException("Make room for "+ExchangeItemName(p.Item)+".");
            var count=Math.Min(Math.Min(src.Quantity,p.Quantity),dst.Item==0?src.Limit:dst.Limit-dst.Quantity);
            if(count<1 || StorageOperationsPending() || holder>1 && !RetrieverActive(holder))return false;
            EnsureChestMove();j.Pending=new(src,dst,count);j.Parking=parking;j.PendingUntil=now.AddSeconds(15);
            chestMove!(InventoryManager.Instance(),(InventoryType)src.Container,(ushort)src.Slot,(InventoryType)dst.Container,(ushort)dst.Slot,count);
            return false;
        }
        return true;
    }
}
