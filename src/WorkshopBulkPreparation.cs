using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private Dictionary<(uint Item,int Set),Queue<bool>> workshopDeliveryQualities=[];
    private bool workshopNeedsPreparation,workshopBulkRunning,workshopPreparedPhaseOnly;
    private int workshopPreparedThrough=int.MaxValue,workshopPreparedPhase;
    private uint workshopPreparedProject;
    private readonly Queue<WorkshopBulkBatch> workshopBulkBatches=new();
    private WorkshopBulkBatch? workshopBulkCurrent;
    private Dictionary<uint,int> workshopBulkTargets=[];
    private bool BeginWorkshopBulkPreparation(DateTimeOffset now)
    {
        if(!workshopQueueRun||!frameReceiptRun && !config.WorkshopWithdrawAndDeliver&&workshopActive?.AutoFrames!=true)return false;
        if(Player.CurrentWorld.RowId!=Player.HomeWorld.RowId){StopWorkshop("Withdraw + turn in requires your home world.");return true;}
        // Frame prerequisites must run before their consumers. Later modified
        // projects must not block a normal part on a frame it is about to supply.
        var automatic=workshopActive?.AutoFrames==true;
        if(automatic && PrepareAutomaticFrames(now))return true;
        var projects=(automatic||frameReceiptRun)?1:WorkshopSaved().Items.Sum(e=>e.Quantity)-WorkshopSaved().Completed;
        if(workshopBatchThrough is {} end)projects=Math.Min(projects,Math.Max(1,end-WorkshopSaved().Completed));
        PrepareWorkshopMaterials(projects);
        if(workshopPreparation==null){StopWorkshop(workshopPreparationNotice);return true;}
        if(workshopPreparation.Steps.Length>0||workshopPreparation.Missing.Length>0){
            workshopView=2;StopWorkshop("Prepare the missing turn-ins first · see Craft / Missing and quality notes. "+workshopPreparationNotice);return true;
        }
        // Reserve one bag slot for the completed part.
        workshopPreparedPhaseOnly=false;
        while(!WorkshopBulkFits()&&projects>1){projects=Math.Max(1,projects/2);PrepareWorkshopMaterials(projects);}
        if(!WorkshopBulkFits()&&ReadWorkshopPhase() is {} current){
            PrepareWorkshopMaterials(1,currentPhaseOnly:true);workshopPreparedPhaseOnly=true;workshopPreparedPhase=current.Phase;workshopPreparedProject=current.ItemId;
        }
        if(!WorkshopBulkFits()){StopWorkshop("Free bag space for at least the current production phase and one finished part, then resume.");return true;}
        workshopPreparedThrough=WorkshopSaved().Completed+projects;
        workshopDeliveryQualities=workshopPreparedQualities.ToDictionary(e=>e.Key,e=>new Queue<bool>(e.Value));
        workshopNeedsPreparation=false;
        if(workshopNqWithdraw.Length==0&&workshopHqWithdraw.Length==0)return false;
        var position=Objects.LocalPlayer?.Position??Vector3.Zero;
        float Distance(string name)=>Objects.Where(o=>o.IsTargetable&&string.Equals(o.Name.TextValue,name,StringComparison.OrdinalIgnoreCase)).Select(o=>Vector3.DistanceSquared(position,o.Position)).DefaultIfEmpty(float.PositiveInfinity).Min();
        var stock=retrievalStock.Select(s=>new WorkshopBulkStock(s.Item,s.Quantity,s.Hq,false))
            .Concat(WorkshopRecordedChest(0).Select(s=>new WorkshopBulkStock(s.Item,s.Quantity,s.Hq,true)));
        var batches=WorkshopBulkPolicy.Allocate(workshopNqWithdraw,workshopHqWithdraw,stock,Distance("Company Chest")<Distance("Summoning Bell"));
        workshopBulkBatches.Clear();foreach(var batch in batches)workshopBulkBatches.Enqueue(batch);
        workshopChestDeposit=false;
        workshopBulkRunning=true;workshopRunning=false;workshopWithdrawOnly=false;
        workshopWithdrawalCharacter=Player.ContentId;workshopWithdrawalWorld=Player.CurrentWorld.RowId;workshopCombinedHouse=WorkshopHouse();
        PauseWorkshop(true);NextWorkshopBulkBatch(now);return true;
    }
    private unsafe bool WorkshopBulkFits()
    {
        var manager=InventoryManager.Instance();if(manager==null)return false;
        if(workshopPreparation==null)return false;
        var needed=0;
        foreach(var high in new[]{false,true})foreach(var entry in high?workshopHqWithdraw:workshopNqWithdraw){
            var stack=(int)(DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(entry.ItemId)?.StackSize??1);
            if(CrystalStorage.IsItem(entry.ItemId)){
                if(CrystalStorage.Withdrawable(entry.ItemId,RetrievalHeld(entry.ItemId),entry.Quantity)<entry.Quantity)return false;
                continue;
            }
            var room=0;
            foreach(var type in new[]{InventoryType.Inventory1,InventoryType.Inventory2,InventoryType.Inventory3,InventoryType.Inventory4}){
                var container=manager->GetInventoryContainer(type);if(container==null||!container->IsLoaded)return false;
                for(var i=0;i<container->Size;i++){var item=container->Items[i];if(item.ItemId==entry.ItemId&&((item.Flags&InventoryItem.ItemFlags.HighQuality)!=0)==high)room+=Math.Max(0,stack-item.Quantity);}
            }
            needed+=WorkshopBulkPolicy.NewSlots(entry.Quantity,room,stack);
        }
        return needed<manager->GetEmptySlotsInBag();
    }
    private void NextWorkshopBulkBatch(DateTimeOffset now)
    {
        if(!workshopBulkBatches.TryDequeue(out var batch)){
            workshopBulkCurrent=null;workshopBulkRunning=false;workshopBulkTargets.Clear();
            if(workshopWithdrawOnly){
                var cycle=workshopCycle;
                StopWorkshop(WorkshopWithdrawalSummary());
                if(cycle is {Stage:BatchStage.Storage} && workshopDeferredCrystals==0)
                {
                    cycle.Review(now);
                    workshopCycle=cycle;
                    workshopStatus="Withdrawal confirmed · checking complete NQ and HQ sets";
                }
                return;
            }
            workshopCombinedStage=3;workshopCombinedDeadline=now.AddMinutes(2);
            workshopStatus="Queue materials received · returning to fabrication station";return;
        }
        workshopBulkCurrent=batch;
        workshopRetainerTargets.Clear();
        foreach(var part in batch.RetainerParts)foreach(var e in part.Items){
            var held=RetrievalHeld(e.ItemId,part.Quality);
            workshopRetainerTargets[(e.ItemId,part.Quality==RetrievalQuality.HqOnly)]=checked(held+CrystalStorage.Withdrawable(e.ItemId,held,e.Quantity));
        }
        if(workshopWithdrawOnly){
            var items=new List<RetrievalEntry>();
            foreach(var e in batch.Items){
                var quantity=CrystalStorage.Withdrawable(e.ItemId,RetrievalHeld(e.ItemId,batch.Quality),e.Quantity);
                workshopDeferredCrystals+=e.Quantity-quantity;
                if(quantity>0)items.Add(e with{Quantity=quantity});
            }
            if(items.Count==0){NextWorkshopBulkBatch(now);return;}
            workshopBulkCurrent=batch=batch with{Items=items.ToArray()};
        }
        workshopBulkTargets=batch.Items.ToDictionary(e=>e.ItemId,e=>checked(RetrievalHeld(e.ItemId,batch.Quality)+e.Quantity));
        if(batch.Chest){workshopChestReceipt=new();BeginWorkshopChest(now,deposit:false);}
        else {workshopCombinedItems=batch.Items;workshopCombinedQuality=batch.Quality;workshopCombinedStage=1;workshopCombinedDeadline=now.AddMinutes(2);}
        workshopStatus=$"Preparing queue materials · {batch.Items.Length} items from "+(batch.Chest?"FC chest":"retainers");
    }
    private void FinishWorkshopBulkBatch(DateTimeOffset now)
    {
        if(workshopBulkCurrent is {Chest:true} chest){
            var missing=WorkshopReceiptRecovery.Missing(chest.Items,workshopBulkTargets,id=>RetrievalHeld(id,chest.Quality));
            var settled=WorkshopStockSettled(workshopBulkTargets.Keys) && chestPending==null;
            switch(workshopChestReceipt.Check(now,settled,missing,chestStatus,chest:true)){
                case WorkshopReceiptStep.Wait:
                    workshopStatus="Verifying FC chest materials in bags";return;
                case WorkshopReceiptStep.TopUp:
                    // Existing bag goals cap every transfer. Restrict the next
                    // tab selection to items which are still outstanding.
                    workshopBulkCurrent=chest with{Items=missing};
                    RecordTravelPrompt("Workshop chest top-up",new{workshopChestReceipt.Retries,missing});
                    BeginWorkshopChest(now,deposit:false);return;
                case WorkshopReceiptStep.Review:
                    StopWorkshop("Check FC chest withdrawal · "+chestStatus+" "+
                        string.Join(", ",missing.Select(e=>$"{e.Quantity} × {e.Name}")));return;
            }
        }
        if(workshopBulkCurrent==null||workshopRetainerTargets.Any(e=>RetrievalHeld(e.Key.Item,e.Key.Hq?RetrievalQuality.HqOnly:RetrievalQuality.NqOnly)<e.Value)||!workshopBulkTargets.All(e=>RetrievalHeld(e.Key,workshopBulkCurrent.Quality)>=e.Value)){
            StopWorkshop("Queue preparation stopped: allocated materials did not all arrive. Check space / stock, then resume. No delivery was started.");return;
        }
        NextWorkshopBulkBatch(now);
    }
    private bool? WorkshopDeliveryQuality(WorkshopSupply row)
    {
        var nq=workshopQueueRun&&workshopWithdrawQuality==2?0:RetrievalHeld(row.ItemId,RetrievalQuality.NqOnly);
        var hq=workshopQueueRun&&workshopWithdrawQuality==1?0:RetrievalHeld(row.ItemId,RetrievalQuality.HqOnly);
        if(workshopQueueRun&&workshopDeliveryQualities.TryGetValue((row.ItemId,row.SetSize),out var choices)&&choices.TryPeek(out var high))
            if((high?hq:nq)>=row.SetSize)return high;
        return WorkshopPolicy.ChooseHq(nq,hq,row.SetSize);
    }
    private void ResetWorkshopBulk()
    {
        workshopWithdrawOnly=false;workshopRetainerTargets.Clear();workshopDeliveryQualities.Clear();
        workshopPreparedThrough=int.MaxValue;workshopPreparedPhaseOnly=false;
        workshopBulkRunning=workshopNeedsPreparation=false;workshopBulkCurrent=null;workshopBulkBatches.Clear();workshopBulkTargets.Clear();
    }
}
