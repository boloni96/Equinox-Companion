using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private static readonly Lazy<Dictionary<uint,ushort>> fleetPartItems=new(()=>{
        var ids=new Dictionary<uint,ushort>();
        for(ushort id=1;id<=40;id++){
            var item=WeeklyItem(id);
            if(item>0)ids[item]=id;
        }
        return ids;
    });
    private unsafe int FleetUnlockedTabs(FleetRun run,SharedCharacter member,DateTimeOffset now,
        WeeklySparePlan.Pages? saved=null)
    {
        if(!Player.IsLoaded || Player.ContentId!=run.Owner || Player.CurrentWorld.RowId!=Player.HomeWorld.RowId ||
            member.FcId!=run.Fc || member.FcMember==false || !ulong.TryParse(run.Fc,out var company) || company==0)return 0;
        var proxy=InfoProxyFreeCompany.Instance();
        var membership=InfoProxyFreeCompanyMember.Instance();
        if(proxy!=null && membership!=null && proxy->Id==company && membership->FreeCompanyId==company &&
            proxy->HomeWorldId==Player.HomeWorld.RowId){
            int tabs=WeeklySparePlan.ChestTabs((int)proxy->Rank);
            if(tabs>0)return tabs;
        }
        return (saved??RecordedSparePages()).Scope(run.Fc,member.World,null,now,config.FleetChestPages).Unlocked;
    }

    private unsafe int FleetScanTabs(FleetRun run,DateTimeOffset now)
    {
        int tabs=CurrentSharedCharacter() is {} actor?FleetUnlockedTabs(run,actor,now):0;
        int visible=0;
        for(int i=0;i<5;i++)if(ChestPageButton(20000u+(uint)i)!=null)visible|=1<<i;
        return SubmarinePartVisits.ScanTabs(tabs,visible);
    }

    private SubmarinePartVisits.Survey? KnownUpgradeParts(FleetRun run,DateTimeOffset now)
    {
        if(!Player.IsLoaded || Player.ContentId!=run.Owner || Player.CurrentWorld.RowId!=Player.HomeWorld.RowId ||
           CurrentSharedCharacter() is not {} member || member.FcId!=run.Fc || member.FcMember==false)return null;
        var access=DisplayFleetAccess(member);
        if(access.ChestMask is not (>=0 and <=31) || !SubmarinePartVisits.Fresh(access.ChestAt,now))return null;
        var saved=RecordedSparePages();
        int tabs=FleetUnlockedTabs(run,member,now,saved);
        if((access.ChestMask.Value & ((1<<(tabs>0?tabs:5))-1))==0)
            return new SubmarinePartVisits.Survey(0,new int[41],now){DiveCredits=0};
        return SubmarinePartVisits.Read(run.Fc,access,now,config.FleetChestPages,saved,fleetPartItems.Value,tabs);
    }

    // A part move can finish after a tab switch, or time out. Until either
    // tab is seen again its older snapshot cannot rule out a visit.
    private void InvalidatePartMove(ChestMove move,DateTimeOffset now)
    {
        if(move.Source.Item!=SubmarineKits.Credit && !fleetPartItems.Value.ContainsKey(move.Source.Item))return;
        foreach(var page in new[]{move.Source.Container,move.Destination.Container}){
            if(page is <20000 or >20004)continue;
            string key=$"fc:{chestCompany}:{page}";
            var prior=config.FleetChestPages.GetValueOrDefault(key)??new FleetChestPage(default,0,0);
            config.FleetChestPages[key]=prior with{PartsPending=now};
        }
        SaveConfiguration();
    }

    private readonly ChestSnapshotGate liveChestGate=new();
    private DateTimeOffset liveChestNext,workshopChestRefreshDue;
    private readonly Dictionary<(ulong Character,ulong Company,uint World,uint Page),(DateTimeOffset At,StorageStack[] Stacks)> liveChestRecords=[];
    private (ulong Character,ulong Company,uint World,uint Page)? liveChestIdentity;
    private ChestStack[]? liveChestLastSlots;
    private (ulong Character, ulong Company, int Mask) lastFleetChestAccess;
    private DateTimeOffset nextChestRightsReport;
    // A chest opened on gil can already have valid permissions even though
    // there is no item page to read. Never infer access from cached inventory.
    private unsafe bool ReadyCompanyChestControls(out ulong company,out AtkUnitBase* addon,out InventoryManager* manager)
    {
        company=0;
        addon=SellerAddon("FreeCompanyChest");var agent=AgentFreeCompanyChest.Instance();
        var proxy=InfoProxyFreeCompany.Instance();var membership=InfoProxyFreeCompanyMember.Instance();
        manager=InventoryManager.Instance();
        if(!Player.IsLoaded||Player.ContentId==0||Player.CurrentWorld.RowId!=Player.HomeWorld.RowId||addon==null||!addon->IsReady||
            agent==null||!agent->IsAgentActive()||proxy==null||proxy->Id==0||membership==null||membership->FreeCompanyId!=proxy->Id||manager==null)return false;
        // Identity comes from the character's FC ID, not a separately loaded member roster.
        if(*((byte*)addon+0x4EC)!=0||*((byte*)addon+0x4F4)!=0)return false;
        foreach(var operation in manager->PendingOperations)if(!operation.IsEmpty)return false;
        company=proxy->Id;
        return true;
    }
    private unsafe bool TryReadReadyCompanyChest(out ulong company,out uint page,out ChestStack[] slots)
    {
        company=0;page=0;slots=[];
        if(!ReadyCompanyChestControls(out var owner,out var addon,out var manager))return false;
        var kind=*((byte*)addon+0x4D8);var index=*((byte*)addon+0x4D9);
        if(kind==1)page=22001;else if(kind==0&&index<5)page=20000u+index;else return false;
        var tab=ChestPageButton(page);if(tab==null||!tab->IsEnabled||!tab->IsSelected)return false;
        var container=manager->GetInventoryContainer((InventoryType)page);
        if(container==null||!container->IsLoaded||container->Items==null||container->Size is <=0 or >200)return false;
        if(page!=22001 && (container->Size!=50 || ChestAccess(page)<=0))return false;
        company=owner;slots=ReadChestContainer(page);
        return page==22001 || !slots.Any(s=>s.Item!=0 && s.Quantity<=0);
    }
    private void UpdateLiveCompanyChest(DateTimeOffset now)
    {
        if(now<liveChestNext)return;liveChestNext=now.AddMilliseconds(250);
        try{
            if(!TryReadReadyCompanyChest(out var company,out var page,out var slots)){liveChestGate.Reset();liveChestIdentity=null;return;}
            if(!liveChestGate.Observe(Player.ContentId,company,Player.CurrentWorld.RowId,page,slots,now))return;
            RememberCompanyPage(now,company,page,slots);
        }catch(Exception ex){liveChestGate.Reset();Log.Warning(ex,"Company chest observation failed");}
    }

    // TickChest has its own 750 ms settling check. Capture a tab before it
    // advances even if the passive observer sampled it a frame later.
    private void RememberTransferPage(uint expected,ChestStack[] settled,DateTimeOffset now)
    {
        if(expected is <20000 or >20004)return;
        try{
            if(TryReadReadyCompanyChest(out var company,out var page,out var slots) &&
               company==chestCompany && page==expected && slots.AsSpan().SequenceEqual(settled))
                RememberCompanyPage(now,company,page,slots);
        }catch(Exception ex){Log.Warning(ex,"Could not record settled FC chest tab");}
    }

    private unsafe void RememberCompanyPage(DateTimeOffset now,ulong company,uint page,ChestStack[] slots)
    {
            var identity=(Player.ContentId,company,Player.CurrentWorld.RowId,page);
            int mask = 0;
            for (int i = 0; i < 5; i++)
                if (ChestAccess((uint)(20000 + i)) == 3) mask |= 1 << i;
            var accessKey = (Player.ContentId, company, mask);
            bool reportAccess=page is >=20000 and <=20004 && ChestAccess(page)>0 &&
                (lastFleetChestAccess!=accessKey || now>=nextChestRightsReport);
            if (reportAccess)
            {
                if(CurrentSharedCharacter() is {} member && member.FcId == company.ToString()){
                    int visible=0;
                    for(int i=0;i<5;i++)if(ChestPageButton(20000u+(uint)i)!=null)visible|=1<<i;
                    RecordFleetAccess(member.FcId,chestMask:mask,chestAt:now,visible:visible);
                }
                lastFleetChestAccess = accessKey;
                nextChestRightsReport=now.AddMinutes(5);
            }
            bool unchanged=liveChestIdentity==identity&&liveChestLastSlots!=null&&liveChestLastSlots.AsSpan().SequenceEqual(slots);
            bool persist=liveChestGate.BeginRecord(config.SyncCollections,unchanged,reportAccess,now);
            if(!reportAccess && unchanged && !persist)return;
            liveChestIdentity=identity;liveChestLastSlots=slots;
            var stacks=slots.Where(s=>s.Item>0&&s.Quantity>0).GroupBy(s=>(s.Item,s.Hq))
                .Select(g=>{
                    bool part=fleetPartItems.Value.ContainsKey(g.Key.Item);
                    bool? bound=part && g.All(s=>s.CanDeposit==g.First().CanDeposit)?!g.First().CanDeposit:null;
                    return new StorageStack(g.Key.Item,g.Sum(s=>s.Quantity),g.Key.Hq,SearchItemName(g.Key.Item),
                        g.Select(s=>part?new StoragePosition(s.Slot+1,s.Quantity,!s.CanDeposit,s.CanDeposit):
                            new StoragePosition(s.Slot+1,s.Quantity)).ToArray(),bound,!bound);
                }).ToArray();
            // Keep empty snapshots too: zero replaces the previous page, never merges with it.
            liveChestRecords[identity]=(now,stacks);
            if (page is >= 20000 and <= 20004)
            {
                var key = $"fc:{company}:{page}";
                kitChestPages?.Observe(key,now,[],stacks);
                kitRefresh=default;
                var reading = FleetChestPage.From(now, stacks) with{
                    Parts=SubmarinePartVisits.Parts(stacks,fleetPartItems.Value),
                    BoundParts=slots.Where(s=>!s.CanDeposit && fleetPartItems.Value.ContainsKey(s.Item) &&
                        SubmarinePartCopies.Single(s)).Select(s=>s.Item).Order().ToArray()};
                if (!config.FleetChestPages.TryGetValue(key, out var old) || old.Tanks != reading.Tanks ||
                    old.Kits != reading.Kits || old.DiveCredits!=reading.DiveCredits || old.PartsPending!=null || old.Parts==null || reading.Parts==null ||
                    !old.Parts.SequenceEqual(reading.Parts) || old.BoundParts==null ||
                    !old.BoundParts.SequenceEqual(reading.BoundParts) || now - old.At >= TimeSpan.FromMinutes(5))
                {
                    config.FleetChestPages[key] = reading;
                    voyageBudgetText.Clear();
                    SaveConfiguration();
                }
            }
            if(persist){
                var actor=ReadActor();
                if(SyncValidation.ActorReady(actor)){
                    var details=new StorageDetails($"fc:{company}:{page}",$"Available in FC Chest · {(page==22001?"Crystals":"Inventory "+(page-19999))}",stacks.Select(s=>s.ItemId).Distinct().Order().ToArray(),stacks,page is >=20000 and <=20004 && ChestAccess(page)>0 ? mask : null);
                    var prior=DiscoveryReads().Last("storage.observed",actor.ContentId,storage:details.Key);
                    bool force=liveChestGate.ForceRecord(details.Key,prior?.At,reportAccess,now);
                    KeepDiscovery(new(Guid.NewGuid().ToString("N"),"storage.observed",now,actor,null,Storage:details),force:force);
                }
            }
            if(workshopPreparation!=null||workshopView==2&&retrieverWindow.IsOpen)workshopChestRefreshDue=now.AddMilliseconds(500);
    }
}
