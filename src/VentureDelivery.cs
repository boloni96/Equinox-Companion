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
    private static unsafe uint[] SupplySlots()
    {
        var inv=InventoryManager.Instance();
        if(inv==null)return [];
        uint[] ids=new uint[140];
        for(int i=0;i<4;i++)
        {
            var bag=inv->GetInventoryContainer((InventoryType)i);
            if(bag==null || !bag->IsLoaded || bag->Size!=35 || bag->Items==null)return [];
            for(int j=0;j<35;j++)ids[i*35+j]=bag->Items[j].ItemId;
        }
        return ids;
    }
    private void SupplyLoot(VRun run)
    {
        string cid=run.Target.Id;
        bool quick=run.Row.Task==VenturePolicy.Quick;
        if(quick)SupplyLog(cid,new(SupplyNow,Quick:1));
        var after=SupplySlots();
        if(after.Length!=140 || run.BeforeLoot.Length!=140)return;
        if(!VS.Loot.TryGetValue(cid,out var loot))VS.Loot[cid]=loot=[];
        loot.RemoveAll(s=>s.At<SupplyNow-86400 || s.Bag is <0 or >3 || s.Slot is <0 or >34 || after[s.Bag*35+s.Slot]!=s.Item);
        foreach(var (id,count) in run.Rewards)
        {
            if(count!=1 || run.BeforeLoot.Contains(id) || after.Count(x=>x==id)!=1 ||
               DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(id) is not {} item || item.EquipSlotCategory.RowId==0)continue;
            int index=Array.IndexOf(after,id);
            if(index<0 || run.BeforeLoot[index]!=0)continue;
            loot.RemoveAll(s=>s.Item==id);
            loot.Add(new(id,index/35,index%35,SupplyNow,quick));
            ventureDirty=true;
        }
        run.BeforeLoot=[];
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
        if(ids.Length!=140 || CurrentSharedCharacter()?.Id!=cid)return pieces;
        var counts=ids.CountBy(x=>x).ToDictionary(x=>x.Key,x=>x.Value);
        var rewards=VS.Loot.GetValueOrDefault(cid);
        for(int i=0;i<ids.Length;i++)
        {
            uint id=ids[i];
            if(id==0 || DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(id) is not {} item ||
                item.EquipSlotCategory.RowId==0)continue;
            var slot=InventoryManager.Instance()->GetInventoryContainer((InventoryType)(i/35))->GetInventorySlot(i%35);
            var stamp=rewards?.FirstOrDefault(x=>x.Item==id && x.Bag==i/35 && x.Slot==i%35 && x.At>=SupplyNow-86400);
            var price=supplyPrices.GetValueOrDefault((Player.HomeWorld.RowId,id));
            string reason=sets==null?"Gear sets unavailable":sets.Contains(id)?"Gear set":
                SupplyReserved(id)?"Protected / Organizer":counts[id]!=1?"Duplicate copies":
                item.Rarity is <2 or >3 || item.IsCollectable?"Rarity / collectible":
                !PlainPiece(slot)?"HQ, worn, dyed, melded or special":
                !cfg.BagGear && stamp==null?"No verified venture receipt":
                !item.IsUntradable && cfg.SaleLimit==0?"Marketable":
                !item.IsUntradable && (price==null || !VentureSupplyPolicy.PriceAllowed(cfg.SaleLimit,price.Median,price.Asking,price.Sales,
                    DateTimeOffset.UtcNow-price.Checked))?"High or unverified market value":"";
            pieces.Add(new(id,i/35,i%35,reason,stamp?.Quick==true,!item.IsUntradable));
        }
        return pieces;
    }

    // Only entries also offered by the current Expert Delivery list qualify.
    // A selected row is provisional. Match the reward dialog and the live bag slot again before delivery.
    private unsafe List<SupplyPiece>? SupplyList(string cid)
    {
        var list=(AddonGrandCompanySupplyList*)SellerAddon("GrandCompanySupplyList");
        var agent=AgentGrandCompanySupply.Instance();
        if(list==null || list->SelectedTab!=2 || agent==null || agent->ItemArray==null ||
           agent->NumItems is <0 or >600 || !ShopUInt(&list->AtkUnitBase,6,out uint count) || count>500)return null;
        var result=new List<SupplyPiece>();
        if(count==0)return result;
        var eligible=SupplyPreview(cid).Where(p=>p.Block=="").ToDictionary(p=>p.Id);
        for(int i=11;i<agent->NumItems;i++)
        {
            ref var entry=ref agent->ItemArray[i];
            if(!eligible.TryGetValue(entry.ItemId,out var p) || entry.ItemLocation!=1 || (int)entry.Inventory!=p.Bag ||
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
