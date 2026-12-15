using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private sealed record SupplyPiece(uint Id,int Bag,int Slot,string Block,bool Quick,bool Market,int Index=-1,int Seals=0);
    private readonly Dictionary<(uint World,uint Item),MarketSearch.LootPrices> supplyPrices=[];
    private Task<MarketSearch.LootBatch>? supplyPriceRequest;
    private uint supplyPriceWorld;
    private DateTimeOffset supplyPriceNext;
    private static unsafe Dictionary<(int Bag,int Slot),uint>? SupplySlots()
    {
        var inv=InventoryManager.Instance();
        if(inv==null)return null;
        var ids=new Dictionary<(int Bag,int Slot),uint>(640);
        foreach(var type in GearBags)
        {
            var bag=inv->GetInventoryContainer(type);
            if(bag==null || !bag->IsLoaded || bag->Size is <1 or >100 || bag->Items==null ||
               (int)type<4 && bag->Size!=35)return null;
            for(int j=0;j<bag->Size;j++)ids[((int)type,j)]=bag->Items[j].ItemId;
        }
        return ids;
    }
    private sealed record RewardRead(string Cid,string Owner,long Through,Task<SupplyStamp[]> Task);
    private RewardRead? rewardRead;
    private DateTimeOffset rewardPoll;
    private readonly HashSet<string> supplyEmpty=[];
    private void RewardAvailable(string cid)
    {
        previewRefresh=0;
        ventureDirty=true;
        // Only an empty check is stale. Travel failure and completed trip cooldowns remain.
        if(supplyEmpty.Remove(cid))supplyRetry.Remove(cid);
    }

    private void CheckRewardHistory(DateTimeOffset now)
    {
        if(now<rewardPoll)return;
        rewardPoll=now.AddSeconds(3);
        if(CurrentSharedCharacter() is not {} c || Player.ContentId==0 ||
            c.ContentId!=Player.ContentId.ToString() || Player.HomeWorld.RowId!=Player.CurrentWorld.RowId)return;
        string cid=c.Id,owner=Player.ContentId.ToString();
        long stamp=now.ToUnixTimeSeconds();
        var cfg=SupplyFor(cid);
        if(rewardRead is {} pending)
        {
            if(!pending.Task.IsCompleted)return;
            rewardRead=null;
            if(!pending.Task.IsCompletedSuccessfully || pending.Cid!=cid || pending.Owner!=owner ||
                !cfg.ArmouryRewards || !cfg.Deliver || SupplySlots() is not {} live)return;
            VS.RewardHistoryThrough[cid]=pending.Through;
            ventureDirty=true;
            foreach(var reward in pending.Task.Result)
            {
                if(reward.At<stamp-86400 || live.GetValueOrDefault((reward.Bag,reward.Slot))!=reward.Item ||
                    live.Values.Count(x=>x==reward.Item)!=1)continue;
                if(!VS.Loot.TryGetValue(cid,out var loot))VS.Loot[cid]=loot=[];
                if(loot.Any(s=>s.Item==reward.Item && s.At>=reward.At))continue;
                loot.RemoveAll(s=>s.Item==reward.Item);
                loot.Add(reward);
                RewardAvailable(cid);
                VentureNote(c.Name,"Verified recent Armoury reward · "+SearchItemName(reward.Item)+" · subject to delivery protections");
            }
            return;
        }
        if(!cfg.Deliver || !cfg.ArmouryRewards || VSnapshot(cid)?.Rows is not {Length:>0} rows)return;
        rewardPoll=now.AddSeconds(15);
        long through=VS.RewardHistoryThrough.GetValueOrDefault(cid);
        if(!ventureBook.History.Any(h=>h.Character==c.Name && h.Item!=0 && h.Quantity==1 && h.At>through &&
            h.At>=stamp-86400 && h.At<=stamp-15 && VS.Loot.GetValueOrDefault(cid)?.Any(s=>s.Item==h.Item && s.At>=h.At-1)!=true &&
            DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(h.Item) is {} item &&
            item.EquipSlotCategory.RowId!=0))return;
        if(SupplySlots() is not {} slots)return;
        var snapshots=config.Discoveries.ToArray();
        var history=ventureBook.History.ToArray();
        string name=c.Name,quick=VInfo(VenturePolicy.Quick)?.Name??"";
        rewardRead=new(cid,owner,stamp-15,Task.Run(()=>VentureReceiptPolicy.RecoverRewards(
            owner,name,rows,history,snapshots,slots,through,stamp,quick)));
        rewardPoll=now.AddSeconds(1);
    }

    private void SupplyLoot(VRun run)
    {
        string cid=run.Target.Id;
        bool quick=run.Row.Task==VenturePolicy.Quick;
        if(quick)SupplyLog(cid,new(SupplyNow,Quick:1));
        var after=SupplySlots();
        var before=run.BeforeLoot;
        run.BeforeLoot=null;
        if(after==null || before==null)return;
        if(!VS.Loot.TryGetValue(cid,out var loot))VS.Loot[cid]=loot=[];
        loot.RemoveAll(s=>s.At<SupplyNow-86400 || after.GetValueOrDefault((s.Bag,s.Slot))!=s.Item);
        foreach(var (id,count) in run.Rewards)
        {
            if(count!=1 || !VentureReceiptPolicy.NewReward(before,after,id,out var location) ||
               DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(id) is not {} item || item.EquipSlotCategory.RowId==0)continue;
            loot.RemoveAll(s=>s.Item==id);
            loot.Add(new(id,location.Bag,location.Slot,SupplyNow,quick));
            RewardAvailable(cid);
        }
    }
    private static unsafe HashSet<uint>? SupplyGearSets()
    {
        var module=RaptureGearsetModule.Instance();
        if(module==null || !Player.IsLoaded)return null;
        var ids=new HashSet<uint>();
        foreach(var entry in module->Entries)
            if((entry.Flags&RaptureGearsetModule.GearsetFlag.Exists)!=0)
                foreach(var item in entry.Items)ids.Add(item.ItemId%1000000);
        return ids;
    }
    private bool SupplyReserved(uint id)
    {
        if(VS.Protect.Contains(id) || config.DuplicateDepositExclusions.Contains(id) ||
            config.Seller.ExcludedItems.Contains(id) || config.Seller.MinimumPrices.ContainsKey(id) ||
            retrievalPlan.Any(p=>p.ItemId==id) || retrievalEntrust?.Protected.Contains(id)==true ||
            config.ArmoireExcludedItems.GetValueOrDefault(Player.ContentId)?.Contains(id)==true)return true;
        var category=OrganizeCategory(id);
        return (config.RetainerAssignments.GetValueOrDefault(Player.ContentId)??[]).Any(x=>x.Items.Contains(id)||x.Categories.Contains(category)) ||
            config.RetrievalPresets.Any(p=>p.Items.Any(i=>i.ItemId==id) || p.Entrust?.Protected.Contains(id)==true ||
                p.Entrust?.Keep.GetValueOrDefault(id)>0 || p.Entrust?.CategoryKeep.GetValueOrDefault(category)>0);
    }
    private static unsafe bool PlainPiece(InventoryItem* slot)=>slot!=null && !slot->IsSymbolic && slot->Quantity==1 &&
        slot->Flags==InventoryItem.ItemFlags.None && slot->GlamourId==0 && slot->SpiritbondOrCollectability==0 &&
        slot->GetMateriaCount()==0 && slot->GetStain(0)==0 && slot->GetStain(1)==0;
    private unsafe List<SupplyPiece> SupplyPreview(string cid)
    {
        var pieces=new List<SupplyPiece>();
        var cfg=SupplyFor(cid);
        var ids=SupplySlots();
        var sets=SupplyGearSets();
        if(ids==null || CurrentSharedCharacter()?.Id!=cid)return pieces;
        var counts=ids.Values.CountBy(x=>x).ToDictionary(x=>x.Key,x=>x.Value);
        var rewards=VS.Loot.GetValueOrDefault(cid);
        long now=SupplyNow;
        foreach(var (location,id) in ids)
        {
            if(id==0 || sets?.Contains(id)==true)continue;
            var (bag,index)=location;
            var stamp=rewards?.FirstOrDefault(x=>x.Item==id && x.Bag==bag && x.Slot==index && x.At>=now-86400 && x.At<=now);
            if(bag>3 && stamp==null)continue;
            if(DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(id) is not {} item ||
                item.EquipSlotCategory.RowId==0)continue;
            var slot=InventoryManager.Instance()->GetInventoryContainer((InventoryType)bag)->GetInventorySlot(index);
            var price=supplyPrices.GetValueOrDefault((Player.HomeWorld.RowId,id));
            string reason=sets==null?"Gear sets unavailable":
                SupplyReserved(id)?"Protected / Organizer":counts[id]!=1?"Duplicate copies":
                item.Rarity is <2 or >3 || item.IsCollectable?"Rarity / collectible":
                !PlainPiece(slot)?"HQ, worn, dyed, melded or special":
                !VentureReceiptPolicy.EligibleSource(cfg,bag,stamp!=null)?
                    (bag>3?"Armoury rewards off":"No verified venture receipt"):
                !item.IsUntradable && cfg.SaleLimit==0?"Marketable":
                !item.IsUntradable && (price==null || !VentureSupplyPolicy.PriceAllowed(cfg.SaleLimit,price.Median,price.Asking,price.Sales,
                    DateTimeOffset.UtcNow-price.Checked))?"High or unverified market value":"";
            pieces.Add(new(id,bag,index,reason,stamp?.Quick==true,!item.IsUntradable));
        }
        return pieces;
    }

    // Find the localized entry instead of assuming the order of the three filters.
    private unsafe int GearSetFilter(AddonGrandCompanySupplyList* list,out bool selected)
    {
        selected=false;
        if(list==null || !list->AtkUnitBase.IsReady || list->SelectedTab!=2)return -1;
        var drop=list->FilterDropdown;
        if(drop==null || drop->IsOpen || drop->List==null || drop->List->GetItemCount() is not 3)return -1;
        string target=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Addon>().GetRowOrDefault(4618)?.Text.ToString()??"";
        string[] labels=new string[3];
        for(int i=0;i<3;i++)labels[i]=TravelMenuText(drop->List->GetItemLabel(i).Value)??"";
        int index=VentureReceiptPolicy.FilterIndex(labels,target);
        if(index<0 || drop->List->GetItemDisabledState(index))return -1;
        selected=drop->GetSelectedItemIndex()==index;
        return index;
    }

    // Only entries also offered by the current Expert Delivery list qualify.
    // A selected row is provisional. Match the reward dialog and the live bag slot again before delivery.
    private unsafe List<SupplyPiece>? SupplyList(string cid)
    {
        var list=(AddonGrandCompanySupplyList*)SellerAddon("GrandCompanySupplyList");
        var agent=AgentGrandCompanySupply.Instance();
        if(GearSetFilter(list,out bool filtered)<0 || !filtered || agent==null || agent->ItemArray==null ||
           agent->NumItems is <0 or >600 || !ShopUInt(&list->AtkUnitBase,6,out uint count) || count>500)return null;
        var result=new List<SupplyPiece>();
        if(count==0)return result;
        var eligible=SupplyPreview(cid).Where(p=>p.Block=="").ToDictionary(p=>p.Id);
        for(int i=11;i<agent->NumItems;i++)
        {
            ref var entry=ref agent->ItemArray[i];
            if(!eligible.TryGetValue(entry.ItemId,out var p) || entry.ItemLocation!=(p.Bag>3?2:1) || (int)entry.Inventory!=p.Bag ||
                entry.Slot!=p.Slot || entry.IsHighQuality || entry.IsArmouryGearsetItem || entry.SealReward is <=0 or >10000)continue;
            // Filters/sorting differ by client. Use the exact displayed row name, never the inventory sort order.
            var control=list->ExpertDeliveryList;
            if(control==null || control->ListLength!=count)continue;
            string name=ExchangeItemName(p.Id);
            if(name.Length==0)continue;
            for(int j=Math.Max(0,control->FirstVisibleItemIndex);j<Math.Min((int)count,control->FirstVisibleItemIndex+Math.Max(1,(int)control->VisibleRowCount)+1);j++)
            {
                var renderer=control->GetItemRenderer(j);
                if(renderer==null || !TravelNodeText(&renderer->UldManager).Any(x=>x.Trim()==name))continue;
                result.Add(p with{Index=j,Seals=entry.SealReward});break;
            }
        }
        return result;
    }
}
