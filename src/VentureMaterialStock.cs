using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.UI.Info;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private ChestStack[] MaterialBags()
    {
        if(!Player.IsLoaded || Player.ContentId==0 || Player.CurrentWorld.RowId==0 ||
            Player.CurrentWorld.RowId!=Player.HomeWorld.RowId || Conditions[ConditionFlag.BetweenAreas] ||
            Conditions[ConditionFlag.BetweenAreas51] || Conditions[ConditionFlag.LoggingOut] || !FleetBagsLoaded())
            throw new InvalidOperationException("Wait for your inventory on your home world.");
        var slots=FrameBags();
        CheckWorkshopBags(slots);
        if(slots.Any(s=>s.Item!=0 && s.Quantity<=0))throw new InvalidOperationException("Wait for bag counts to settle.");
        return slots;
    }

    // The quartermaster delivers NQ. HQ copies count towards a stock target,
    // but cannot absorb a new NQ stack or verify a purchase receipt.
    private int MaterialBagCount(uint item)
    {
        if(item==0)return -1;
        try{return MaterialBags().Where(s=>s.Item==item && !s.Hq).Sum(s=>s.Quantity);}
        catch(InvalidOperationException){return -1;}
    }

    private int MaterialCapacity(uint item)
    {
        if(item==0)return 0;
        try
        {
            var bags=MaterialBags();
            int free=bags.Count(s=>s.Item==0),limit=OrganizerStackLimit(item);
            if(free<5 || limit<=0)return 0;
            long room=(long)(free-5)*limit;
            foreach(var s in bags.Where(s=>s.Item==item && !s.Hq))
                room+=Math.Max(0,Math.Min(limit,s.Limit)-s.Quantity);
            return (int)Math.Min(room,int.MaxValue);
        }
        catch(InvalidOperationException){return 0;}
    }

    // Read a private snapshot. Do not change the Organizer's selected owner,
    // refresh its UI caches or use quantities carried over from a prior login.
    private unsafe WorkshopBulkStock[] MaterialStorage()
    {
        var owner=Player.ContentId;
        if(CurrentSharedCharacter() is not {} actor || actor.ContentId!=owner.ToString())
            throw new InvalidOperationException("Wait for the current character to sync.");
        if(WorkshopInProgress || retrievalRun.Running || organizeRunning || chestRunning ||
            craftingWithdrawalPending || ActiveSynthesis() || SellerAddon("FreeCompanyChest")!=null)
            throw new InvalidOperationException("Finish crafting or moving items first.");

        var now=DateTimeOffset.UtcNow;
        var stock=new List<WorkshopBulkStock>();
        var roster=VSnapshot(actor.Id);
        var ids=ReadSellerRetainers().Select(r=>r.Id).ToArray();
        if(ids.Length==0 && roster!=null && roster.Seen>=now.AddDays(-7).ToUnixTimeSeconds() &&
            roster.Seen<=now.AddMinutes(5).ToUnixTimeSeconds())
            ids=roster.Rows.Select(r=>ulong.TryParse(r.Id,out var id)?id:0UL).ToArray();
        if(ids.Length==0 || ids.Any(id=>id<=1) || ids.Distinct().Count()!=ids.Length ||
            roster!=null && (roster.Hired>ids.Length || roster.Rows.Any(r=>!ids.Contains(ulong.TryParse(r.Id,out var id)?id:0UL))))
            throw new InvalidOperationException("Scan your retainers at a summoning bell.");
        var pages=DiscoveryReads().StorageFor(owner.ToString()).Where(e=>e.Storage!.Key.StartsWith("retainer:",StringComparison.Ordinal))
            .GroupBy(e=>e.Storage!.Key).ToDictionary(g=>g.Key,g=>g.MaxBy(e=>e.At)!);
        foreach(var id in ids)
        {
            var record=config.OrganizerInventories.Where(r=>r.Character==owner && r.Retainer==id)
                .OrderByDescending(r=>r.At).Select(r=>new {r.At,r.Slots}).FirstOrDefault();
            bool valid=record!=null && WeeklySparePlan.Fresh(record.At,now) &&
                StorageVisit.RecordedMatches(record.Slots,record.Slots.Count(s=>s.Container is >=10000 and <=10006 && s.Item>0)) &&
                !record.Slots.Any(s=>s.Container is >=10000 and <=10006 && s.Item>0 && s.Quantity<=0);
            // Use each page once. A newer partial scan must not fall back to
            // an older count, even if the earlier full inventory was valid.
            for(uint type=10000;type<=10006;type++)
            {
                if(pages.TryGetValue($"retainer:{id}:{type}",out var page) && (record==null || page.At>record.At))
                {
                    if(!WeeklySparePlan.Fresh(page.At,now) || page.Storage!.Stacks is not {} stacks ||
                        stacks.Any(s=>s.ItemId==0 || s.Quantity<=0))
                        throw new InvalidOperationException("Refresh retainer inventories at the bell.");
                    stock.AddRange(stacks.Select(s=>new WorkshopBulkStock(s.ItemId,s.Quantity,s.Hq,false)));
                }
                else if(valid && record!=null)
                    stock.AddRange(record.Slots.Where(s=>s.Container==type && s.Item>0)
                        .Select(s=>new WorkshopBulkStock(s.Item,s.Quantity,s.Hq,false)));
                else throw new InvalidOperationException("Refresh retainer inventories at the bell.");
            }
        }

        var missing=MaterialChestPages(actor,now,stock);
        if(missing.Length>0)throw new InvalidOperationException($"Refresh FC chest tab {missing[0]-19999}.");
        return stock.ToArray();
    }

    private unsafe uint[] MaterialChestPages(SharedCharacter actor,DateTimeOffset now,List<WorkshopBulkStock>? stock=null)
    {
        var owner=Player.ContentId;
        var company=FrameCompany();
        if(company==0 && actor.FcMember==false && actor.FcId is "" or "0")return [];
        if(company==0 || actor.FcMember==false || actor.FcId!=company.ToString())
            throw new InvalidOperationException("Open Free Company to verify your FC.");
        var saved=RecordedSparePages();
        var proxy=InfoProxyFreeCompany.Instance();
        int tabs=proxy!=null && proxy->Id==company && proxy->HomeWorldId==Player.HomeWorld.RowId
            ? WeeklySparePlan.ChestTabs((int)proxy->Rank) : 0;
        if(tabs==0)tabs=saved.Scope(actor.FcId,actor.World,null,now,config.FleetChestPages).Unlocked;
        return MaterialChestPolicy.Missing(tabs,now,page=>
        {
            var latest=saved.Latest($"fc:{company}:{page}");
            if(liveChestRecords.TryGetValue((owner,company,Player.CurrentWorld.RowId,page),out var live) && live.At>=latest.At)
                latest=live;
            if(stock!=null && latest.Stacks!=null)
                stock.AddRange(latest.Stacks.Select(s=>new WorkshopBulkStock(s.ItemId,s.Quantity,s.Hq,true)));
            return latest;
        });
    }

    private Dictionary<uint,int> VentureStockShortages(IReadOnlyDictionary<uint,int> targets)
    {
        if(!targets.Any(t=>t.Key!=0 && t.Value>0))return [];
        var bags=MaterialBags();
        var stock=MaterialStorage();
        var missing=new Dictionary<uint,int>();
        foreach(var (item,target) in targets)
        {
            if(item==0 || target<=0)continue;
            long held=bags.Where(s=>s.Item==item).Sum(s=>(long)s.Quantity)+stock.Where(s=>s.Item==item).Sum(s=>(long)s.Quantity);
            if(held<target)missing[item]=target-(int)held;
        }
        return missing;
    }

    private WorkshopPurchaseOrders WorkshopMaterialNeeds(int? selectedQuality=null)
    {
        var q=config.WorkshopQueues.FirstOrDefault(q=>q.Character==Player.ContentId);
        if(q==null || q.Items.Length==0 || q.Completed==q.Items.Sum(x=>x.Quantity))return new([],[]);
        MaterialBags();
        if(retrievalCatalog==null)throw new InvalidOperationException("Wait for the workshop recipes.");
        var cycle=workshopCycle?.Character==q.Character?workshopCycle:null;
        var world=Player.CurrentWorld.RowId;
        var company=FrameCompany();
        if(q.World!=0 && q.World!=world || q.Completed<0 || q.Completed>q.Items.Sum(x=>x.Quantity) ||
            q.Items.Any(x=>x.Quantity<=0) || company==0 ||
            cycle!=null && (!ReferenceEquals(cycle.Queue,q) || cycle.World!=world || cycle.Company!=company) ||
            q.BatchCheckpoint is {} saved && (!saved.Matches(q,q.Character,world,company) || saved.VerifyFrames))
            throw new InvalidOperationException("Check the active workshop queue on this character.");
        var phase=ReadWorkshopPhase();
        var window=WorkshopBatchPolicy.Window(q,WeeklyItem,phase);
        int count=WorkshopPurchaseOrders.Count(window.Remaining,q.SplitThroughGroup);
        var supplies=WorkshopLivePolicy.Supplies(window.Remaining,count,retrievalCatalog.Projects,phase);
        var stock=MaterialStorage();
        var high=new Dictionary<uint,int>();
        var bags=RetrievalBagTotals(high);
        int quality=cycle?.Quality??q.BatchCheckpoint?.Quality??selectedQuality??workshopWithdrawQuality;
        return WorkshopPurchaseOrders.Build(window.Remaining,supplies,quality,q.MaterialBufferPercent,
            bags,high,stock,RetrievalRecipes()) with{Projects=count};
    }
}
