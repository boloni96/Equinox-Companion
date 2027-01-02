using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Info;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Framework thread, on demand. Take one immutable view before comparing plans.
    private WorkshopCapacitySnapshot ReadWorkshopCapacity()
    {
        if(!Player.IsLoaded || Player.ContentId==0 || !FleetBagsLoaded() || StorageOperationsPending())
            throw new InvalidOperationException("Wait for all four bags and any inventory transfers to finish.");
        var owner=Player.ContentId;
        var now=DateTimeOffset.UtcNow;
        var warnings=new List<string>();
        var crystals=ReadChestContainer(2001);
        if(crystals.Length!=18 || crystals.Any(s=>s.Quantity is <0 or >9999))
            throw new InvalidOperationException("Wait for the crystal inventory to load.");
        var bags=WorkshopReturnBags().Concat(crystals).ToArray();
        var limits=new Dictionary<uint,int>();
        int Limit(uint item)
        {
            if(!limits.TryGetValue(item,out int limit))
                limits[item]=limit=CrystalStorage.IsItem(item)?9999:OrganizerStackLimit(item);
            return limit;
        }
        var retainers=WorkshopCapacityRetainers(owner,now,Limit,warnings);
        var chest=WorkshopCapacityChest(owner,now,Limit,warnings);
        return new(bags,retainers.Slots,chest.Slots,retainers.Known,retainers.Total,
            chest.Known,chest.Total,warnings.ToArray());
    }

    // A saved item total cannot identify how many slots it occupies. Only expand
    // complete pages, retaining each stack's quality and one-based saved position.
    private static ChestStack[]? WorkshopCapacityPage(uint type,StorageStack[]? stacks,Func<uint,int> limit)
    {
        if(stacks==null)return null;
        bool crystal=CrystalStorage.IsContainer(type);
        int size=crystal?18:type>=20000?50:25;
        var slots=Enumerable.Range(0,size).Select(i=>CrystalStorage.Normalize(new(type,i,0,0,false,0))).ToArray();
        foreach(var stack in stacks){
            if(stack.ItemId==0 || stack.Quantity<=0 || CrystalStorage.IsItem(stack.ItemId)!=crystal ||
                stack.Positions is not {Length:>0} positions || positions.Sum(p=>(long)p.Quantity)!=stack.Quantity)
                return null;
            int max=limit(stack.ItemId);
            foreach(var position in positions){
                int i=position.Slot-1;
                if(i<0 || i>=size || slots[i].Quantity!=0 || position.Quantity<=0 || position.Quantity>max ||
                    crystal && (stack.Hq || stack.ItemId!=slots[i].Item))return null;
                slots[i]=new(type,i,stack.ItemId,position.Quantity,stack.Hq,max,
                    (position.Bound??stack.Bound)!=true && (position.Tradable??stack.Tradable)!=false);
            }
        }
        return slots;
    }

    private unsafe (ChestStack[] Slots,int Known,int Total) WorkshopCapacityRetainers(
        ulong owner,DateTimeOffset now,Func<uint,int> limit,List<string> warnings,
        Dictionary<ulong,ChestStack[]>? byRetainer=null)
    {
        var recorded=config.OrganizerInventories.Where(r=>r.Character==owner && r.Retainer>1)
            .GroupBy(r=>r.Retainer).ToDictionary(g=>g.Key,g=>g.MaxBy(r=>r.At)!);
        var pages=DiscoveryReads().StorageFor(owner.ToString())
            .Where(e=>e.Storage!.Key.StartsWith("retainer:",StringComparison.Ordinal)).ToDictionary(e=>e.Storage!.Key);
        var counts=new Dictionary<ulong,int>();
        var manager=RetainerManager.Instance();
        int expected=0;
        if(manager!=null && manager->IsReady){
            expected=Math.Min(10,(int)manager->GetRetainerCount());
            for(uint i=0;i<expected;i++){
                var retainer=manager->GetRetainerBySortedIndex(i);
                if(retainer!=null && retainer->RetainerId>1 && retainer->Available)
                    counts[retainer->RetainerId]=retainer->ItemCount;
            }
            if(expected==0){
                warnings.Add("No active retainers found. Verify availability at the bell.");
                return ([],0,0);
            }
        }
        var ids=counts.Keys.ToHashSet();
        if(expected==0){
            ids.UnionWith(recorded.Keys);
            if(retrievalKnownRetainers.TryGetValue(owner,out var names))ids.UnionWith(names.Keys.Where(id=>id>1));
            ids.UnionWith(marketLedger.Retainers.Where(r=>r.CharacterId==owner && r.Id>1).Select(r=>r.Id));
            foreach(var key in pages.Keys){
                var parts=key.Split(':');
                if(parts.Length==3 && ulong.TryParse(parts[1],out var id) && id>1)ids.Add(id);
            }
            warnings.Add(ids.Count==0?"No retainer records. Open each retainer inventory at the bell.":
                "Using a saved retainer list. Visit the bell to verify current access and slot counts.");
        }
        var slots=new List<ChestStack>();
        int known=0;
        var types=Enumerable.Range(10000,7).Append(12001).Select(i=>(uint)i).ToArray();
        foreach(var id in ids){
            var record=recorded.GetValueOrDefault(id);
            var inventory=new List<ChestStack>(193);
            foreach(uint type in types){
                var page=pages.GetValueOrDefault($"retainer:{id}:{type}");
                if(page!=null && (record==null || page.At>record.At)){
                    if(!WeeklySparePlan.Fresh(page.At,now) || page.Storage is not {Stacks:not null} storage ||
                        !DeliveryBagIndex.CompleteStacks(storage.Items,storage.Stacks) ||
                        WorkshopCapacityPage(type,storage.Stacks,limit) is not {} saved)break;
                    inventory.AddRange(saved);
                }else{
                    if(record==null || !WeeklySparePlan.Fresh(record.At,now))break;
                    inventory.AddRange(record.Slots.Where(s=>s.Container==type));
                }
            }
            var all=inventory.ToArray();
            int used=all.Count(s=>s.Container!=12001 && s.Item!=0);
            if(!StorageVisit.RecordedMatches(all,counts.GetValueOrDefault(id,used)) ||
                all.Any(s=>s.Container==12001
                    ?s.Slot is <0 or >=18 || s.Item!=(uint)(s.Slot+2) || s.Hq || s.Quantity>9999
                    :s.Item>0 && (CrystalStorage.IsItem(s.Item) || s.Quantity<=0 || s.Quantity>limit(s.Item))))continue;
            var usable=all.Select(s=>s with{Limit=s.Item==0?0:limit(s.Item),CanDeposit=true}).ToArray();
            byRetainer?.Add(id,usable);
            slots.AddRange(usable);
            known++;
        }
        int total=Math.Max(expected,ids.Count);
        if(known<total)warnings.Add($"{total-known} retainer inventories unavailable, incomplete, changed or over 7 days old. Refresh at the bell.");
        if(config.UseRetainerAssignments.Contains(owner))warnings.Add("Retainer assignments may restrict which stacks can use this space.");
        return (slots.ToArray(),known,total);
    }

    private unsafe (ChestStack[] Slots,int Known,int Total) WorkshopCapacityChest(
        ulong owner,DateTimeOffset now,Func<uint,int> limit,List<string> warnings)
    {
        var fc=FrameCompany();
        if(fc==0 || Player.CurrentWorld.RowId!=Player.HomeWorld.RowId){
            warnings.Add("FC storage unavailable. Check on the crafter’s home world.");
            return ([],0,0);
        }
        var pages=RecordedSparePages();
        int mask=0,unlocked=0;
        bool crystalAccess=false;
        uint selected=0;
        ChestStack[]? current=null;
        if(SellerAddon("FreeCompanyChest")!=null){
            if(!ReadyCompanyChestControls(out var company,out _,out _) || company!=fc){
                warnings.Add("The FC chest is still loading. Refresh once the selected tab settles.");
                return ([],0,0);
            }
            for(int i=0;i<5;i++){
                uint tab=(uint)(20000+i);
                var button=ChestPageButton(tab);
                if(button==null)continue;
                unlocked++;
                if(button->IsEnabled && ChestAccess(tab)==3)mask|=1<<i;
            }
            crystalAccess=ChestAccess(22001)==3 && ChestPageButton(22001)!=null;
            if(TryReadReadyCompanyChest(out var live,out selected,out var sample) && live==fc &&
                liveChestIdentity==(owner,fc,Player.CurrentWorld.RowId,selected) &&
                liveChestLastSlots!=null && sample.AsSpan().SequenceEqual(liveChestLastSlots))
                current=sample;
        }else{
            var actor=CurrentSharedCharacter();
            var rights=actor!=null && actor.ContentId==owner.ToString() && actor.FcId==fc.ToString() && actor.FcMember!=false
                ?DisplayFleetAccess(actor):null;
            if(rights?.ChestMask is not (>=0 and <=31) || !WeeklySparePlan.Fresh(rights.ChestAt,now)){
                warnings.Add("FC permissions missing or over 7 days old. Open the chest to verify access.");
                return ([],0,0);
            }
            mask=rights.ChestMask.Value;
            if(WeeklySparePlan.Fresh(rights.SurveyedAt,now))mask&=~rights.Unavailable;
            var proxy=InfoProxyFreeCompany.Instance();
            if(proxy!=null && proxy->Id==fc && proxy->HomeWorldId==Player.HomeWorld.RowId)
                unlocked=WeeklySparePlan.ChestTabs((int)proxy->Rank);
            if(unlocked==0)unlocked=pages.Scope(fc.ToString(),actor!.World,mask,now,config.FleetChestPages).Unlocked;
            if(unlocked>0)mask&=(1<<unlocked)-1;
            else warnings.Add("FC rank unverified. Confirm unlocked tabs at the chest.");
        }
        var slots=new List<ChestStack>();
        int known=0,total=0;
        foreach(uint type in WorkshopPartPlan.StorageTabs(config.WorkshopChestTab,
            t=>(mask&(1<<(int)(t-20000)))!=0?3:0).Concat(crystalAccess?new uint[]{22001}:Array.Empty<uint>())){
            bool crystals=type==22001;
            if(!crystals)total++;
            ChestStack[]? tab;
            if(type==selected)tab=current;
            else{
                var key=$"fc:{fc}:{type}";
                var (at,stacks)=pages.Latest(key);
                var local=config.FleetChestPages.GetValueOrDefault(key);
                if(!WeeklySparePlan.Fresh(at,now) || local?.At>at || local?.PartsPending>=at)continue;
                tab=WorkshopCapacityPage(type,stacks,limit);
            }
            if(tab==null || tab.Length!=(crystals?18:50))continue;
            slots.AddRange(tab);
            if(!crystals)known++;
        }
        if(total==0)warnings.Add("No FC item tab with full access verified.");
        else if(total<unlocked)warnings.Add($"Only {total} of {unlocked} unlocked FC tabs have full access.");
        if(known<total)warnings.Add($"{total-known} FC tabs missing, incomplete, unsettled or over 7 days old. Open those tabs to refresh.");
        return (slots.ToArray(),known,total);
    }
}
