using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Dalamud.Game.ClientState.Conditions;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private const int VentureFreeTarget=15;
    private readonly Dictionary<uint,int> ventureKeep=[];
    private bool VenturePacking=>ventureRun is {OwnStorage:true,Stage:VStage.Pack};
    private void ReadVentureReserves(IEnumerable<ChestStack> bags)
    {
        ventureKeep.Clear();
        var presets=config.RetrievalPresets.Select(p=>p.Entrust).Where(e=>e!=null).ToArray();
        foreach(var id in bags.Where(s=>s.Item!=0).Select(s=>s.Item).Distinct())
        {
            int keep=Math.Max(config.StorageKeepInBags,0);
            uint category=OrganizeCategory(id);
            foreach(var preset in presets)
            {
                if(preset!.Protected.Contains(id)){keep=int.MaxValue;break;}
                keep=Math.Max(keep,Math.Max(preset.Keep.GetValueOrDefault(id),preset.CategoryKeep.GetValueOrDefault(category)));
            }
            keep=Math.Max(keep,retrievalPlan.FirstOrDefault(x=>x.ItemId==id)?.Quantity??0);
            keep=Math.Max(keep,gardenSupplyItems.FirstOrDefault(x=>x.ItemId==id)?.Quantity??0);
            if(retrievalEntrust is {} selection)
            {
                if(selection.Protected.Contains(id))keep=int.MaxValue;
                keep=Math.Max(keep,Math.Max(selection.Keep.GetValueOrDefault(id),selection.CategoryKeep.GetValueOrDefault(category)));
            }
            ventureKeep[id]=keep;
        }
    }
    private bool VentureStack(ChestStack stack)
    {
        if(stack.Container>3 || stack.Item==0 || stack.Item==21072 || stack.Quantity<=0 || stack.Limit<=1 ||
           config.DuplicateDepositExclusions.Contains(stack.Item) || OrganizerGearProtected(stack.Item))return false;
        var item=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(stack.Item);
        return item.HasValue && item.Value.StackSize>1 && item.Value.EquipSlotCategory.RowId==0 && !item.Value.IsCollectable;
    }
    private ChestMove? VentureDuplicate(ChestStack[] bags,ChestStack[] store,bool merging)
    {
        if(bags.Count(s=>s.Item==0)>=VentureFreeTarget)return null;
        foreach(var source in bags.Where(VentureStack).OrderBy(x=>x.Quantity))
        {
            var total=bags.Where(s=>s.Item==source.Item && s.Hq==source.Hq).Sum(s=>s.Quantity);
            int keep=ventureKeep.GetValueOrDefault(source.Item,int.MaxValue);
            if(keep==int.MaxValue)continue;
            foreach(var target in store.Where(s=>s.Item==source.Item && s.Hq==source.Hq && s.Quantity>0 &&
                (s.Container!=source.Container || s.Slot!=source.Slot)).OrderByDescending(s=>s.Quantity))
            {
                if(VenturePolicy.CanPack(source.Limit,false,false,total,source.Quantity,merging?0:keep,target.Limit-target.Quantity))
                    return new(source,target,source.Quantity);
            }
        }
        return null;
    }
    private void BeginVenturePacking(VRun run,DateTimeOffset now)
    {
        run.SpaceTried=true;
        run.Merge=null;
        ventureStatus="Making room for rewards · combining stacks";
        run.Go(VStage.Merge,now,60);
    }
    private void EndVenturePacking(VRun run,DateTimeOffset now)
    {
        ReleaseVentureWork(run);
        VentureNote(run.Target.Name,$"Packing finished · {VentureSpace()} free slots");
        run.Go(VStage.Locate,now,120);
    }
    private unsafe void TickVenturePacking(VRun run,DateTimeOffset now)
    {
        if(run.Stage==VStage.Entrust)
        {
            if(organizeRunning){ventureStatus=organizeStatus;return;}
            run.OwnStorage=false;
            if(organizeStatus.StartsWith("Stopped",StringComparison.Ordinal)){StopVentures(organizeStatus,true);return;}
            run.Go(VStage.List,now);return;
        }
        if(run.Stage==VStage.Pack)
        {
            if(localStorageRunning){ventureStatus=chestStatus;return;}
            if(chestStatus.StartsWith("Stopped",StringComparison.Ordinal)){StopVentures(chestStatus,true);return;}
            EndVenturePacking(run,now);return;
        }
        if(Conditions[ConditionFlag.OccupiedSummoningBell]||WorkflowTravelActive()||chestRunning||organizeRunning||
           retrievalRun.Running||TraderRunning||sellerRun.Running||VisibleFollowAddon("ContextMenu")||VisibleFollowAddon("InputNumeric"))return;
        if(run.Stage==VStage.Saddle)
        {
            if(!VisibleFollowAddon("InventoryBuddy")&&!VisibleFollowAddon("InventoryBuddy2"))return;
            if(now-run.Started<TimeSpan.FromSeconds(2))return;
            var loaded=new uint[]{4000,4001}.All(id=>InventoryManager.Instance()->GetInventoryContainer((InventoryType)id)!=null &&
                InventoryManager.Instance()->GetInventoryContainer((InventoryType)id)->IsLoaded);
            if(!loaded)return;
            StartSaddlebagDuplicates();
            run.OwnStorage=true;
            run.Go(VStage.Pack,now,120);return;
        }
        if(WorkflowWait(now)!=null)return;
        var bags=OrganizerInventory(false,false);
        if(bags.Length!=140)return;
        if(run.Merge is {} move)
        {
            var from=bags.Single(x=>x.Container==move.Source.Container && x.Slot==move.Source.Slot);
            var to=bags.Single(x=>x.Container==move.Destination.Container && x.Slot==move.Destination.Slot);
            if(from.Item!=0 || to.Item!=move.Source.Item || to.Hq!=move.Source.Hq || to.Quantity!=move.Destination.Quantity+move.Quantity)return;
            run.Merge=null;
        }
        if(VentureSpace()>=VentureFreeTarget){EndVenturePacking(run,now);return;}
        RefreshGearSetProtection();ReadVentureReserves(bags);
        if(VentureDuplicate(bags,bags,true) is {} merge)
        {
            run.Merge=merge;
            InventoryManager.Instance()->MoveItemSlot((InventoryType)merge.Source.Container,(ushort)merge.Source.Slot,
                (InventoryType)merge.Destination.Container,(ushort)merge.Destination.Slot);
            return;
        }
        if(VentureSpace()>=VentureFreeTarget || !bags.Any(VentureStack)){EndVenturePacking(run,now);return;}
        if(!VisibleFollowAddon("InventoryBuddy") && !VisibleFollowAddon("InventoryBuddy2"))
        {
            var module=AgentModule.Instance();
            if(module==null)return;
            var agent=module->GetAgentByInternalId(AgentId.InventoryBuddy);
            if(agent==null){EndVenturePacking(run,now);return;}
            agent->Show();
            run.OpenedSaddle=true;
        }
        ventureStatus="Looking for existing Saddlebag stacks";
        run.Go(VStage.Saddle,now,10);
    }
    private unsafe bool TryVentureEntrust(VRun run,DateTimeOffset now)
    {
        run.EntrustTried=true;
        if(!config.EnableRetriever || !config.UseRetainerAssignments.Contains(Player.ContentId) ||
           !config.RetainerAssignments.TryGetValue(Player.ContentId,out var assignments) || assignments.Count==0)return false;
        var bags=OrganizerInventory(false,false);
        RefreshGearSetProtection();ReadVentureReserves(bags);
        var eligible=bags.Where(VentureStack).GroupBy(s=>s.Item)
            .Where(g=>g.All(x=>x.Hq==g.First().Hq) && g.Sum(x=>x.Quantity)-g.Min(x=>x.Quantity)>=ventureKeep.GetValueOrDefault(g.Key,int.MaxValue))
            .ToDictionary(g=>g.Key,g=>g.ToArray());
        var slots=ReadSellerRetainers().ToDictionary(x=>x.Id,x=>Array.Empty<ChestStack>());
        slots[StorageRouting.Bags]=bags;
        var rules=StorageAssignments.Apply([new(StorageRouting.Bags,StorageAutoRouting.AllRetainers,[],eligible.Keys.ToArray())],
            assignments.ToArray(),slots,OrganizeCategory,config.RetrievalPresets);
        var candidates=rules.SelectMany(r=>(r.Destinations??[]).Select(owner=>(owner,id:r.Items[0])))
            .Where(x=>eligible.ContainsKey(x.id)).GroupBy(x=>x.owner)
            .OrderByDescending(g=>g.Sum(x=>eligible[x.id].Length)).FirstOrDefault();
        if(candidates==null)return false;
        // Visit just one assigned retainer. Keep all other items in bags.
        int needed=VentureFreeTarget-VentureSpace();
        var amounts=new Dictionary<uint,int>();
        foreach(var row in candidates.OrderByDescending(x=>eligible[x.id].Length))
        {
            amounts[row.id]=eligible[row.id].Sum(s=>s.Quantity)-ventureKeep[row.id];
            needed-=eligible[row.id].Length-(ventureKeep[row.id]>0?1:0);
            if(needed<=0)break;
        }
        ReleaseVentureWork(run);
        StartStorageRouting([new(StorageRouting.Bags,candidates.Key,[],amounts.Keys.ToArray(),Amounts:amounts)],true,temporarySelection:true);
        if(!organizeRunning)return false;
        run.OwnStorage=true;
        run.Go(VStage.Entrust,now,180);return true;
    }
}
