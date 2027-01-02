using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using System.Numerics;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private enum FrameStep { CloseCraft, SurveyChest, SurveyBell, Plan, PullBell, PullChest, Ready, Yard, Supplier, Exchange, Leave, Return, Restore, Finish }
    private sealed class FrameJob(WorkshopQueueSave queue,ulong company,string house,FrameDemand[] demand)
    {
        public readonly WorkshopQueueSave Queue=queue;
        public readonly ulong Company=company;
        public readonly string House=house;
        public readonly uint World=Player.CurrentWorld.RowId;
        public readonly FrameDemand[] Demand=demand;
        public bool Recycle,BoundOnly,Craft,ActiveProject,IncludeChest=true;
        public FrameStep Step;
        public DateTimeOffset Deadline,ActionAt;
        public readonly List<FrameStock> Stock=[];
        public readonly List<FramePull> Pulls=[];
        public readonly Queue<FrameCost> Costs=new();
        public readonly Dictionary<uint,int> Received=new();
        public readonly Dictionary<ulong,int> Room=new();
        public readonly List<FramePull> Park=[],Parked=[];
        public readonly Queue<ulong> Holders=new();
        public bool Opened,Closing,UsingPort,ChestOwned,Walking,ShardTried,StageStarted;
        public int RetainerStep;
        public ChestStack[]? Sample;
        public ChestMove? Pending;
        public bool Parking;
        public readonly ChestReceiptWatch Receipt=new();
        public void TrackMove(ChestMove move,ulong holder,DateTimeOffset now)
        {
            Pending=move;
            Receipt.Arm(move,holder,now.AddSeconds(15));
        }
        public ulong Supplier;
        public bool Sent,Confirmed;
        public int Originals,Bound,Frames;
        public uint ShopIndex;
        public uint RequestId;
        public int HandInStep;
        public Task<Vector3[]>? Locations;
        public Vector3? SupplierApproach;
        public DateTimeOffset SupplierWaitSince;
        public string Shop="";
        public bool Travelling,UsingShard;
        public FrameDemand[] Batch=[];
        public PartStorage? Storage;
        public readonly WorkshopStationExit StationExit=new();
    }

    private FrameJob? frameRun;
    private bool frameReceiptRun;
    private int framesPreparedThrough;
    private static unsafe ulong FrameCompany()
    {
        var membership=InfoProxyFreeCompanyMember.Instance();
        return membership==null?0:membership->FreeCompanyId;
    }
    private void CheckFrameStart(WorkshopQueueSave q,bool bind)
    {
        if(!config.EnableWorkshop || !config.EnableRetriever || !Player.IsLoaded || q.Character!=Player.ContentId ||
            !OwnFleetWorkshop() || FrameCompany()==0 || Player.CurrentWorld.RowId!=Player.HomeWorld.RowId)
            throw new InvalidOperationException("Enable workshop automation and enter your own FC workshop on your home world.");
        if(WorkshopUiBusy || FrameConflict() || estateTrip!=null || estateHomeReturn!=null || nativeHousingTrip!=null ||
            VisibleFollowAddon("Request") || VisibleFollowAddon("SelectYesno") || VisibleFollowAddon("FreeCompanyChest") ||
            Conditions[ConditionFlag.OccupiedSummoningBell] || Conditions[ConditionFlag.InCombat])
            throw new InvalidOperationException("Finish the active operation or conversation first.");
        if(bind)WorkshopPolicy.BindForRun(q,Player.CurrentWorld.RowId,WorkshopHouse());
    }
    private bool FrameConflict()=>VentureBusy || fleetRun!=null || sellerRun.Running || TraderRunning ||
        retrievalRun.Running || organizeRunning || chestRunning || gearRouting || armoireRunning || craftingWithdrawalPending ||
        retainerGilRunning || gardenCareRun?.Running==true || gardenAutoPlantPlan!=null || gardenTendRoute!=null || nativeWorldTrip!=null;

    private void StartSpareFrames(WorkshopQueueSave q,FrameDemand[] selected,bool boundOnly,bool includeChest,bool craft)
    {
        if(selected.Length==0 || craft && (WorkshopPolicy.Next(q)!=null || q.PendingDeposit!=0 || q.PendingCollection!=0 || q.ReadyToCollect!=0 ||
            q.Items.Sum(e=>e.Quantity)+selected.Sum(d=>d.Quantity)>999))
            throw new InvalidOperationException("Finish or clear the existing queue and leave room for the selected projects.");
        if(ReadWorkshopPhase()!=null || VisibleFollowAddon("CompanyCraftRecipeNoteBook"))
            throw new InvalidOperationException("Close the fabrication station before recycling spare parts.");
        CheckFrameStart(q,craft);
        var job=new FrameJob(q,FrameCompany(),WorkshopHouse(),selected){Recycle=true,BoundOnly=boundOnly,IncludeChest=includeChest,Craft=craft};
        workshopRunning=true;workshopQueueRun=false;workshopActive=q;workshopSingleDelivery=false;
        framesPreparedThrough=0;frameRun=job;PauseWorkshop(true);
        FrameStage(job,FrameStep.CloseCraft,DateTimeOffset.UtcNow);
    }

    private bool PrepareAutomaticFrames(DateTimeOffset now)
    {
        var q=workshopActive!;
        if(q.Completed<framesPreparedThrough || q.FrameBases>0 || WorkshopPolicy.Next(q) is not {} next)return false;
        var recipes=WorkshopFrameRecipes();
        if(!recipes.TryGetValue(next.ItemId,out var recipe)){
            if(Enumerable.Range(21,20).Any(id=>WeeklyItem((ushort)id)==next.ItemId))
                throw new InvalidOperationException("Could not verify the modified part's frame recipe.");
            return false;
        }
        var live=ReadWorkshopPhase();
        if(live!=null){
            if(live.ItemId!=next.ItemId)throw new InvalidOperationException("The active workshop project differs from the queue.");
            var supplies=live.Rows.Concat(retrievalCatalog!.Projects[live.ItemId].Phases.Skip(live.Phase+1).SelectMany(p=>p));
            if(!supplies.Any(s=>s.ItemId==recipe.Frame && s.RemainingQuantity>0))return false;
        }
        var limit=live!=null?1:Math.Max(1,FrameBags().Count(s=>s.Item==0)-1);
        if(workshopBatchThrough is {} end)limit=Math.Min(limit,Math.Max(1,end-q.Completed));
        var batch=WorkshopFrames.Batch(q,recipes,limit);
        if(batch.Length==0)throw new InvalidOperationException("The current frame group changed. Review the next project.");
        if(batch.All(d=>RetrievalHeld(d.Recipe.Frame)>=d.Quantity)){
            framesPreparedThrough=q.Completed+batch.Sum(d=>d.Quantity);return false;
        }
        if(!OwnFleetWorkshop() || FrameCompany()==0 || FrameConflict() || estateTrip!=null || nativeHousingTrip!=null)
            throw new InvalidOperationException("Wait for the current routine to finish and verify your FC workshop.");
        frameRun=new(q,FrameCompany(),WorkshopHouse(),batch){ActiveProject=live!=null};
        FrameStage(frameRun,FrameStep.CloseCraft,now);
        return true;
    }
    private void FrameStage(FrameJob j,FrameStep step,DateTimeOffset now)
    {
        j.Step=step;j.Deadline=now.AddMinutes(step is FrameStep.Yard or FrameStep.Supplier or FrameStep.Return?6:2);
        j.StageStarted=j.Closing=j.Opened=false;j.RetainerStep=0;j.Sample=null;j.Holders.Clear();j.ActionAt=default;
        if(j.Storage is {} storage){
            workshopStatus=(storage.Deposit?"Storing workshop part":"Collecting delivery stock")+" · "+(step switch{
                FrameStep.SurveyChest=>"checking FC tabs",FrameStep.SurveyBell=>"checking retainers",
                FrameStep.Finish=>"checking receipts",_=>"preparing"});
            return;
        }
        workshopStatus=step switch{
            FrameStep.CloseCraft=>"Frames · checking loose stock",
            FrameStep.SurveyChest=>"Frames · checking FC chest permissions and stock",
            FrameStep.SurveyBell=>"Frames · checking live retainer stock and binding",
            FrameStep.Plan=>"Frames · matching spares to recipes",
            FrameStep.PullBell=>"Frames · separating copies and withdrawing from retainers",
            FrameStep.PullChest=>"Frames · withdrawing from FC chest",
            FrameStep.Ready=>"Frames · verifying stock in bags",
            FrameStep.Yard or FrameStep.Supplier=>"Frames · travelling to the Material Supplier",
            FrameStep.Exchange=>"Frames · checking supplier prices",
            FrameStep.Leave or FrameStep.Return=>"Frames · returning to the FC workshop",
            FrameStep.Restore=>"Frames · returning protected spares to bags",
            _=>"Frames · checking receipts"};
    }
    private unsafe string CancelFrameRun(string reason)
    {
        frameReceiptRun=false;
        framesPreparedThrough=0;
        if(frameRun is not {} j)return reason;
        frameRun=null;
        if(j.UsingPort)retrievalPort.Release();
        if(j.ChestOwned && VisibleFollowAddon("FreeCompanyChest"))CloseSellerAddon("FreeCompanyChest");
        if(j.Travelling && estateTrip!=null)StopEstateTravel(reason);
        if(j.UsingShard && nativeHousingTrip!=null)StopNativeHousing(reason);
        if(j.Walking)StopIndependentWalk(reason);
        if(j.Parked.Count!=0)reason+=" · Protected copies on "+string.Join(", ",j.Parked.Select(p=>StorageRetainerName(p.Holder)).Distinct());
        if(j.Sent || j.Pending!=null)reason+=" · Check the last transfer or exchange before restarting.";
        if(j.Received.Count!=0)reason+=" · "+j.Received.Values.Sum()+" frame(s) received.";
        return reason;
    }
    private unsafe bool ReadyForPartDeposit(FrameJob j,PartStorage storage,DateTimeOffset now)
    {
        if(!WorkshopPolicy.CanDeposit(j.Queue,config.WorkshopDepositParts) ||
            storage.Goals.Count!=1 || storage.Goals.GetValueOrDefault(j.Queue.PendingDeposit)!=1)
            throw new InvalidOperationException("Finished part deposit changed. Review the queue before resuming.");
        return WorkshopStationClear(j.StationExit,now,"Storing workshop part");
    }

    private unsafe bool WorkshopStationClear(WorkshopStationExit exit,DateTimeOffset now,string activity)
    {
        var menu=SellerAddon("SelectString");
        var book=SellerAddon("CompanyCraftRecipeNoteBook");
        var parts=SellerAddon("SubmarinePartsMenu");
        bool occupied=menu!=null || book!=null || parts!=null;
        if(exit.Ready(now,occupied))return true;
        workshopStatus=activity+" · leaving the Fabrication Station";
        if(!occupied)return false;
        if(workshopWalking){workshopWalking=false;StopIndependentWalk("Closing the Fabrication Station");}
        if(menu!=null){
            if(!menu->IsReady)return false;
            var choices=TransportChoices(menu);
            if(choices.Count==0)return false;
            int quit=WorkshopStationExit.ExitIndex(choices);
            if(quit<0)throw new InvalidOperationException("Close the unrelated conversation before continuing.");
            if(exit.TryClose(now))SelectTravelChoice(menu,quit);
        }else if(book!=null){
            if(book->IsReady && exit.TryClose(now))CloseSellerAddon("CompanyCraftRecipeNoteBook");
        }else if(parts!=null && parts->IsReady && exit.TryClose(now))CloseSellerAddon("SubmarinePartsMenu");
        return false;
    }
    private unsafe void TickFrameRun(FrameJob j,DateTimeOffset now)
    {
        if(!config.EnableWorkshop || !config.EnableRetriever || !workshopRunning || (j.Storage==null && !j.Recycle && !j.Queue.AutoFrames) ||
            j.Pending==null && now>j.Deadline)
            throw new InvalidOperationException("Stopped while "+workshopStatus+". Check the last action before resuming.");
        if(j.Pending is {} sent && j.Receipt.Recheck(sent,now))
        {
            // Require a new stable sample from this holder, even when
            // the previous page looked unchanged for the entire wait.
            j.Sample=null;
            workshopStatus=$"Rechecking workshop storage slots · {j.Receipt.Rechecks}/2";
            RecordTravelPrompt("Rechecking workshop storage",new{j.Step,j.Receipt.Rechecks,sent});
        }
        PauseWorkshop(true);
        if(Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51])return;
        if(!Player.IsLoaded || Player.ContentId!=j.Queue.Character || Player.CurrentWorld.RowId!=j.World || Player.HomeWorld.RowId!=j.World ||
            Conditions[ConditionFlag.InCombat] || Conditions[ConditionFlag.BoundByDuty] || FrameConflict() ||
            (!j.Travelling && estateTrip!=null) || (!j.UsingShard && nativeHousingTrip!=null))
            throw new InvalidOperationException("Frames stopped · character, world or active routine changed.");
        if(FrameCompany()==0 || HelperInCutscene() || !FleetBagsLoaded() || StorageOperationsPending())return;
        bool inWorkshop=(int)j.Step<=(int)FrameStep.Ready || (int)j.Step>=(int)FrameStep.Restore;
        if(config.VoyageSpareLoans.Values.SelectMany(items=>items).Any(l=>l.Operator==j.Queue.Character &&
            j.Demand.Any(d=>d.Recipe.Normal==l.Item)) || config.PendingVoyageExchanges.ContainsKey(j.Company.ToString()))
            throw new InvalidOperationException("Finish the pending submarine exchange and return borrowed parts before making frames.");
        if(FrameCompany()!=j.Company || inWorkshop && (!OwnFleetWorkshop() || WorkshopHouse()!=j.House))
            throw new InvalidOperationException("Frames stopped · FC or workshop changed.");
        if(j.Step is not (FrameStep.Exchange or FrameStep.Return or FrameStep.Yard or FrameStep.Supplier) &&
            (VisibleFollowAddon("SelectYesno") || VisibleFollowAddon("Request")))
            throw new InvalidOperationException("Close the unrelated prompt before resuming.");
        if(j.Storage is {Deposit:true} storage && j.Step is (FrameStep.CloseCraft or FrameStep.SurveyChest) &&
            !j.ChestOwned && !j.Opened && !j.Closing && j.Pending==null && SellerAddon("FreeCompanyChest")==null &&
            !ReadyForPartDeposit(j,storage,now))return;
        switch(j.Step){
            case FrameStep.CloseCraft:
                if(j.Storage is not {Deposit:true}){
                    foreach(var name in new[]{"CompanyCraftRecipeNoteBook","SubmarinePartsMenu"})
                        if(SellerAddon(name)!=null){CloseSellerAddon(name);return;}
                    var menu=SellerAddon("SelectString");
                    if(menu!=null){
                        var quit=TransportChoices(menu).FindIndex(s=>s=="Nothing.");
                        if(quit<0 || j.Recycle)throw new InvalidOperationException("Close the current conversation first.");
                        SelectTravelChoice(menu,quit);return;
                    }
                }
                j.Stock.Clear();j.Room.Clear();j.Pulls.Clear();j.Park.Clear();
                // All requested bound originals are already isolated in bags.
                // No chest, bell or other character's inventory is needed.
                bool local=j.Recycle && WorkshopFrames.BoundInBags(j.Demand,j.Received,
                    id=>(RetrievalHeld(id),RetrievalHeld(id,RetrievalQuality.Any,3)));
                FrameStage(j,local?FrameStep.Plan:j.IncludeChest?FrameStep.SurveyChest:FrameStep.SurveyBell,now);break;
            case FrameStep.SurveyChest:case FrameStep.PullChest:TickFrameChest(j,now);break;
            case FrameStep.SurveyBell:case FrameStep.PullBell:case FrameStep.Restore:TickFrameBell(j,now);break;
            case FrameStep.Plan:PlanFrameStock(j,now);break;
            case FrameStep.Ready:
                if(j.Pulls.Count!=0 || j.Park.Count!=0 || j.Pending!=null)throw new InvalidOperationException("A planned transfer did not finish.");
                if(j.Costs.Count==0){FrameStage(j,FrameStep.Finish,now);break;}
                foreach(var cost in j.Costs.GroupBy(c=>c.Recipe)){
                    var offer=cost.First() with{Quantity=cost.Sum(c=>c.Quantity)};
                    if(!WorkshopFrames.Isolated(offer,RetrievalHeld(offer.Recipe.Normal),RetrievalHeld(offer.Recipe.Normal,RetrievalQuality.Any,3)))
                        throw new InvalidOperationException("Mixed or missing originals · check "+ExchangeItemName(offer.Recipe.Normal));
                }
                FrameStage(j,FrameStep.Yard,now);break;
            case FrameStep.Finish:
                if(j.Storage is {} stock)FinishPartStorage(j,stock,now);
                else FinishFrames(j,now);
                break;
            default:TickFrameSupplier(j,now);break;
        }
    }

    private void FinishFrames(FrameJob j,DateTimeOffset now)
    {
        var q=j.Queue;
        if(j.Parked.Count!=0 || j.Pending!=null)throw new InvalidOperationException("Check the protected spare parts on your retainer.");
        if(j.Recycle){
            var done=j.Received.Values.Sum();
            if(j.Batch.Length>0 && j.Batch.Any(d=>j.Received.GetValueOrDefault(d.Recipe.Modified)<d.Quantity)){
                FrameStage(j,FrameStep.CloseCraft,now);return;
            }
            if(!j.Craft || done==0){
                frameRun=null;
                StopWorkshop($"Spare parts · {done} frames received from up to {j.Demand.Sum(d=>d.Quantity)} originals. Kept one bound copy per normal part. Ineligible or missing copies skipped.");return;
            }
            if(WorkshopPolicy.Next(q)!=null)throw new InvalidOperationException("The queue changed. Frames retained in bags.");
            AddWorkshopProjects(j.Received.Select(x=>new RetrievalEntry(x.Key,retrievalCatalog!.Projects[x.Key].Name,x.Value)).ToArray());
            // These projects are fully covered by confirmed receipts. No consent
            // to consume other originals is implied by this standalone run.
            framesPreparedThrough=q.Completed+done;
            frameReceiptRun=true;
            workshopNeedsPreparation=true;
        }else if(q.FrameBases==0){
            if(!j.Demand.All(d=>RetrievalHeld(d.Recipe.Frame)>=d.Quantity)){
                if(j.Batch.Length==0)throw new InvalidOperationException("Frame quantities changed. Verify bags before resuming.");
                FrameStage(j,FrameStep.CloseCraft,now);return;
            }
            framesPreparedThrough=q.Completed+j.Demand.Sum(d=>d.Quantity);
        }
        frameRun=null;
        StartWorkshop(true,resumePrepared:true);
        if(workshopRunning)workshopNeedsPreparation=true;
    }
}
