using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Inventory.InventoryEventArgTypes;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private readonly VentureMarket ventureMarket=new();
    private readonly VentureGearWatch rewardWatch=new();
    private void ObserveRewardChanges(IReadOnlyCollection<InventoryEventArgs> changes)
    {
        if(!rewardWatch.Watching(Player.ContentId))return;
        foreach(var change in changes)
        {
            if(!GearBags.Contains((InventoryType)change.Item.ContainerType))continue;
            if(change is InventoryItemChangedArgs edit)rewardWatch.Change(edit.OldItemState.ItemId,-1);
            rewardWatch.Change(change.Item.ItemId,change is InventoryItemRemovedArgs?-1:1);
        }
        rewardWatch.FinishBatch();
    }
    private unsafe VentureGearMark? ReadRewardMark(uint id,int bag,int index)
    {
        var inv=InventoryManager.Instance();
        if(inv==null)return null;
        var slot=RewardSlot(inv->GetInventorySlot((InventoryType)bag,index),bag,index);
        if(slot==null || slot->IsSymbolic || slot->ItemId!=id || slot->Quantity!=1)return null;
        var m=slot->Materia;
        var g=slot->MateriaGrades;
        return new(slot->CrafterContentId,slot->Condition,(byte)slot->Flags,slot->SpiritbondOrCollectability,
            slot->GlamourId,slot->Stains[0],slot->Stains[1],
            (m[0],m[1],m[2],m[3],m[4]),(g[0],g[1],g[2],g[3],g[4]));
    }
    private void RememberReward(SupplyStamp stamp)
    {
        rewardWatch.Remember(Player.ContentId,SupplyNow,stamp,ReadRewardMark(stamp.Item,stamp.Bag,stamp.Slot));
    }
    // Only the item in our own price editor may be temporarily symbolic.
    private unsafe InventoryItem* RewardSlot(InventoryItem* slot,int bag,int index)
    {
        if(slot!=null && slot->IsSymbolic && ventureRun?.Posting?.Piece is {} p &&
            p.Bag==bag && p.Slot==index && SellerAddon("RetainerSell")!=null &&
            SellerEditorItem(out var inventory,out var position)==SellerNativeInterop.Resolve(slot) &&
            (int)inventory==bag && position==index)return SellerNativeInterop.Resolve(slot);
        return slot;
    }
    private unsafe Dictionary<(int Bag,int Slot),uint>? SupplySlots()
    {
        var inv=InventoryManager.Instance();
        if(inv==null)return null;
        var ids=new Dictionary<(int Bag,int Slot),uint>(640);
        foreach(var type in GearBags)
        {
            var bag=inv->GetInventoryContainer(type);
            if(bag==null || !bag->IsLoaded || bag->Size is <1 or >100 || bag->Items==null ||
               (int)type<4 && bag->Size!=35)return null;
            for(int j=0;j<bag->Size;j++)
            {
                var slot=RewardSlot(&bag->Items[j],(int)type,j);
                if(slot==null || slot->IsSymbolic)return null;
                ids[((int)type,j)]=slot->ItemId;
            }
        }
        return ids;
    }
    private sealed record RewardRead(string Cid,string Owner,long Through,bool Armoury,Task<SupplyStamp[]> Task);
    private RewardRead? rewardRead;
    private DateTimeOffset rewardPoll;
    private readonly HashSet<string> supplyEmpty=[];
    private int rewardInventoryRevision;
    private ulong rewardInventoryOwner;
    private DateTimeOffset rewardInventoryNext;

    private bool RewardInventoryReady(DateTimeOffset now)=>Player.IsLoaded && Player.ContentId!=0 &&
        character==Player.ContentId && (now>=characterReadyAt || Conditions[ConditionFlag.OccupiedSummoningBell]) &&
        !Conditions[ConditionFlag.BetweenAreas] && !Conditions[ConditionFlag.BetweenAreas51] &&
        !Conditions[ConditionFlag.LoggingOut] && now>=navigationArrivalReadyAt;

    private void CheckRecordedRewards(DateTimeOffset now)
    {
        if(VS.Loot.Count==0 || !RewardInventoryReady(now) ||
            ventureRun?.Posting?.Phase is PostPhase.Open or PostPhase.Cancel)return;
        int revision=System.Threading.Volatile.Read(ref workshopInventoryRevision);
        if(rewardInventoryOwner==Player.ContentId && revision==rewardInventoryRevision && now<rewardInventoryNext)return;
        if(!VentureInventorySettled())return;
        rewardInventoryOwner=Player.ContentId;
        rewardInventoryRevision=revision;
        rewardInventoryNext=now.AddSeconds(5);
        if(CurrentSharedCharacter() is not {} c || c.ContentId!=Player.ContentId.ToString() ||
            VS.Loot.GetValueOrDefault(c.Id) is not {Count:>0} loot || !loot.Any(s=>!s.Retired) ||
            SupplySlots() is not {} live)return;
        RefreshReceipts(loot,live,now.ToUnixTimeSeconds());
    }
    private void RefreshReceipts(List<SupplyStamp> loot,Dictionary<(int Bag,int Slot),uint> live,long now)
    {
        // Listing verification owns the original receipt until the retainer is recalled.
        // Keep the pre-collection records intact until the new drop and its
        // inventory delta can be applied together. The GC also owns its receipt.
        if(ventureRun?.Posting?.Phase==PostPhase.Receipt ||
            ventureRun is {BeforeLoot:not null,Stage:VStage.Report or VStage.Ask or VStage.Category or VStage.Verify} ||
            ventureRun?.Visit?.Phase==SupplyPhase.Delivered)return;
        if(!rewardWatch.Scan(Player.ContentId,loot,live,now,ReadRewardMark))return;
        ventureDirty=true;
        previewRefresh=0;
    }
    private void RewardAvailable(string cid)
    {
        previewRefresh=0;
        ventureDirty=true;
        // Only an empty check is stale. Travel failure and completed trip cooldowns remain.
        if(supplyEmpty.Remove(cid))supplyRetry.Remove(cid);
    }

    private void CheckRewardHistory(DateTimeOffset now)
    {
        if(now<rewardPoll || !RewardInventoryReady(now) || !VentureInventorySettled())return;
        rewardPoll=now.AddSeconds(3);
        if(CurrentSharedCharacter() is not {} c || Player.ContentId==0 ||
            c.ContentId!=Player.ContentId.ToString() || Player.HomeWorld.RowId!=Player.CurrentWorld.RowId)return;
        string cid=c.Id,owner=Player.ContentId.ToString();
        long stamp=now.ToUnixTimeSeconds();
        var cfg=SupplyFor(cid);
        bool checkGear=cfg.Deliver || cfg.StoreRewards && cfg.KeepAppearances;
        if(rewardRead is {} pending)
        {
            if(!pending.Task.IsCompleted)return;
            rewardRead=null;
            if(!pending.Task.IsCompletedSuccessfully || pending.Cid!=cid || pending.Owner!=owner ||
                !checkGear || SupplySlots() is not {} live)return;
            VS.RewardBagHistoryThrough[cid]=pending.Through;
            if(pending.Armoury && cfg.ArmouryRewards)VS.RewardHistoryThrough[cid]=pending.Through;
            ventureDirty=true;
            foreach(var reward in pending.Task.Result)
            {
                if(!VentureReceiptPolicy.EligibleSource(cfg,reward.Bag,true) ||
                    reward.At<stamp-VentureReceiptPolicy.RecoverySeconds || live.GetValueOrDefault((reward.Bag,reward.Slot))!=reward.Item ||
                    live.Values.Count(x=>x==reward.Item)!=1 ||
                    DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(reward.Item) is not {} gear ||
                    gear.EquipSlotCategory.RowId==0)continue;
                if(!VS.Loot.TryGetValue(cid,out var loot))VS.Loot[cid]=loot=[];
                if(loot.Any(s=>s.Item==reward.Item && (!s.Retired || s.At>=reward.At-1)))continue;
                loot.RemoveAll(s=>s.Item==reward.Item);
                loot.Add(reward);
                RememberReward(reward);
                RewardAvailable(cid);
                var source=reward.Bag<4?$"Bag {reward.Bag+1}, slot {reward.Slot+1}":"Armoury Chest";
                VentureNote(c.Name,"Verified recent venture gear · "+SearchItemName(reward.Item)+" · "+source);
            }
            return;
        }
        if(!checkGear || VSnapshot(cid)?.Rows is not {Length:>0} rows)return;
        rewardPoll=now.AddSeconds(15);
        long through=cfg.ArmouryRewards?VS.RewardHistoryThrough.GetValueOrDefault(cid):long.MaxValue;
        long bagThrough=VS.RewardBagHistoryThrough.GetValueOrDefault(cid);
        if(!ventureBook.History.Any(h=>h.Character==c.Name && h.Item!=0 && h.Quantity==1 && h.At>Math.Min(through,bagThrough) &&
            h.At>=stamp-VentureReceiptPolicy.RecoverySeconds && h.At<=stamp-15 && VS.Loot.GetValueOrDefault(cid)?.Any(s=>s.Item==h.Item && (!s.Retired || s.At>=h.At-1))!=true &&
            DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(h.Item) is {} item &&
            item.EquipSlotCategory.RowId!=0))return;
        if(SupplySlots() is not {} slots)return;
        var snapshots=config.Discoveries.ToArray();
        var history=ventureBook.History.ToArray();
        string name=c.Name,quick=VInfo(VenturePolicy.Quick)?.Name??"";
        rewardRead=new(cid,owner,stamp-15,cfg.ArmouryRewards,Task.Run(()=>VentureReceiptPolicy.RecoverRewards(
            owner,name,rows,history,snapshots,slots,through,stamp,quick,bagThrough)));
        rewardPoll=now.AddSeconds(1);
    }

    private void SupplyLoot(VRun run,Dictionary<(int Bag,int Slot),uint>? after)
    {
        string cid=run.Target.Id;
        bool quick=run.Row.Task==VenturePolicy.Quick;
        long collected=SupplyNow;
        if(quick)
        {
            uint? gear=VentureSupplyPolicy.QuickGear(run.Rewards,id=>
                DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(id) is {} item
                    ?item.EquipSlotCategory.RowId!=0:null);
            VS.TrackQuick(cid,collected,run.Row.Name,run.Row.Return,gear,DeliveryCreditCompany(run.Owner));
            SupplyLog(cid,new(collected,Quick:1));
        }
        var before=run.BeforeLoot;
        run.BeforeLoot=null;
        if(after==null || before==null)return;
        if(!VS.Loot.TryGetValue(cid,out var loot))VS.Loot[cid]=loot=[];
        foreach(var group in run.Rewards.GroupBy(x=>x.Id))
        {
            uint id=group.Key;
            if(DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(id) is not {} item ||
               item.EquipSlotCategory.RowId==0 || !VentureReceiptPolicy.RecordDrops(loot,before,after,id,
                   group.Sum(x=>x.Count),collected,quick,run.Row.Name,ReadRewardMark))continue;
            run.PendingDelivery=true;
            RewardAvailable(cid);
        }
        RefreshReceipts(loot,after,collected);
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
    private VentureGearProtection GearProtections()=>new(config,VS,Player.ContentId,retrievalPlan,retrievalEntrust);
    private bool SupplyReserved(uint id)=>GearProtections().ReservedForPreparation(id,OrganizeCategory(id));
    private static unsafe bool PlainPiece(InventoryItem* slot,bool hq=false)=>slot!=null && !slot->IsSymbolic && slot->Quantity==1 &&
        slot->Flags==(hq?InventoryItem.ItemFlags.HighQuality:InventoryItem.ItemFlags.None) && slot->GlamourId==0 && slot->SpiritbondOrCollectability==0 &&
        slot->GetMateriaCount()==0 && slot->GetStain(0)==0 && slot->GetStain(1)==0;
    private unsafe List<SupplyPiece> SupplyPreview(string cid,List<(uint Id,int Bag,int Slot)>? protectedGear=null,
        VRun? delivery=null,uint onlyItem=0,bool manualStorage=false)
    {
        var pieces=new List<SupplyPiece>();
        var time=DateTimeOffset.UtcNow;
        if(!RewardInventoryReady(time))return pieces;
        var cfg=SupplyFor(cid);
        var ids=SupplySlots();
        var sets=SupplyGearSets();
        if(ids==null || !Player.IsLoaded || Player.ContentId==0 || CurrentSharedCharacter() is not {} c ||
            c.Id!=cid || c.ContentId!=Player.ContentId.ToString())return pieces;
        // Only cleanup calls supply a run. Never extend the sale editor's
        // decision to the general preview or a manual delivery selection.
        var evidence=delivery!=null && delivery.Owner==Player.ContentId && delivery.Target.Id==cid &&
            Player.CurrentWorld.RowId==Player.HomeWorld.RowId && CanUseWorldPrice(delivery,cfg) ? delivery.BellPrices : null;
        var counts=ids.Values.CountBy(x=>x).ToDictionary(x=>x.Key,x=>x.Value);
        var rewards=VS.Loot.GetValueOrDefault(cid);
        var protection=GearProtections();
        var saved=config.OrganizerDresserSnapshots.GetValueOrDefault(Player.ContentId);
        long now=time.ToUnixTimeSeconds();
        if(rewards is {Count:>0} && VentureInventorySettled())RefreshReceipts(rewards,ids,now);
        var copies=VentureReceiptPolicy.VerifiedGroups(rewards,ids,counts,now);
        foreach(var (location,id) in ids)
        {
            // Single-reward checks still refresh every receipt and count all
            // copies above. Only skip building rows for unrelated items.
            if(id==0 || onlyItem!=0 && id!=onlyItem)continue;
            bool inSet=sets?.Contains(id)==true;
            if(inSet && protectedGear==null)continue;
            var (bag,index)=location;
            var stamp=rewards?.FirstOrDefault(x=>VentureReceiptPolicy.Matches(x,id,bag,index,now));
            var group=copies.GetValueOrDefault(id);
            if(DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(id) is not {} item ||
                item.EquipSlotCategory.RowId==0)continue;
            bool relic=RelicGearPolicy.Protected(id,item.Rarity,true);
            if(relic)protectedGear?.Add((id,bag,index));
            if(inSet)continue;
            var slot=InventoryManager.Instance()->GetInventoryContainer((InventoryType)bag)->GetInventorySlot(index);
            slot=RewardSlot(slot,bag,index);
            bool listedCategory=!item.IsUntradable && item.ItemSearchCategory.RowId!=0;
            bool high=slot!=null && (slot->Flags&InventoryItem.ItemFlags.HighQuality)!=0;
            bool hq=stamp==null && high;
            var traits=slot==null?default:new SupplyGearState(high,(uint)slot->SpiritbondOrCollectability,
                (uint)slot->GetStain(0),(uint)slot->GetStain(1),slot->GetMateriaCount()!=0,slot->GlamourId!=0,
                slot->IsSymbolic || slot->Quantity!=1 ||
                slot->Flags!=(high?InventoryItem.ItemFlags.HighQuality:InventoryItem.ItemFlags.None),slot->Condition<30000);
            string common=sets==null?"Gear sets unavailable":
                protection.DeliveryExclusion(id,OrganizeCategory(id),listing:!item.IsUntradable) is {} exclusion?exclusion:
                counts[id]!=1 && (stamp==null || group==null)?"Unverified duplicate copies":
                item.IsCollectable?"Collectible":
                slot==null || slot->ItemId!=id?"Inventory slot or item changed":"";
            bool postable=stamp==null && listedCategory && !relic && common=="" &&
                PlainPiece(slot,hq) && slot->Condition>=30000;
            string reason=common!=""?common:
                stamp==null && config.Seller.MinimumPrices.ContainsKey(id)?"Seller minimum price":
                !PlainPiece(slot)?traits.Block():"";
            var other=GearStorageDestination.Skip;
            bool source=VentureReceiptPolicy.EligibleSource(cfg,bag,stamp!=null);
            // Manual storage is independent of GC rarity, automatic first-copy
            // settings and price verification. Never choose between duplicate copies.
            bool selectable=manualStorage && common=="" && !config.Seller.MinimumPrices.ContainsKey(id) &&
                counts[id]==1 && group==null && (stamp==null || source) &&
                bag is (>=0 and <=3 or >=3200 and <=3500) && traits.CanStore(gearSkipDyed);
            if(reason=="" && !source)
                reason=stamp!=null?"Armoury rewards off":bag>3?"Manual Armoury delivery off":"Manual inventory delivery off";
            bool store=false,stored=false;
            bool protectAppearance=(reason=="" || postable) && cfg.KeepAppearances;
            if((selectable || protectAppearance) && GearStorageItemAllowed(id))
            {
                bool cabinet=armoireRows!.TryGetValue(id,out var row);
                var ui=UIState.Instance();
                bool? live=cabinet && ui!=null && ui->Cabinet.IsCabinetLoaded()?ui->Cabinet.IsItemInCabinet(row):null;
                var collection=VentureRewardPolicy.CollectionBlock(saved,id,cabinet,time,live);
                stored=manualStorage && collection=="";
                // Unknown collections are checked live at the dresser before storage.
                if(selectable && collection!="")
                    other=cabinet && !traits.Dyed?GearStorageDestination.Armoire:GearStorageDestination.Dresser;
                if(protectAppearance)
                {
                    if(group!=null && collection!="")
                        collection=group.Reserved==stamp?"Keep first copy · store after duplicates clear":"";
                    if(reason=="")reason=collection;
                    if(collection!="")postable=false;
                    store=stamp!=null && group==null && reason!="";
                }
            }
            // Keep storage independent. GC and Seller never get a relic candidate,
            // even if first-copy storage is off or this appearance is already saved.
            if(relic)reason="Protected · "+(RelicGearPolicy.Series(id)??"purple gear");
            bool deliveryRarity=SupplyPiece.SupportsDelivery(item.Rarity);
            // Sale checks also cover basic gear. Do not let a missing quote
            // obscure the fact that the officer cannot take it at any price.
            bool market=reason=="" && listedCategory && (deliveryRarity || stamp!=null);
            if(reason=="" && !deliveryRarity)reason="Rarity · no Expert Delivery";
            if(reason=="" && !item.IsUntradable && !listedCategory)reason="Missing market category · kept";
            if(reason=="" && market && !(stamp!=null && evidence!=null && evidence.TryGetValue(stamp,out var proof) &&
                ventureMarket.AllowsReference(proof,Player.ContentId,Player.HomeWorld.RowId,stamp,cfg,config.Seller,time)))
                reason=ventureMarket.Block(Player.HomeWorld.RowId,id,cfg.SaleLimit,time,verified:stamp!=null && !config.Seller.ExcludedItems.Contains(id));
            if(reason=="" && config.Seller.MinimumPrices.ContainsKey(id))reason="Seller minimum price";
            bool relink=stamp==null && !relic && common=="" && PlainPiece(slot) && slot->Condition>=30000;
            pieces.Add(new(id,bag,index,reason,stamp,listedCategory){Rarity=item.Rarity,PriceCandidate=market,StoreReward=store,OtherStorage=other,OtherHq=hq,OtherPostable=postable,
                GearState=traits,CollectionStored=stored,VerifiedLocations=group?.Locations,Relinkable=relink,RelinkCrafter=relink?slot->CrafterContentId:0});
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

    private static unsafe ExpertDeliveryScan.Gear? DeliveryGear(SupplyPiece p)
    {
        var inv=InventoryManager.Instance();
        if(inv==null || p.Slot<0)return null;
        var bag=inv->GetInventoryContainer((InventoryType)p.Bag);
        if(bag==null || !bag->IsLoaded || bag->Items==null || p.Slot>=bag->Size)return null;
        var slot=bag->GetInventorySlot(p.Slot);
        if(slot==null || slot->IsSymbolic || slot->Quantity!=1)return null;
        return new ExpertDeliveryScan.Gear(slot->ItemId,p.Bag,p.Slot,
            (slot->Flags&InventoryItem.ItemFlags.HighQuality)!=0,PlainPiece(slot));
    }

    // Only entries also offered by the current Expert Delivery list qualify.
    // A selected row is provisional. Match the reward dialog and the live bag slot again before delivery.
    private unsafe List<SupplyPiece>? SupplyList(VRun run,SupplyVisit visit,DateTimeOffset now)
    {
        var cid=run.Target.Id;
        var list=(AddonGrandCompanySupplyList*)SellerAddon("GrandCompanySupplyList");
        var agent=AgentGrandCompanySupply.Instance();
        if(list==null || GearSetFilter(list,out bool filtered)<0 || !filtered || agent==null || agent->ItemArray==null ||
           agent->NumItems is <0 or >600 || !ShopUInt(&list->AtkUnitBase,6,out uint count) || count>500)return null;
        var control=list->ExpertDeliveryList;
        if(control==null || !VentureInventorySettled())return null;
        var scan=visit.Scan;
        var page=scan.Inspect((int)count,control->ListLength,control->FirstVisibleItemIndex,
            control->VisibleRowCount,control->ScrollMaxIndex,now);
        if(page.Action==ExpertDeliveryScan.Step.Scroll){
            control->ScrollToItem((short)page.First);
            return null;
        }
        if(page.Action!=ExpertDeliveryScan.Step.Read)return null;
        var result=new List<SupplyPiece>();
        if(count==0)return result;
        var preview=SupplyPreview(cid,delivery:run);
        var eligible=preview.Where(p=>p.CanDeliver).ToDictionary(p=>(p.Id,p.Bag,p.Slot));
        foreach(var expected in visit.Approved??[]){
            var live=preview.FirstOrDefault(p=>expected.SameDrop(p));
            if(live==null)scan.Reasons[expected.Id]="Inventory slot, receipt or gear set changed";
            else if(!live.CanDeliver)scan.Reasons[expected.Id]=live.Block==""?"Protected":live.Block;
            else scan.Reasons.TryAdd(expected.Id,"No matching entry in the officer's list");
        }
        // Read visible labels once per page. Still require the exact localized
        // name and the matching native inventory entry before selecting a row.
        var labels=new List<(int Index,string[] Text)>();
        for(int row=page.First;row<page.End;row++){
            var renderer=control->GetItemRenderer(row);
            if(renderer!=null)labels.Add((row,TravelNodeText(&renderer->UldManager).ToArray()));
        }
        for(int i=11;i<agent->NumItems;i++)
        {
            ref var entry=ref agent->ItemArray[i];
            if(!eligible.TryGetValue((entry.ItemId,(int)entry.Inventory,(int)entry.Slot),out var p))continue;
            var officer=new ExpertDeliveryScan.Offer(entry.ItemId,(int)entry.ItemLocation,(int)entry.Inventory,
                (int)entry.Slot,entry.SealReward,entry.IsArmouryGearsetItem,entry.IsHighQuality);
            if(officer.Block(p,DeliveryGear(p)) is {} block){scan.Reasons[p.Id]=block;continue;}
            if(officer.HqHint && visit.QualityChecks.Add(p.Id))
                RecordTravelPrompt("Expert Delivery quality rechecked",new{p.Id,p.Bag,p.Slot,officerHq=true,inventoryHq=false});
            string name=ExchangeItemName(p.Id);
            if(name.Length==0){scan.Reasons[p.Id]="Missing localized item name";continue;}
            if(!scan.Reasons.TryGetValue(p.Id,out var previous) || previous!="Not enough room for seals")
                scan.Reasons[p.Id]="Officer entry found but the displayed name could not be verified";
            foreach(var row in labels){
                if(!VentureReceiptPolicy.DeliveryName(name,row.Text))continue;
                var offer=p with{Index=row.Index,Seals=entry.SealReward};
                if(VS.ObserveQuickOffer(cid,offer))ventureDirty=true;
                if(visit.Approved?.Any(x=>x.Approves(offer))!=true)
                    scan.Reasons[p.Id]="Selection or venture receipt changed";
                result.Add(offer);break;
            }
        }
        // The visible rows and confirmation name alone cannot distinguish
        // two identical drops. Only offer them when every copy is approved.
        foreach(var group in result.GroupBy(p=>p.Id).ToArray())
        {
            if(VentureReceiptPolicy.OfficerCopies(group.ToArray(),preview,visit.Approved))continue;
            scan.Reasons[group.Key]="Every matching copy must be verified, eligible and selected";
            result.RemoveAll(p=>p.Id==group.Key);
        }
        return result;
    }
}
