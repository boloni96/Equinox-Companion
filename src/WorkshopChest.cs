using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private bool workshopChestDeposit,workshopChestHq;
    private WorkshopSupply? workshopChestSupply;
    private uint[] workshopChestSources=[];
    private int workshopChestGoal;
    private int workshopChestBagBefore;
    private DateTimeOffset workshopChestInteraction,workshopDepositCheckUntil;
    private Dictionary<uint,int>? workshopDepositGoals;
    private void BeginWorkshopChest(DateTimeOffset now, bool deposit)
    {
        if(Player.CurrentWorld.RowId!=Player.HomeWorld.RowId){StopWorkshop("FC chest workflow requires your home world.");return;}
        if(deposit && (workshopActive==null || !WorkshopPolicy.CanDeposit(workshopActive,config.WorkshopDepositParts)))
            throw new InvalidOperationException("Finished part deposit is disabled or awaiting verification.");
        if(deposit && workshopActive is {PendingDeposit:>0} q && Enumerable.Range(1,40).Any(i=>WeeklyItem((ushort)i)==q.PendingDeposit)){
            StartPartStorage(q,new(true,new(){{q.PendingDeposit,1}}),now);
            return;
        }
        workshopChestDeposit=deposit;
        workshopWithdrawalCharacter=Player.ContentId;workshopWithdrawalWorld=Player.CurrentWorld.RowId;workshopCombinedHouse=WorkshopHouse();
        workshopCombinedStage=4;workshopCombinedDeadline=now.AddMinutes(3);workshopChestInteraction=default;
        workshopRunning=false;PauseWorkshop(true);
        workshopStatus=deposit?"Entrusting finished part · opening FC chest":"Withdrawing workshop materials · opening FC chest";
    }
    private Dalamud.Game.ClientState.Objects.Types.IGameObject? FindWorkshopChest(Vector3 position) =>
        Objects.Where(o=>o.IsTargetable&&o.ObjectKind==ObjectKind.EventObj&&
            (string.Equals(o.Name.TextValue,"Company Chest",StringComparison.OrdinalIgnoreCase)||string.Equals(DataManager.GetExcelSheet<Lumina.Excel.Sheets.EObjName>(Dalamud.Game.ClientLanguage.English).GetRowOrDefault(o.BaseId)?.Singular.ToString(),"company chest",StringComparison.OrdinalIgnoreCase)))
            .OrderBy(o=>Vector3.DistanceSquared(o.Position,position)).FirstOrDefault();
    private unsafe void TickWorkshopChest(DateTimeOffset now)
    {
        if(workshopCombinedStage==5){
            if(chestRunning){workshopStatus="Workshop FC chest · "+chestStatus;return;}
            if(chestStatus.StartsWith("Stopped",StringComparison.Ordinal))throw new InvalidOperationException(chestStatus);
            if(workshopBulkRunning&&workshopBulkCurrent is {Chest:true}){FinishWorkshopBulkBatch(now);return;}
            if(!workshopChestDeposit){
                var row=workshopChestSupply!;
                var quality=workshopChestHq?RetrievalQuality.HqOnly:RetrievalQuality.NqOnly;
                if(RetrievalHeld(row.ItemId,quality)>=row.SetSize){workshopCombinedStage=3;workshopCombinedDeadline=now.AddMinutes(2);return;}
                CloseSellerAddon("FreeCompanyChest");BeginWorkshopRestock(row,now,chestTried:true);return;
            }
            var id=workshopActive!.PendingDeposit;
            // The chest must have confirmed the original one-item move.
            // A stale bag total may settle later, but cannot replace that receipt.
            var company=FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyFreeCompany.Instance();
            if(id==0 || workshopActive.DepositInFlight!=workshopChestBagBefore ||
                !ReferenceEquals(chestGoals,workshopDepositGoals) || chestPending!=null || chestMoves!=1 ||
                chestOwner!=Player.ContentId || chestWorld!=Player.CurrentWorld.RowId ||
                company==null || company->Id!=chestCompany ||
                !chestGoals.TryGetValue(id,out int remaining) || remaining!=0)
                throw new InvalidOperationException("Finished part was not confirmed in the selected FC chest tab. Check capacity and permissions, then resume.");
            bool settled=WorkshopStockSettled([id]);
            int held=settled?RetrievalHeld(id):workshopChestBagBefore;
            if(!settled || !WorkshopPolicy.DepositReceived(workshopChestBagBefore,held,remaining))
            {
                if(workshopDepositCheckUntil==default)workshopDepositCheckUntil=now.AddSeconds(8);
                if(held!=workshopChestBagBefore || now>=workshopDepositCheckUntil)
                    throw new InvalidOperationException("Finished part bag count did not match the FC chest receipt. Check storage before resuming.");
                workshopStatus="Rechecking the finished part in bags";
                return;
            }
            workshopDepositGoals=null;
            workshopActive.PendingDeposit=0;workshopActive.DepositInFlight=0;
            if(workshopActive.Items.Length==0 && workshopActive.ReadyToCollect==0 && workshopActive.PendingCollection==0)
                WorkshopPolicy.Clear(workshopActive,0,"");
            SaveConfiguration();
            if(WorkshopBatchStored(workshopActive))
            {
                CloseSellerAddon("FreeCompanyChest");
                workshopCombinedStage=0;
                FinishWorkshopBatch(workshopActive);
                return;
            }
            if(WorkshopPolicy.Next(workshopActive)==null){CloseSellerAddon("FreeCompanyChest");StopWorkshop("Queue complete · all finished parts entrusted to FC chest.");return;}
            workshopCombinedStage=3;workshopCombinedDeadline=now.AddMinutes(2);return;
        }
        if(workshopChestDeposit && (workshopActive==null || !WorkshopPolicy.CanDeposit(workshopActive,config.WorkshopDepositParts)))
            throw new InvalidOperationException("Finished part deposit is disabled or awaiting verification.");
        if(VisibleFollowAddon("Request")||VisibleFollowAddon("SelectYesno"))throw new InvalidOperationException("Close the current request or confirmation before resuming.");
        if(SellerAddon("CompanyCraftRecipeNoteBook")!=null){CloseSellerAddon("CompanyCraftRecipeNoteBook");return;}
        if(SellerAddon("SubmarinePartsMenu")!=null){CloseSellerAddon("SubmarinePartsMenu");return;}
        var menu=SellerAddon("SelectString");
        if(menu!=null){var leave=TransportChoices(menu).FindIndex(s=>s=="Nothing.");if(leave<0)throw new InvalidOperationException("Close the current conversation before resuming.");SelectTravelChoice(menu,leave);return;}
        if(SellerAddon("RetainerList")!=null){CloseSellerAddon("RetainerList");return;}
        if(SellerAddon("FreeCompanyChest")!=null){
            if(workshopBulkRunning&&workshopBulkCurrent is {Chest:true} bulk){
                var ids=bulk.Items.Select(e=>e.ItemId).ToHashSet();
                var sources=WorkshopRecordedChest(0).Where(s=>ids.Contains(s.Item)&&RetainerRetrieval.AllowsQuality(s.Hq,bulk.Quality)).Select(s=>s.Page).Distinct().ToArray();
                if(sources.Length==0)throw new InvalidOperationException("Recorded FC chest sources are unavailable. Refresh materials.");
                retrievalError="";StartChest(0,explicitGoals:new(workshopBulkTargets),explicitPages:sources,explicitQuality:bulk.Quality);
                if(!chestRunning)throw new InvalidOperationException(retrievalError.Length>0?retrievalError:"FC chest withdrawal could not start.");
                workshopCombinedStage=5;workshopCombinedDeadline=now.AddMinutes(10);return;
            }
            var quality=workshopChestDeposit?RetrievalQuality.Any:workshopChestHq?RetrievalQuality.HqOnly:RetrievalQuality.NqOnly;
            var id=workshopChestDeposit?workshopActive!.PendingDeposit:workshopChestSupply!.ItemId;
            workshopChestBagBefore=RetrievalHeld(id,quality);
            if(workshopChestDeposit&&workshopChestBagBefore<1)throw new InvalidOperationException("Pending finished part is not in your bags; review the queue before resuming.");
            var goals=new Dictionary<uint,int>{{id,workshopChestDeposit?1:workshopChestGoal}};
            var pages=workshopChestDeposit?new[]{(uint)(19999+Math.Clamp(config.WorkshopChestTab,1,5))}:workshopChestSources;
            retrievalError="";StartChest(workshopChestDeposit?4:0,explicitGoals:goals,explicitPages:pages,explicitQuality:quality);
            if(!chestRunning)throw new InvalidOperationException(retrievalError.Length>0?retrievalError:"FC chest transfer could not start.");
            if(workshopChestDeposit)
            {
                workshopDepositGoals=chestGoals;
                workshopDepositCheckUntil=default;
                workshopActive!.DepositInFlight=workshopChestBagBefore;
                SaveConfiguration();
            }
            workshopCombinedStage=5;workshopCombinedDeadline=now.AddMinutes(5);return;
        }
        var self=Objects.LocalPlayer;if(self==null)return;
        var target=FindWorkshopChest(self.Position);
        if(target==null)throw new InvalidOperationException("No FC chest found nearby. Resume withdrawal near a company chest.");
        if(!ApproachWorkshopTarget(target,4f,now))return;
        if(now<workshopChestInteraction)return;
        if(HousingInteract(target))workshopChestInteraction=now.AddSeconds(3);
    }
}
