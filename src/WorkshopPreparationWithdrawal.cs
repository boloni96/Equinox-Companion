using System.Numerics;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private bool workshopWithdrawOnly;
    private long workshopDeferredCrystals;
    private Dictionary<(uint Item,bool Hq),int> workshopRetainerTargets=[];

    private void BeginWorkshopPreparationWithdrawal(bool turnIns,bool ingredients,WorkshopAmounts? batchAmounts=null)
    {
        if(WorkshopUiBusy && !(batchAmounts!=null && workshopCycle is {Stage:BatchStage.Storage}))
            throw new InvalidOperationException("Stop the active operation first.");
        if(!Player.IsLoaded || Player.CurrentWorld.RowId != Player.HomeWorld.RowId)
            throw new InvalidOperationException("Return to your home world to withdraw workshop materials.");
        if(!config.EnableRetriever)
            throw new InvalidOperationException("Enable the Organizer to withdraw workshop materials.");
        if(batchAmounts==null){
            PrepareWorkshopMaterials();
            if(turnIns && ingredients && (workshopQueueSpace is {Fits:false} || workshopSpaceIssue!=""))
                throw new InvalidOperationException("The full queue no longer fits. Review the next Artisan batch.");
        }
        var plan=batchAmounts?.Plan??workshopPreparation??throw new InvalidOperationException(workshopPreparationNotice);
        var nq=batchAmounts?.Nq??workshopNqWithdraw;
        var hq=batchAmounts?.Hq??workshopHqWithdraw;
        var stock=retrievalStock.Select(s=>new WorkshopBulkStock(s.Item,s.Quantity,s.Hq,false))
            .Concat(WorkshopRecordedChest(0,true).Select(s=>new WorkshopBulkStock(s.Item,s.Quantity,s.Hq,true))).ToArray();
        var extras=ingredients?CraftingPreparation.IngredientWithdrawals(plan,nq.Concat(hq)):[];
        StartMaterialWithdrawal(nq,hq,turnIns,extras,stock,ingredients);
    }

    // Both material planners pass an immutable allocation. A withdrawal-only
    // route never starts a workshop project or changes the project queue.
    private void StartMaterialWithdrawal(RetrievalEntry[] nq,RetrievalEntry[] hq,bool turnIns,
        RetrievalEntry[] extras,WorkshopBulkStock[] stock,bool ingredients)
    {
        var position=Objects.LocalPlayer?.Position??Vector3.Zero;
        float Distance(string name)=>Objects.Where(o=>o.IsTargetable&&o.Name.TextValue==name).Select(o=>Vector3.DistanceSquared(position,o.Position)).DefaultIfEmpty(float.PositiveInfinity).Min();
        var batches=WorkshopBulkPolicy.Preparation(nq,hq,turnIns,extras,stock,!AtSummoningBell && Distance("Company Chest")<Distance("Summoning Bell"),id=>RetrievalHeld(id),out workshopDeferredCrystals);
        if(batches.Length==0){
            workshopStatus=workshopDeferredCrystals>0?WorkshopWithdrawalSummary()
                :ingredients&&!turnIns?"No crafting ingredients to withdraw from recorded storage after reserving turn-ins."
                :"No recorded stock to withdraw for this selection.";
            return;
        }
        workshopPullTargets=workshopCycle==null?new(
            WorkshopReconnectPolicy.Targets(batches,RetrievalQuality.NqOnly,id=>RetrievalHeld(id,RetrievalQuality.NqOnly)),
            WorkshopReconnectPolicy.Targets(batches,RetrievalQuality.HqOnly,id=>RetrievalHeld(id,RetrievalQuality.HqOnly))):null;
        workshopBulkBatches.Clear();foreach(var batch in batches)workshopBulkBatches.Enqueue(batch);
        workshopActive=WorkshopSaved();workshopWithdrawOnly=true;workshopBulkRunning=true;workshopRunning=false;workshopChestDeposit=false;
        workshopWithdrawalCharacter=Player.ContentId;workshopWithdrawalWorld=Player.CurrentWorld.RowId;workshopCombinedHouse=WorkshopHouse();
        PauseWorkshop(true);NextWorkshopBulkBatch(DateTimeOffset.UtcNow);
    }
    private string WorkshopWithdrawalSummary()=>workshopDeferredCrystals>0
        ?$"Withdrawal pass complete · {workshopDeferredCrystals:N0} shards, crystals or clusters deferred at the carrying limit. Craft to free room, then withdraw again."
        :"Workshop withdrawal complete.";
    private int RemainingWorkshopRetainerStock(RetrievalSlot slot)=>
        workshopRetainerTargets.TryGetValue((slot.ItemId,slot.Hq),out var target)
            ?Math.Max(0,target-RetrievalHeld(slot.ItemId,slot.Hq?RetrievalQuality.HqOnly:RetrievalQuality.NqOnly)):0;
}
