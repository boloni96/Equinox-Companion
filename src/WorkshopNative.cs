using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private enum WorkshopStage { Browse, ProjectList, ProjectConfirm, Request, Slot, Inserted, DeliveryConfirm, Receipt, MenuTransition, CollectConfirm, CollectionReceipt }
    private bool workshopRunning,workshopQueueRun,workshopHq,workshopHqConfirmed;
    // While Artisan owns the craft, the fleet and venture schedulers must
    // reach ArtisanDepartureWait. Storage and turn-ins remain exclusive.
    private bool WorkshopInProgress=>workshopRejoin!=null || splitGatherStorage!=null || workshopCycle is {Stage:not BatchStage.Crafting} ||
        WorkshopPolicy.InProgress(workshopRunning,workshopCombinedStage,workshopWithdrawalPending,frameRun!=null);
    private WorkshopStage workshopStage;
    private readonly WorkshopContributionRetry workshopContributionRetry = new();
    private WorkshopQueueSave? workshopActive;
    private WorkshopPhase? workshopBefore;
    private WorkshopSupply? workshopSupply;
    private HashSet<uint> workshopSelection=[];
    private uint workshopRequestId;
    private DateTimeOffset workshopNext,workshopDeadline,workshopInteraction;
    private string workshopStatus="Ready · optional workshop delivery is disabled by default.";
    private HashSet<string>? workshopPause;
    private int workshopBagBefore;
    private string workshopMenuBefore="",workshopAcceptedPrompt="";
    private const string WorkshopPauseOwner="EquinoxCompanion.Workshop";
    private void PauseWorkshop(bool pause) => SetYesAlreadyPause(ref workshopPause, WorkshopPauseOwner, pause);

    private void SetYesAlreadyPause(ref HashSet<string>? held, string owner, bool pause)
    {
        if (!pause)
        {
            held?.Remove(owner);
            held = null;
            return;
        }
        var requests = YesAlreadyRequests();
        if (!ReferenceEquals(requests, held)) held?.Remove(owner);
        held = requests;
        requests?.Add(owner);
    }
    private unsafe string WorkshopHouse()
    {
        var h=HousingManager.Instance();return h==null||h->WorkshopTerritory==null?"":AddressOf(h->WorkshopTerritory->HouseId)?.HouseId??"";
    }
    private unsafe WorkshopPhase? ReadWorkshopPhase()
    {
        var a=SellerAddon("SubmarinePartsMenu");if(a==null||!a->IsReady||a->AtkValues==null||a->AtkValuesCount<156)return null;
        int Number(int i){var v=a->AtkValues[i];return v.Type==AtkValueType.Int?v.Int:v.Type==AtkValueType.UInt&&v.UInt<=int.MaxValue?(int)v.UInt:-1;}
        var n=Number(11);if(n is <1 or >12)return null;
        var rows=new List<WorkshopSupply>();
        for(var i=0;i<n;i++){
            var id=Number(12+i);if(id<=0)return null;
            rows.Add(new((uint)id,retrievalCatalog?.Names.GetValueOrDefault((uint)id,"Item "+id)??"Item "+id,Number(60+i),Number(120+i),Number(108+i)));
        }
        var result=Number(0);if(result<=0)return null;
        var p=new WorkshopPhase((uint)result,Number(6),Number(7),rows.ToArray());
        if(retrievalCatalog?.Projects.GetValueOrDefault(p.ItemId) is not {} project)
            return !workshopQueueRun && WorkshopPolicy.Valid(p)?p:null;
        var label=project.Components.Length>1?a->GetTextNodeById(13):null;
        return WorkshopPolicy.ResolvePhase(p,project,label==null?"":TravelMenuText(label->NodeText.StringPtr)??"");
    }
    private void StopWorkshop(string reason)
    {
        if(workshopRejoin is {} reconnect)
        {
            workshopRejoin=null;
            workshopGatherOwner=null;
            workshopSplit=null;
            splitGatherSession=null;
            CancelRoutineReconnect(reconnect.Guard.Queue);
        }
        if(workshopCycle?.Queue is {} active && Reconnecting(active))CancelRoutineReconnect(active);
        if(workshopQueueRun && workshopActive!=null && Reconnecting(workshopActive))CancelRoutineReconnect(workshopActive);
        // A failed trip or preflight hasn't handed the batch back to a
        // controller yet. Let the user retry without losing the saved range.
        if(workshopCycle is {Stage:BatchStage.TurnIn or BatchStage.Crafting})RememberWorkshopBatch();
        else if(workshopCycle is {Recovery:{} retry} restoring && restoring.Queue.BatchCheckpoint==null)
        {
            restoring.Queue.BatchCheckpoint=retry;
            SaveConfiguration();
        }
        if(workshopCycle is {ListId:>0} cycle)
        {
            if(artisanPause is {Task:ArtisanTask.List} pause && pause.Owner==cycle.Character && SameWorkshopArtisanList(cycle.ListId))
            {
                pause.KeepPaused=true;
                EndArtisanMovement(pause,reason);
            }
            PauseWorkshopArtisanList(cycle.ListId);
            // SetListPause stops scheduling, but the game can still be making a 99-item batch.
            // During unload do not leave a global Artisan stop request behind.
            if(cycle.Stage==BatchStage.Crafting)QuitWorkshopQuickOnStop(cycle);
        }
        if(splitGatherStorage!=null){CancelSplitGatherStorage(reason);workshopSplit=null;}
        if(workshopJourney is {SplitReturn:true})workshopSplit=null;
        var wasQueue=workshopQueueRun;
        reason=ReleaseWorkshopRun(reason);
        RecordTravelPrompt("Workshop stopped",new{reason,queue=wasQueue,completed=workshopActive?.Completed});
    }
    // A frame replan has already replaced the schedule. Release the station
    // and storage state without saving a turn-in checkpoint for the old order.
    private string ReleaseWorkshopRun(string reason)
    {
        if(workshopHomeResume is {} home)
        {
            workshopHomeResume=null;
            if(nativeWorldTrip==home.Trip)StopNativeWorldTravel(reason);
        }
        CancelWorkshopReturn(reason);
        workshopCycle=null;
        ResetWorkshopJob();
        workshopContributionRetry.Reset();
        var journey = workshopJourney;
        workshopJourney = null;
        if (journey != null && estateTrip?.WorkshopRun == journey) StopEstateTravel(reason);
        workshopBatchThrough=null;
        workshopAdvance=null;
        workshopQueueRun=false;
        reason=CancelFrameRun(reason);
        if(workshopWalking){workshopWalking=false;StopIndependentWalk("Workshop stopped");}
        ResetWorkshopBulk();
        ResetWorkshopCutscene();
        if(workshopCombinedStage!=0||workshopWithdrawalPending){if(workshopCombinedStage==5&&chestRunning)StopChest("Workshop stopped.");workshopCombinedStage=0;CancelWorkshopWithdrawal();StopIndependentWalk("Workshop stopped");}
        workshopRunning=false;workshopStatus=reason;PauseWorkshop(false);
        return reason;
    }
    private void WorkshopTransition(WorkshopStage stage,string status,DateTimeOffset now)
    {
        workshopStage=stage;workshopStatus=status;workshopDeadline=now.AddSeconds(45);
        RecordTravelPrompt("Workshop progress",new{stage=stage.ToString(),status,item=workshopSupply?.ItemId,project=workshopBefore?.ItemId});
    }
    private void StartWorkshop(bool queue,bool resumePrepared=false,int batchCount=0)
    {
        try{
            ResetWorkshopJob();
            workshopContributionRetry.Reset();
            if(!resumePrepared){framesPreparedThrough=0;workshopBatchThrough=null;}
            if(!config.EnableWorkshop)throw new InvalidOperationException("Enable workshop automation in Workshop options.");
            if(!config.EnableRetriever)throw new InvalidOperationException("Enable Organizer before starting the workshop.");
            if(!Player.IsLoaded)throw new InvalidOperationException("Wait for your character to load.");
            if(retrievalRun.Running||craftingWithdrawalPending||organizeRunning||chestRunning||gearRouting||armoireRunning||gardenCareRun?.Running==true||gardenAutoPlantPlan!=null||gardenTendRoute!=null||nativeWorldTrip!=null||nativeHousingTrip!=null)throw new InvalidOperationException("Stop the other active routine first.");
            if(VisibleFollowAddon("Request")||VisibleFollowAddon("SelectYesno"))throw new InvalidOperationException("Close the existing request or confirmation before starting.");
            var saved=config.WorkshopQueues.FirstOrDefault(q=>q.Character==Player.ContentId);
            if(queue && saved!=null){
                if(saved.BatchCheckpoint!=null && workshopCycle?.Queue!=saved)
                    throw new InvalidOperationException("Resume or forget the saved batch before running the full queue.");
                if(saved.DepositInFlight!=0)throw new InvalidOperationException("Verify the previous part transfer in Workshop options before resuming.");
                if(WorkshopPolicy.ReleaseDisabledDeposit(saved,config.WorkshopDepositParts))SaveConfiguration();
            }
            if(queue&&(saved==null||WorkshopPolicy.Next(saved)==null&&saved.PendingCollection==0&&saved.PendingDeposit==0))throw new InvalidOperationException("Add projects to the queue first.");
            if(WorkshopHouse().Length==0){
                if(!queue||resumePrepared)throw new InvalidOperationException("The workshop is no longer open. Resume the queue when ready.");
                BeginWorkshopJourney(saved!,batchCount);
                return;
            }
            if(queue){
                WorkshopPolicy.BindForRun(saved!,Player.CurrentWorld.RowId,WorkshopHouse());
                if(workshopCycle is {Stage:BatchStage.TurnIn} batch)workshopBatchThrough=batch.End;
                else if(batchCount>0)workshopBatchThrough=checked(saved!.Completed+batchCount);
                if(!resumePrepared && ReadWorkshopPhase()==null && WorkshopPartPlan.Schedule(saved!,WeeklyItem)){
                    ResetWorkshopGatherPreview();workshopArtisanPreview=null;workshopPreparation=null;
                    RecordTravelPrompt("Workshop · prioritized registration kits",new{saved!.Completed});
                }
                if(workshopCycle is {Stage:BatchStage.TurnIn} active)
                {
                    if(!ReferenceEquals(active.Queue,saved) || active.End<saved!.Completed ||
                        active.End>saved.Items.Sum(e=>e.Quantity))
                        throw new InvalidOperationException("The selected workshop batch changed. Check the queue.");
                    if(!resumePrepared)RememberWorkshopBatch();
                }
                SaveConfiguration();
            }
            if(!queue&&(ReadWorkshopPhase() is not {}||workshopSelection.Count==0))throw new InvalidOperationException("Open Material Delivery and select materials first.");
            workshopActive=queue?saved:new(){Character=Player.ContentId,World=Player.CurrentWorld.RowId,House=WorkshopHouse()};
            workshopSingleDelivery=false;workshopQueueRun=queue;
            if(queue&&(!resumePrepared||saved!.Completed>=workshopPreparedThrough))workshopNeedsPreparation=frameReceiptRun||config.WorkshopWithdrawAndDeliver||saved!.AutoFrames;
            if(queue&&WorkshopPolicy.CanDeposit(saved!,config.WorkshopDepositParts)){BeginWorkshopChest(DateTimeOffset.UtcNow,deposit:true);return;}
            workshopBefore=ReadWorkshopPhase();workshopSupply=null;workshopRequestId=0;workshopInteraction=default;
            if(queue&&saved!.PendingCollection!=0&&RetrievalHeld(saved.PendingCollection)<=saved.CollectionBefore){
                // No receipt yet: retain the verified project identity and retry only its collection menu.
                saved.PendingCollection=0;SaveConfiguration();
            }
            workshopAcceptedPrompt="";workshopRunning=true;PauseWorkshop(true);workshopNext=default;
            WorkshopTransition(queue&&saved!.PendingCollection!=0?WorkshopStage.CollectionReceipt:WorkshopStage.Browse,"Checking company workshop",DateTimeOffset.UtcNow);
        }catch(Exception e){StopWorkshop(e.Message);}
    }
    private unsafe void TickWorkshop(DateTimeOffset now)
    {
        if(now<workshopNext)return;workshopNext=now.AddMilliseconds(250);
        try{
            if(workshopRejoin is {} reconnect){TickWorkshopRejoin(reconnect,now);return;}
            ObserveStandaloneWorkshopGathering(now);
            if(workshopHomeResume is {} home){TickWorkshopHome(home,now);return;}
            TickSplitWorkshop(now);
            if(splitGatherStorage!=null)return;
            if(workshopReturn is {} returning){TickWorkshopReturn(returning,now);return;}
            if(workshopJourney is {} journey){TickWorkshopJourney(journey,now);return;}
            if(workshopCycle is {Stage:BatchStage.Review or BatchStage.Crafting} cycle)
            {
                TickWorkshopCycle(cycle,now);
                return;
            }
            if((workshopRunning || workshopCombinedStage!=0 || workshopWithdrawalPending) &&
                ArtisanDepartureWait(now) is {} craftWait){
                workshopDeadline=now.AddSeconds(45);workshopStatus=craftWait;return;
            }
            if(frameRun!=null){TickFrameRun(frameRun,now);return;}
            TickWorkshopWithdrawal(now);
            TickWorkshopCombined(now);
            if(workshopCombinedStage!=0 || workshopReturn!=null ||
                workshopCycle is {Stage:BatchStage.Review or BatchStage.Crafting})return;
            if(!VisibleFollowAddon("Request"))workshopManualRequestSeen=false;
            if(!workshopRunning){ObserveManualWorkshopDelivery(now);if(!workshopRunning)return;}
            if(workshopSingleDelivery&&!config.WorkshopManualDelivery){StopWorkshop("Manual turn-in assistance disabled.");return;}
            if(!config.EnableWorkshop||!config.EnableRetriever||!Player.IsLoaded||workshopActive==null||Player.ContentId!=workshopActive.Character||Player.CurrentWorld.RowId!=workshopActive.World||WorkshopHouse()!=workshopActive.House){StopWorkshop("Stopped: character, world, workshop or settings changed. Queue preserved.");return;}
            if(workshopQueueRun && workshopBatchThrough is {} end && workshopActive.Completed>=end &&
                workshopActive.PendingCollection==0 && workshopActive.PendingDeposit==0 && workshopActive.DepositInFlight==0)
            {
                FinishWorkshopBatch(workshopActive);
                return;
            }
            if(workshopQueueRun&&(frameReceiptRun||config.WorkshopWithdrawAndDeliver||workshopActive.AutoFrames)&&workshopActive.Completed>=workshopPreparedThrough)workshopNeedsPreparation=true;
            PauseWorkshop(true);
            if(TickWorkshopCutscene(now))return;
            if(HelperInCutscene()){workshopDeadline=now.AddSeconds(45);return;}
            if(now>workshopDeadline){StopWorkshop("Stopped: "+workshopStatus+" was not confirmed. Queue preserved; check the game window.");return;}
            if(Conditions[ConditionFlag.InCombat]){StopWorkshop("Stopped: combat.");return;}
            if(HelperInCutscene()||Conditions[ConditionFlag.BetweenAreas]||Conditions[ConditionFlag.BetweenAreas51])return;
            if(retrievalRun.Running||organizeRunning||chestRunning||gardenCareRun?.Running==true){StopWorkshop("Stopped: another item or gardening routine started.");return;}
            if(workshopStage==WorkshopStage.CollectionReceipt){
                var q=workshopActive;
                if(q.PendingCollection==0){StopWorkshop("Collection record is unavailable; review the queue.");return;}
                if(RetrievalHeld(q.PendingCollection)>=q.CollectionBefore+1){
                    var collected=q.PendingCollection;
                    var deposit = WorkshopPolicy.Collect(q,config.WorkshopDepositParts);
                    // Pin the verified receipt immediately. A disconnect before
                    // the next heartbeat must not restore a stale count.
                    if(workshopLogin is {} login && ReferenceEquals(login.Queue,q))
                        workshopLogin=new(q,login.World,login.Company);
                    if(workshopCycle is {Stage:BatchStage.TurnIn} active)
                        WorkshopBatchPolicy.FrameProjectCollected(active.FrameCoverage,collected);
                    if(workshopCycle is {Stage:BatchStage.TurnIn})RememberWorkshopBatch();
                    else SaveConfiguration();
                    workshopBefore=null;
                    WorkshopTransition(WorkshopStage.Browse,"Collected project · checking next queued part",now);
                    if(deposit)BeginWorkshopChest(now,deposit:true);
                }
                return;
            }
            var yes=(AddonSelectYesno*)SellerAddon("SelectYesno");
            if(yes!=null){
                var prompt=WorkshopPolicy.NormalizePrompt(yes->PromptText==null?"":TravelMenuText(yes->PromptText->NodeText.StringPtr)??"");
                if(prompt==workshopAcceptedPrompt)return;
                var expected=workshopQueueRun?WorkshopPolicy.Next(workshopActive):null;
                var allowed=false;
                var hqWarning=false;
                if(expected!=null && workshopStage is WorkshopStage.ProjectConfirm or WorkshopStage.CollectConfirm)
                {
                    var singular=retrievalCatalog?.Projects.GetValueOrDefault(expected.ItemId)?.Singular??"";
                    allowed=WorkshopPolicy.ProjectPrompt(prompt,expected.Name,singular,workshopStage==WorkshopStage.CollectConfirm);
                }
                else if(workshopStage==WorkshopStage.DeliveryConfirm&&workshopSupply!=null){
                    hqWarning=workshopHq&&!workshopHqConfirmed;
                    allowed=hqWarning?prompt=="Do you really want to trade a high-quality item?":WorkshopContributionPrompt(prompt,workshopSupply);
                }
                if(!allowed){StopWorkshop("Stopped at an unexpected confirmation: "+prompt);return;}
                if(!NativeEventButton((AtkUnitBase*)yes,yes->YesButton))return;
                workshopAcceptedPrompt=prompt;
                // A visible Yes button may still be disabled. Only advance after the click succeeds.
                if(hqWarning)workshopHqConfirmed=true;
                else if(workshopStage==WorkshopStage.DeliveryConfirm)WorkshopTransition(WorkshopStage.Receipt,"Waiting for the delivered-set counter",now);
                if(workshopStage==WorkshopStage.ProjectConfirm)WorkshopTransition(WorkshopStage.MenuTransition,"Project selected",now);
                else if(workshopStage==WorkshopStage.CollectConfirm)WorkshopTransition(WorkshopStage.CollectionReceipt,"Waiting for the finished item",now);
                return;
            }
            workshopAcceptedPrompt="";
            if(workshopStage is WorkshopStage.ProjectConfirm or WorkshopStage.CollectConfirm or WorkshopStage.DeliveryConfirm)return;
            if(workshopStage is WorkshopStage.Request or WorkshopStage.Slot or WorkshopStage.Inserted){TickWorkshopRequest(now);return;}
            var phase=ReadWorkshopPhase();
            // A material menu still loading its component is not a station menu
            // or a last-set receipt. Wait for a consistent project snapshot.
            if(phase==null && SellerAddon("SubmarinePartsMenu")!=null)
            {
                workshopStatus="Waiting to verify the workshop component and materials";
                return;
            }
            if(workshopStage==WorkshopStage.Receipt){
                if(workshopBefore==null||workshopSupply==null)return;
                if(phase==null){
                    var completedMenu=SellerAddon("SelectString");
                    if(completedMenu==null||!WorkshopPolicy.FinalDeliveryMenuReceipt(workshopBefore,workshopSupply,workshopBagBefore,
                        RetrievalHeld(workshopSupply.ItemId,workshopHq?RetrievalQuality.HqOnly:RetrievalQuality.NqOnly),TransportChoices(completedMenu)))return;
                    phase=workshopBefore with{Rows=workshopBefore.Rows.Select(r=>r==workshopSupply?r with{SetsDelivered=r.SetsDelivered+1}:r).ToArray()};
                }
                if(phase.ItemId!=workshopBefore.ItemId||phase.Phase!=workshopBefore.Phase){StopWorkshop("Project or phase changed before delivery was verified.");return;}
                var row=phase.Rows.FirstOrDefault(r=>r.ItemId==workshopSupply.ItemId);
                if(row!=null&&row.SetsDelivered==workshopSupply.SetsDelivered+1&&RetrievalHeld(row.ItemId,workshopHq?RetrievalQuality.HqOnly:RetrievalQuality.NqOnly)==workshopBagBefore-row.SetSize){
                    if(workshopQueueRun&&workshopDeliveryQualities.TryGetValue((row.ItemId,row.SetSize),out var allocatedQuality))allocatedQuality.TryDequeue(out _);
                    workshopBefore=phase;workshopSupply=null;
                    if(workshopQueueRun && WorkshopPolicy.RecordCompletion(workshopActive,phase))SaveConfiguration();
                    if(workshopSingleDelivery){StopWorkshop("Turn-in complete · click the next material when ready.");return;}
                    WorkshopTransition(WorkshopStage.Browse,"Delivery confirmed",now);
                }
                return;
            }
            var menu=SellerAddon("SelectString");
            if(WaitForWorkshopJob(phase,menu,now))return;
            if (workshopContributionRetry.Pending || workshopContributionRetry.Retries > 0)
            {
                var project = workshopContributionRetry.Project;
                if (WorkshopPolicy.Next(workshopActive)?.ItemId != project || phase != null && phase.ItemId != project ||
                    SellerAddon("CompanyCraftRecipeNoteBook") != null || VisibleFollowAddon("Request"))
                {
                    StopWorkshop("Workshop project or window changed during the retry. Queue preserved.");
                    return;
                }
                // A verified live phase takes priority over a delayed error notification.
                if (phase == null)
                {
                    switch (workshopContributionRetry.Check(now))
                    {
                        case WorkshopRetryStep.Wait:
                            workshopStatus = "Project is still progressing · waiting to reopen materials";
                            return;
                        case WorkshopRetryStep.Reopen:
                            workshopInteraction = default;
                            workshopMenuBefore = "";
                            WorkshopTransition(WorkshopStage.Browse,
                                $"Reopening workshop materials · retry {workshopContributionRetry.Retries}/3", now);
                            return;
                        case WorkshopRetryStep.Stop:
                            StopWorkshop("The game is still progressing the project after 3 retries. Queue preserved.");
                            return;
                    }
                }
            }
            if(workshopStage==WorkshopStage.MenuTransition){
                // Do not click the old entry again while the server is processing it.
                if(!WorkshopPolicy.MenuArrived(phase!=null,SellerAddon("CompanyCraftRecipeNoteBook")!=null,menu!=null,
                    menu!=null&&string.Join('|',TransportChoices(menu))==workshopMenuBefore))return;
                ResetWorkshopCutscene();
                WorkshopTransition(WorkshopStage.Browse,"Checking next workshop step",now);
            }
            if(phase!=null){
                workshopContributionRetry.Reset();
                if(workshopQueueRun){var expected=WorkshopPolicy.Next(workshopActive);if(expected==null){StopWorkshop("Queue complete.");return;}if(phase.ItemId!=expected.ItemId){
                        if(workshopBatchThrough!=null){StopWorkshop("The active project changed. Recheck the batch before continuing.");return;}
                        if(!WorkshopPolicy.PrioritizeActive(workshopActive,phase.ItemId)){StopWorkshop("The active project is not among the remaining queued projects. Add it to the queue or use Deliver selected.");return;}
                        SaveConfiguration();RecordTravelPrompt("Workshop queue resumed active project",new{project=phase.ItemId,completed=workshopActive.Completed});
                    }}
                else if(workshopBefore!=null&&(phase.ItemId!=workshopBefore.ItemId||phase.Phase!=workshopBefore.Phase)){StopWorkshop("Selected-material delivery complete; phase changed.");return;}
                workshopBefore=phase;
                if(workshopQueueRun && WorkshopPolicy.RecordCompletion(workshopActive,phase))SaveConfiguration();
                if(workshopPreparedPhaseOnly&&(phase.ItemId!=workshopPreparedProject||phase.Phase!=workshopPreparedPhase))workshopNeedsPreparation=true;
                var row=phase.Rows.FirstOrDefault(r=>r.RemainingSets>0&&(workshopQueueRun||workshopSelection.Contains(r.ItemId)));
                if(row==null){
                    if(!workshopQueueRun){StopWorkshop("Selected materials delivered.");return;}
                    SellerAddon("SubmarinePartsMenu")->FireCallbackInt(-1);workshopMenuBefore="";WorkshopTransition(WorkshopStage.MenuTransition,"Opening the next production step",now);return;
                }
                if(workshopNeedsPreparation&&BeginWorkshopBulkPreparation(now))return;
                var quality=WorkshopDeliveryQuality(row);
                if(quality==null){if(BeginWorkshopBulkPreparation(now))return;StopWorkshop($"Need one complete set of {row.SetSize} NQ or HQ {row.Name}. Prepare / withdraw materials, then Resume.");return;}
                workshopSupply=row;workshopHq=quality.Value;workshopHqConfirmed=false;workshopRequestId=0;
                workshopBagBefore=RetrievalHeld(row.ItemId,workshopHq?RetrievalQuality.HqOnly:RetrievalQuality.NqOnly);
                var agent=AgentCompanyCraftMaterial.Instance();if(agent==null||!agent->IsAgentActive()||agent->ResultItem!=phase.ItemId)return;
                var index=Array.FindIndex(phase.Rows,r=>r==row);
                // Native material request payload: item ID in the tagged value, set quantity in its high word.
                var values=stackalloc AtkValue[4];for(var i=0;i<4;i++)values[i]=default;
                values[0].Type=AtkValueType.Int;values[0].Int=0;values[1].Type=AtkValueType.UInt;values[1].UInt=(uint)index;values[2].Type=AtkValueType.UInt;values[2].UInt=(uint)row.SetSize;
                values[3].Type=(AtkValueType)(row.ItemId%500000);values[3].Int64=(long)row.SetSize<<32;
                var result=new AtkValue();WorkshopTransition(WorkshopStage.Request,"Opening material request: "+row.Name,now);
                helperReplaying=true;try{agent->ReceiveEvent(&result,values,4,0);}finally{helperReplaying=false;}return;
            }
            if(!workshopQueueRun){StopWorkshop("Material Delivery closed; selected-material delivery stopped.");return;}
            var next=WorkshopPolicy.Next(workshopActive);if(next==null){StopWorkshop("Queue complete · all finished projects received.");return;}
            var book=SellerAddon("CompanyCraftRecipeNoteBook");
            if(book!=null){
                if(workshopNeedsPreparation&&BeginWorkshopBulkPreparation(now))return;
                if(retrievalCatalog==null||!retrievalCatalog.Projects.TryGetValue(next.ItemId,out var project)){StopWorkshop("Project no longer exists in the crafting log.");return;}
                if(!book->IsReady||book->AtkValues==null||book->AtkValuesCount<415)return;
                var args=stackalloc AtkValue[8];for(var i=0;i<8;i++)args[i]=default;
                args[0].Type=AtkValueType.Int;
                if(workshopStage!=WorkshopStage.ProjectList){
                    args[0].Int=2;
                    args[2].Type=AtkValueType.UInt;args[2].UInt=project.Category;
                    args[3].Type=AtkValueType.UInt;args[3].UInt=project.CraftType;
                    for(var i=4;i<=6;i++)args[i].Type=AtkValueType.UInt;
                    WorkshopTransition(WorkshopStage.ProjectList,"Opening crafting category for "+next.Name,now);
                }else{
                    var count=book->AtkValues[13].UInt;
                    if(count==0)return;
                    if(count>100){StopWorkshop("Crafting log list is unavailable; queue preserved.");return;}
                    var listed=false;
                    for(var i=0;i<(int)count;i++)
                        if(WorkshopPolicy.MatchesProject(book->AtkValues[14+4*i].UInt,book->AtkValues[15+4*i].UInt,project)){listed=true;break;}
                    if(!listed){StopWorkshop("The crafting log does not list "+next.Name+" in its category. Check unlocks; queue preserved.");return;}
                    args[0].Int=1;args[4].Type=AtkValueType.UInt;args[4].UInt=project.Sequence;
                    WorkshopTransition(WorkshopStage.ProjectConfirm,"Selecting "+next.Name,now);
                }
                helperReplaying=true;try{book->FireCallback(8,args,true);}finally{helperReplaying=false;}return;
            }
            if(menu!=null){
                var choices=TransportChoices(menu);var index=-1;
                if (workshopContributionRetry.Retries > 0 && !choices.Any(s => s.StartsWith("Contribute materials.", StringComparison.Ordinal)))
                {
                    StopWorkshop("The contribution option changed during the retry. Queue preserved.");
                    return;
                }
                if(workshopJobReturn is {} resume){
                    if(!menu->IsReady || choices.Count==0)return;
                    index=WorkshopCrafterPolicy.UniqueOption(choices,resume.Choice);
                    if(index<0){
                        StopWorkshop("The production option changed during the job switch. Check the active phase.");return;
                    }
                }
                else if(workshopBefore!=null){
                    index=choices.FindIndex(s=>s.StartsWith("Contribute materials.",StringComparison.Ordinal));
                    if(index<0 && workshopBefore.ItemId==next.ItemId && workshopBefore.Rows.All(r=>r.RemainingSets==0))
                        index=choices.FindIndex(s=>WorkshopProductionScene.MatchesChoice(workshopBefore,next.Name,s));
                }
                if(index<0&&choices.Contains("Collect finished product.")){
                    // Only collect a project whose identity and completed final phase were observed in this run.
                    if(workshopActive.ReadyToCollect!=next.ItemId){StopWorkshop("Finished project needs verification. Open Material Delivery before resuming, or collect manually and update the queue.");return;}
                    index=choices.IndexOf("Collect finished product.");workshopActive.PendingCollection=next.ItemId;workshopActive.CollectionBefore=RetrievalHeld(next.ItemId);SaveConfiguration();
                    WorkshopTransition(WorkshopStage.CollectConfirm,"Collecting "+next.Name,now);
                }
                if(index<0)index=choices.FindIndex(s=>s.StartsWith("Contribute materials.",StringComparison.Ordinal));
                if(index<0&&choices.Contains("View company crafting log.")&&!choices.Any(s=>s.StartsWith("Discontinue project.",StringComparison.Ordinal)))index=choices.IndexOf("View company crafting log.");
                if(index<0){StopWorkshop("Unrecognized workshop menu; queue preserved.");return;}
                bool production=choices[index].StartsWith("Advance to the next phase of production.",StringComparison.Ordinal) ||
                    choices[index].StartsWith("Complete the construction of the ",StringComparison.OrdinalIgnoreCase);
                var scene=production?WorkshopProductionScene.Arm(workshopActive,workshopBefore,Client.TerritoryType,
                    choices[index],now,workshopJobReturn?.JobRejected==true):null;
                if(production)
                {
                    uint job=WorkshopCurrentJob();
                    if(job==0){workshopStatus="Waiting for the current job";return;}
                    if(!WorkshopCrafterPolicy.Crafting(job))
                    {
                        // The player can open the menu before starting the queue
                        // or change jobs during a visit. Leave only this verified
                        // production menu, then use the normal station approach.
                        int leave=WorkshopCrafterPolicy.UniqueOption(choices,"Nothing.");
                        if(scene==null || leave<0 || workshopLeftForGear){
                            StopWorkshop("Equip a crafting job and resume this phase. Queue preserved.");return;
                        }
                        workshopJobReturn??=scene;
                        workshopLeavingStation=workshopLeftForGear=true;
                        workshopInteraction=default;
                        WorkshopTransition(WorkshopStage.Browse,"Leaving the station to equip a crafting job",now);
                        SelectTravelChoice(menu,leave);
                        return;
                    }
                }
                workshopMenuBefore=string.Join('|',choices);
                if (choices[index].StartsWith("Contribute materials.", StringComparison.Ordinal))
                    workshopContributionRetry.Arm(next.ItemId, now);
                else workshopContributionRetry.Reset();
                if(workshopStage!=WorkshopStage.CollectConfirm)WorkshopTransition(WorkshopStage.MenuTransition,"Workshop: "+choices[index],now);
                if(production){
                    ResetWorkshopCutscene();
                    workshopProductionScene=scene;
                    ResetWorkshopJob();
                    workshopSceneArmed=true;
                    // Only retry a transient allocation failure before a new, verified station action.
                    if(workshopProductionScene!=null&&retryWorkshopObserverAt!=default&&now>=retryWorkshopObserverAt){
                        retryWorkshopObserverAt=default;helperSceneHookFailed=false;
                    }
                    UpdateHelperSceneHook();
                }
                SelectTravelChoice(menu,index);return;
            }
            if(now<workshopInteraction)return;
            var target=Objects.FirstOrDefault(o=>o.IsTargetable&&(o.ObjectKind is ObjectKind.EventObj or ObjectKind.EventNpc)&&
                (o.BaseId==2007821||string.Equals(o.Name.TextValue,"Fabrication Station",StringComparison.OrdinalIgnoreCase)));
            if(target==null){workshopStatus="Waiting for the fabrication station to load.";return;}
            if(!ApproachWorkshopTarget(target,4f,now))return;
            if((workshopActive.ReadyToCollect==0 || workshopJobReturn!=null) && !ReadyForWorkshopStation(next.ItemId,now))return;
            // The station's own geometry can fail the walking line-of-sight test.
            // Attempt native interaction at close range; only a loaded menu advances the workflow.
            if(HousingInteract(target)){workshopInteraction=now.AddSeconds(3);workshopStatus="Opening the fabrication station · waiting for its menu";}
        }catch(Exception e){StopWorkshop("Stopped: "+e.Message);}
    }
    private bool WorkshopContributionPrompt(string prompt,WorkshopSupply supply)
    {
        var item=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(supply.ItemId);
        return WorkshopPolicy.ContributionPrompt(prompt,supply.SetSize,supply.Name,item?.Plural.ToString()??"",item?.Singular.ToString()??"");
    }
    private unsafe void TickWorkshopRequest(DateTimeOffset now)
    {
        var request=(AddonRequest*)SellerAddon("Request");var agent=AgentNpcTrade.Instance();var ui=UIState.Instance();
        if(request==null||!request->IsReady||agent==null||!agent->IsAgentActive()||agent->GetAddonId()!=request->Id||ui==null||workshopSupply==null)return;
        var trade=&ui->NpcTrade;
        if(trade->Requests.Count!=1||request->EntryCount!=1||trade->Requests.Items[0].ItemId!=workshopSupply.ItemId||trade->Requests.Items[0].RequiredQuantity!=workshopSupply.SetSize||trade->Requests.Items[0].WantCollectible||trade->Requests.Items[0].WantMateriaFilledSlots!=0){StopWorkshop("Requested material changed; nothing submitted.");return;}
        if(workshopRequestId!=0&&workshopRequestId!=request->Id){StopWorkshop("Request window changed.");return;}workshopRequestId=request->Id;
        if(workshopStage==WorkshopStage.Request){if(agent->SelectedTurnInSlot>=0){StopWorkshop("An item selection is already active.");return;}WorkshopTransition(WorkshopStage.Slot,"Selecting the complete quality stack",now);agent->SelectTurnInSlot(0);return;}
        if(workshopStage==WorkshopStage.Slot){
            if(agent->SelectedTurnInSlot!=0||agent->SelectedTurnInSlotItemOptions is <1 or >140)return;
            int nqOption=-1, hqOption=-1;
            for(var i=0;i<agent->SelectedTurnInSlotItemOptions;i++){
                var item=agent->SelectedTurnInSlotItemOptionValues[i].Value;
                if(item==null||item->IsSymbolic||item->ItemId!=workshopSupply.ItemId||item->Quantity<workshopSupply.SetSize)continue;
                if(item->Container is not (InventoryType.Inventory1 or InventoryType.Inventory2 or InventoryType.Inventory3 or InventoryType.Inventory4))continue;
                if((item->Flags&InventoryItem.ItemFlags.HighQuality)!=0){
                    if(hqOption<0)hqOption=i;
                }else if(nqOption<0)nqOption=i;
            }
            var selectedHq=WorkshopPolicy.PickerQuality(nqOption,hqOption,workshopHq,workshopQueueRun?workshopWithdrawQuality:0);
            if(selectedHq==null){
                StopWorkshop($"No eligible bag stack in the picker contains {workshopSupply.SetSize} {workshopSupply.Name} of an allowed quality. Finish or close the request before resuming.");
                return;
            }
            workshopHq=selectedHq.Value;
            var option=workshopHq?hqOption:nqOption;
            workshopBagBefore=RetrievalHeld(workshopSupply.ItemId,workshopHq?RetrievalQuality.HqOnly:RetrievalQuality.NqOnly);
            var args=stackalloc AtkValue[4];for(var i=0;i<4;i++){args[i]=default;args[i].Type=AtkValueType.Int;}args[1].Int=option;var result=new AtkValue();
            WorkshopTransition(WorkshopStage.Inserted,"Material selected; handing over once",now);agent->ReceiveEvent(&result,args,4,1);return;
        }
        var button=request->HandOverButton;
        if(agent->SelectedTurnInSlot>=0||button==null||!button->IsEnabled)return;
        WorkshopTransition(WorkshopStage.DeliveryConfirm,"Waiting for material confirmation",now);
        if(!NativeEventButton((AtkUnitBase*)request,button))StopWorkshop("Could not activate the verified hand-over button.");
    }
}
