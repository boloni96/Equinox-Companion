using System.IO;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private readonly Dictionary<string,DateTimeOffset> receiptRetry=[];
    private readonly Dictionary<(string Owner,long At),Task<PriorGearPurchase?>> priorReceipts=[];
    private DateTimeOffset receiptPoll;

    private static unsafe int GearCount(uint item)
    {
        var inv=InventoryManager.Instance();
        if(inv==null || item==0)return -1;
        int count=0;
        foreach(var type in GearBags)
        {
            var bag=inv->GetInventoryContainer(type);
            if(bag==null || !bag->IsLoaded || bag->Items==null || bag->Size is <1 or >100)return -1;
            for(int i=0;i<bag->Size;i++)
            {
                var slot=bag->GetInventorySlot(i);
                if(slot==null)return -1;
                if(slot->ItemId==item && (slot->Flags&InventoryItem.ItemFlags.HighQuality)==0)
                    count+=slot->Quantity;
            }
        }
        return count;
    }

    private void StartVendorReview(string cid,uint item,int price,long gil,int held,bool charge)
    {
        if(Player.ContentId==0 || CurrentSharedCharacter()?.Id!=cid || held<0 || item==0 || price<=0 || gil<price)
            throw new InvalidOperationException("Vendor receipt could not be recorded.");
        VS.BeginReview(cid,$"Buy 1 × {SearchItemName(item)} for {price:N0} gil · {gil:N0} gil before purchase",vendor:true);
        VS.PendingPurchases[cid]=new(Player.ContentId.ToString(),item,price,gil,held,SupplyNow,charge);
        receiptRetry.Remove(cid);
        ventureDirty=true;
        SaveConfiguration();
    }

    private long PriorTimeout(SharedCharacter c)=>ventureBook.History.FirstOrDefault(x=>
        x.Character==c.Name && x.Message==VentureReceiptPolicy.Timeout)?.At??0;
    private bool CanCheckPurchase(SharedCharacter c)=>VS.Review.Contains(c.Id) && !VS.PendingFits.ContainsKey(c.Id) &&
        !string.IsNullOrEmpty(c.ContentId) && (VS.PendingPurchases.TryGetValue(c.Id,out var p)?
            VS.VendorReviews.Contains(c.Id) && p.Owner==c.ContentId:
            VentureReceiptPolicy.Legacy(VS,c.Id) && PriorTimeout(c)>0);
    private bool ReceiptDue(string cid,DateTimeOffset now)=>VS.Review.Contains(cid) &&
        receiptRetry.GetValueOrDefault(cid)<=now &&
        config.SharedRoster?.People.SelectMany(p=>p.Characters).FirstOrDefault(c=>c.Id==cid) is {} target &&
        CanCheckPurchase(target);

    // Called only while idle or before the first bell visit. Never complete an in-flight vendor action here.
    // Returns true only while waiting for the client or an asynchronous local report read.
    private unsafe bool CheckPendingPurchase(SharedCharacter c,DateTimeOffset now)
    {
        var cid=c.Id;
        if(!CanCheckPurchase(c) || !Player.IsLoaded || Player.ContentId==0 ||
            c.ContentId!=Player.ContentId.ToString() || CurrentSharedCharacter()?.Id!=cid ||
            Player.CurrentWorld.RowId!=Player.HomeWorld.RowId)return false;
        var inv=InventoryManager.Instance();
        if(character!=Player.ContentId || now<characterReadyAt || inv==null || StorageOperationsPending() ||
            VisibleFollowAddon("SelectYesno") || VisibleFollowAddon("Shop"))return true;
        string owner=Player.ContentId.ToString();
        string? message=null;
        if(VS.PendingPurchases.TryGetValue(cid,out var pending))
        {
            int held=GearCount(pending.Item);
            if(held<0 || now.ToUnixTimeSeconds()-pending.At<3)return true;
            if(VentureReceiptPolicy.Confirm(VS,cid,owner,now.ToUnixTimeSeconds(),inv->GetGil(),held))
                message=$"Purchase verified · {SearchItemName(pending.Item)} · +1 item · {pending.Price:N0} gil spent";
        }
        else
        {
            var key=(owner,PriorTimeout(c));
            if(!priorReceipts.TryGetValue(key,out var task))
            {
                string dir=Path.Combine(Pi.GetPluginConfigDirectory(),"exports"), name=c.Name;
                priorReceipts[key]=Task.Run(()=>VentureReceiptPolicy.Find(dir,owner,name,key.Item2));
                return true;
            }
            if(!task.IsCompleted)return true;
            if(task.IsCompletedSuccessfully && task.Result is {} prior && prior.At/86400<now.ToUnixTimeSeconds()/86400 &&
                DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(prior.Item) is {} item &&
                item.Rarity==1 && item.EquipSlotCategory.RowId!=0 && item.PriceMid is >0 and <=999999999 &&
                VentureGearPolicy.Prompt(prior.Prompt,ExchangeItemName(prior.Item),(int)item.PriceMid))
            {
                int held=GearCount(prior.Item);
                if(held<0)return true;
                if(held==1 && GearStock()?.GetValueOrDefault(prior.Item)?.Count==1)
                {
                    SupplyVerified(cid);
                    message=$"Earlier item received · {SearchItemName(prior.Item)} · matched vendor prompt and storage history · no saved gil balance";
                }
            }
        }
        if(message==null)
        {
            if(receiptRetry.GetValueOrDefault(cid)<=now)
                VentureNote(c.Name,"Could not verify vendor receipt · full preparation remains on hold. Check Preparation.");
            receiptRetry[cid]=now.AddHours(1);
            return false;
        }
        receiptRetry.Remove(cid);
        gearCooldown.Remove(cid);
        supplyRetry.Remove(cid);
        ventureRetry.Remove(cid);
        ventureDirty=true;
        VentureNote(c.Name,message);
        SaveConfiguration();
        return false;
    }
}
