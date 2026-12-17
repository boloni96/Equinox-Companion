using System.IO;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private readonly Dictionary<string,DateTimeOffset> receiptRetry=[];
    private readonly Dictionary<(string Owner,long At),Task<PurchaseSearch>> priorReceipts=[];
    private readonly Dictionary<VenturePurchase,Task<bool>> vendorCancellations=[];
    private readonly Dictionary<string,string> receiptReasons=[];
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
        string reason="Item count or gil balance differs from the expected receipt.";
        if(VS.PendingPurchases.TryGetValue(cid,out var pending))
        {
            int held=GearCount(pending.Item);
            if(held<0 || now.ToUnixTimeSeconds()-pending.At<3)return true;
            if(VentureReceiptPolicy.Confirm(VS,cid,owner,now.ToUnixTimeSeconds(),inv->GetGil(),held))
                message=$"Purchase verified · {SearchItemName(pending.Item)} · +1 item · {pending.Price:N0} gil spent";
            else if(pending.ChargeGear && ventureBook.History.Any(x=>x.Character==c.Name &&
                VentureReceiptPolicy.WarningReview(x.Message,x.At-pending.At)))
            {
                if(!vendorCancellations.TryGetValue(pending,out var proof))
                {
                    string dir=Path.Combine(Pi.GetPluginConfigDirectory(),"exports"),name=c.Name;
                    string itemName=ExchangeItemName(pending.Item);
                    bool immediate=ventureBook.History.Any(x=>x.Character==name &&
                        x.Message==VentureReceiptPolicy.WarningHold && x.At-pending.At is >=0 and <=4);
                    vendorCancellations[pending]=Task.Run(()=>VentureReceiptPolicy.FindCancellation(dir,pending,name,itemName,immediate));
                    return true;
                }
                if(!proof.IsCompleted)return true;
                vendorCancellations.Remove(pending);
                if(VentureReceiptPolicy.NoPurchase(VS,cid,pending,owner,inv->GetGil(),held,
                    proof.IsCompletedSuccessfully && proof.Result))
                {
                    SupplyVerified(cid);
                    message=$"Cancelled purchase verified · {SearchItemName(pending.Item)} · no gil spent";
                }
                else reason=$"Check {SearchItemName(pending.Item)} · {held} held (was {pending.Before}) · "+
                    $"{inv->GetGil():N0} gil (was {pending.Gil:N0}) · cancellation unconfirmed.";
            }
        }
        else
        {
            var key=(owner,PriorTimeout(c));
            if(!priorReceipts.TryGetValue(key,out var task))
            {
                string dir=Path.Combine(Pi.GetPluginConfigDirectory(),"exports"), name=c.Name;
                var local=config.Discoveries.ToArray();
                priorReceipts[key]=Task.Run(()=>VentureReceiptPolicy.Search(dir,owner,name,key.Item2,local));
                return true;
            }
            if(!task.IsCompleted)return true;
            var search=task.IsCompletedSuccessfully?task.Result:new PurchaseSearch(null,"Vendor report read failed.");
            reason=search.Reason;
            if(search.Purchase is {} prior)
            {
                if(prior.At/86400>=now.ToUnixTimeSeconds()/86400)
                    reason="Earlier purchase has no wallet snapshot. Waiting for the next UTC day.";
                else if(DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(prior.Item) is not {} item ||
                    item.Rarity!=1 || item.EquipSlotCategory.RowId==0 || item.PriceMid is 0 or >999999999)
                    reason="Previous item is not recognized as basic vendor equipment.";
                else if(!prior.FromHistory && !VentureGearPolicy.Prompt(prior.Prompt,ExchangeItemName(prior.Item),(int)item.PriceMid))
                    reason="Vendor prompt did not match the exact item and price.";
                else if(prior.FromHistory && !(VSnapshot(cid)?.Rows.Any(r=>r.Job>0 && r.Level>=item.LevelEquip &&
                    VendorPieces(r.Job).Any(o=>o.Item==prior.Item && o.Price==item.PriceMid))==true))
                    reason="No matching basic vendor offer for this character’s retainers.";
                else
                {
                    int held=GearCount(prior.Item);
                    if(held<0 || SupplySlots() is not {} slots)return true;
                    // Receipt verification is separate from permission to equip the item.
                    if(held!=1 || slots.Values.Count(id=>id==prior.Item)!=1)
                        reason=$"Expected one normal-quality {SearchItemName(prior.Item)}. Found {held}.";
                    else if(prior.Slot<0 || slots.GetValueOrDefault((prior.Bag,prior.Slot))!=prior.Item)
                        reason=SearchItemName(prior.Item)+" is not in its recorded slot.";
                    else
                    {
                        SupplyVerified(cid);
                        string proof=prior.FromHistory?"matched timeout, storage history and vendor offer":"matched vendor prompt and storage history";
                        message=$"Earlier item received · {SearchItemName(prior.Item)} · {proof} · no saved gil balance";
                    }
                }
            }
            priorReceipts.Remove(key);
        }
        if(message==null)
        {
            if(receiptRetry.GetValueOrDefault(cid)<=now || receiptReasons.GetValueOrDefault(cid)!=reason)
                VentureNote(c.Name,"Vendor purchase on hold · "+reason);
            receiptReasons[cid]=reason;
            receiptRetry[cid]=now.AddHours(1);
            return false;
        }
        receiptReasons.Remove(cid);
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
