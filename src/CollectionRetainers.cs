using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private enum CollectionBellStep { Locate, Home, Estate, Market, Walk, Open, Select, Inventory, Transfer, Verify, Close, Leave }

    private sealed class CollectionBellVisit(ulong owner,uint home,bool entrust,DateTimeOffset now)
    {
        internal readonly ulong Owner=owner;
        internal readonly uint Home=home;
        internal readonly bool Entrust=entrust;
        internal CollectionBellStep Step;
        internal DateTimeOffset Started=now,Next,Deadline=now.AddMinutes(2),Submitted;
        internal string Status="Checking summoning bell access";
        internal int Location,Waypoint,Index,Confirmed;
        internal bool Walking,Full,SkippedEmpty,SkippedPublicBell;
        internal object? Travel;
        internal uint Territory;
        internal ulong Bell;
        internal Vector3[] Approach=[];
        internal VentureBellResult Notice;
        internal RetrieverPort? Port;
        internal ulong[] Retainers=[];
        internal CollectionEntrustRoute? Deposits;
        internal ulong NextRetainer;
        internal ulong Active=>Retainers[Index];
        internal ChestMove? Pending;
        internal void Go(CollectionBellStep step,DateTimeOffset at,string status,int seconds=60)
        {
            Step=step;
            Started=at;
            Deadline=at.AddSeconds(seconds);
            Status=status;
        }
    }

    private CollectionBellVisit? collectionBell;

    private sealed unsafe partial class RetrieverPort
    {
        // Use the ordinary live snapshot gate when closing a changed inventory.
        internal void CollectionChanged()=>captureAfterTransfer=true;
    }

    private unsafe void StopCollectionRetainers()
    {
        if(collectionBell is not {} visit)return;
        collectionBell=null;
        const string reason="Retainer collection stopped";
        if(visit.Walking)StopIndependentWalk(reason);
        if(visit.Travel!=null)
        {
            if(ReferenceEquals(visit.Travel,nativeWorldTrip))StopNativeWorldTravel(reason);
            if(ReferenceEquals(visit.Travel,estateTrip))StopEstateTravel(reason);
            if(ReferenceEquals(visit.Travel,nativeAethernetTrip))StopNativeAethernet(reason);
        }
        visit.Port?.Release();
        if(visit.Bell==0 || !Player.IsLoaded || visit.Owner!=Player.ContentId || visit.Territory!=Client.TerritoryType ||
           visit.Pending!=null || StorageOperationsPending())return;
        if(VisibleFollowAddon("RetainerList"))CloseSellerAddon("RetainerList");
        else if((visit.Step is CollectionBellStep.Inventory or CollectionBellStep.Transfer or CollectionBellStep.Close) &&
            RetrieverActive(visit.Active) && (VisibleFollowAddon("InventoryRetainer") || VisibleFollowAddon("InventoryRetainerLarge")))
        {
            var agent=AgentRetainer.Instance();
            if(agent!=null && agent->IsAgentActive())agent->Hide();
        }
    }

    private unsafe bool TickCollectionRetainers(DateTimeOffset now,bool entrust,Func<ChestStack[],DeliveryItem[]> select,
        Action<DeliveryItem> moved,out bool full,out string status)
    {
        full=false;
        status=collectionBell?.Status??"Waiting for the character's inventory";
        if(collectionBell is {} current && now<current.Next)return false;
        if(!Player.IsLoaded || Player.ContentId==0 || Player.HomeWorld.RowId==0 ||
           Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51])return false;
        if(!config.EnableRetriever)throw new InvalidOperationException("Enable Organizer for retainer collection.");
        if(entrust && collectionBell==null && !StorageAssignments.HasSelections(
            config.RetainerAssignments.GetValueOrDefault(Player.ContentId)??[],config.RetrievalPresets))
            throw new InvalidOperationException("Set up Main's retainer assignments before entrusting collected items.");
        if(gearRouting || armoireRunning || craftingWithdrawalPending || localStorageRunning || organizeRunning ||
           retrievalRun.Running || chestRunning || sellerRun.Running || TraderRunning || retainerGilRunning)
            throw new InvalidOperationException("Another inventory operation started during retainer collection.");
        var visit=collectionBell??=new(Player.ContentId,Player.HomeWorld.RowId,entrust,now);
        if(visit.Owner!=Player.ContentId || visit.Home!=Player.HomeWorld.RowId || visit.Entrust!=entrust ||
           visit.Bell!=0 && (visit.Territory!=Client.TerritoryType || visit.Home!=Player.CurrentWorld.RowId) ||
           Conditions[ConditionFlag.InCombat] || Conditions[ConditionFlag.BoundByDuty])
            throw new InvalidOperationException("Character, delivery role or bell area changed during retainer collection.");
        if(now>visit.Deadline)throw new InvalidOperationException("Retainer collection timed out. "+visit.Status);
        visit.Next=now.AddMilliseconds(250);
        if(visit.Step is CollectionBellStep.Locate or CollectionBellStep.Home or CollectionBellStep.Estate or
            CollectionBellStep.Market or CollectionBellStep.Walk)
        {
            ReachCollectionBell(visit,now);
            status=visit.Status;
            return false;
        }
        if(visit.Step==CollectionBellStep.Leave)
        {
            if(VisibleFollowAddon("RetainerList")){CloseSellerAddon("RetainerList");return false;}
            if(Conditions[ConditionFlag.OccupiedSummoningBell] || VisibleFollowAddon("InventoryRetainer") ||
               VisibleFollowAddon("InventoryRetainerLarge") || VisibleFollowAddon("SelectString") ||
               VisibleFollowAddon("SelectYesno") || VisibleFollowAddon("Talk") || StorageOperationsPending())return false;
            StopCollectionRetainers();
            full=visit.Full;
            status=visit.Notice!=VentureBellResult.Unknown?VentureBellPolicy.Label(visit.Notice):
                $"{visit.Confirmed} confirmed retainer transfers";
            if(!entrust && visit.Retainers.Length==0)
            {
                if(visit.Notice==VentureBellResult.Unknown)
                    status=visit.SkippedPublicBell?"Retainers skipped · no estate bell and Shaded Bower shard locked":
                        visit.SkippedEmpty?"All available retainers empty for this plan":"No available retainers";
                status+=" · continuing collection";
                Log.Information("Item collection: {Status}",status);
            }
            if(entrust && visit.Confirmed==0)
                throw new InvalidOperationException(status+". Check Main's retainer assignments and storage capacity.");
            return true;
        }
        if(visit.Step==CollectionBellStep.Open && !VisibleFollowAddon("RetainerList"))
        {
            if(BellNoticeComplete(now,ref visit.Notice,ref visit.Next))visit.Go(CollectionBellStep.Leave,now,"Leaving the bell");
            return false;
        }
        if(visit.Step==CollectionBellStep.Open && !RetainerToolsContext())return false;
        var port=visit.Port??=new RetrieverPort(this){Character=visit.Owner,World=visit.Home,Quality=RetrievalQuality.Any};
        if(!port.ContextMatches)throw new InvalidOperationException("Summoning bell access was interrupted.");
        if(!port.Prepare() || !FleetBagsLoaded() || StorageOperationsPending())return false;
        switch(visit.Step)
        {
            case CollectionBellStep.Open:
                if(!ReadCollectionRetainers(visit,select))break;
                visit.Go(visit.Retainers.Length==0?CollectionBellStep.Leave:CollectionBellStep.Select,now,
                    visit.Retainers.Length==0?"Leaving the bell":"Selecting a retainer");
                break;
            case CollectionBellStep.Select:
                if(port.Select(visit.Active))
                    visit.Go(CollectionBellStep.Inventory,now,"Opening "+StorageRetainerName(visit.Active));
                break;
            case CollectionBellStep.Inventory:
                if(port.OpenInventory(visit.Active) && port.Read(visit.Active)!=null)
                    visit.Go(CollectionBellStep.Transfer,now,"Checking "+StorageRetainerName(visit.Active));
                break;
            case CollectionBellStep.Transfer:
            case CollectionBellStep.Verify:
                if(!RetrieverActive(visit.Active))throw new InvalidOperationException("The selected retainer changed.");
                if(port.Read(visit.Active)==null)break;
                var manager=RetainerManager.Instance();
                if(manager==null || !manager->IsReady)break;
                var active=manager->GetActiveRetainer();
                if(active==null)break;
                if(active->RetainerId!=visit.Active || !active->Available)
                    throw new InvalidOperationException("Live retainer identity changed during collection.");
                if(visit.Pending==null)SubmitCollectionTransfer(visit,now,select);
                else VerifyCollectionTransfer(visit,now,moved);
                break;
            case CollectionBellStep.Close:
                if(!port.Close(visit.Active))break;
                var next=visit.Entrust?Array.IndexOf(visit.Retainers,visit.NextRetainer):visit.Index+1;
                if(visit.Full || next<0 || next>=visit.Retainers.Length)visit.Go(CollectionBellStep.Leave,now,"Leaving the bell");
                else
                {
                    visit.Index=next;
                    visit.Go(CollectionBellStep.Select,now,"Selecting the next retainer");
                }
                break;
        }
        status=visit.Status;
        return false;
    }

    private unsafe bool ReadCollectionRetainers(CollectionBellVisit visit,Func<ChestStack[],DeliveryItem[]> select)
    {
        var manager=RetainerManager.Instance();
        if(manager==null || !manager->IsReady || manager->GetRetainerCount()>10 || SellerAddon("RetainerList")==null)return false;
        // A loaded list with no retainers is a valid donor with no stock here.
        if(manager->GetRetainerCount()==0 && (!VisibleFollowAddon("RetainerList") || visit.Entrust))return false;
        var live=new Dictionary<ulong,int>();
        for(uint i=0;i<manager->GetRetainerCount();i++)
        {
            var retainer=manager->GetRetainerBySortedIndex(i);
            if(retainer==null)return false;
            if(!retainer->Available)continue;
            if(retainer->RetainerId==0 || string.IsNullOrWhiteSpace(retainer->NameString))return false;
            if(!live.TryAdd(retainer->RetainerId,retainer->ItemCount))live[retainer->RetainerId]=-1;
        }
        if(!visit.Entrust)
        {
            visit.Retainers=CollectionRetainersPolicy.Withdrawals(live,select,ids=>RecordedOrganizerInventories(ids,false,requireCrystalRecord:true));
            visit.SkippedEmpty=visit.Retainers.Length<live.Count;
            if(visit.SkippedEmpty)Log.Information("Collection skipped {Count} empty retainer inventories.",live.Count-visit.Retainers.Length);
            return true;
        }
        visit.Retainers=live.Keys.ToArray();
        if(live.Count>0)
        {
            var bags=CollectionTransferStock(false);
            var wanted=select(bags);
            var homes=CollectionHomes(bags,wanted,visit.Retainers);
            visit.Retainers=visit.Retainers.Where(homes.ContainsKey).ToArray();
            if(visit.Retainers.Length>0)
            {
                visit.Deposits=new(CollectionRetainersPolicy.DepositHints(visit.Retainers,live,wanted,
                    ids=>RecordedOrganizerInventories(ids),EmptyOrganizerRetainer));
                var first=CollectionDestination(visit,bags,wanted);
                if(first.Owner==0)visit.Retainers=[];
                else visit.Index=Array.IndexOf(visit.Retainers,first.Owner);
            }
        }
        return true;
    }

    private Dictionary<ulong,HashSet<uint>> CollectionHomes(ChestStack[] bags,DeliveryItem[] requested,ulong[] retainers)=>
        CollectionRetainersPolicy.Homes(bags,requested,retainers,
            (config.RetainerAssignments.GetValueOrDefault(Player.ContentId)??[]).ToArray(),OrganizeCategory,config.RetrievalPresets);

    private (ulong Owner,ChestMove? Move) CollectionDestination(CollectionBellVisit visit,ChestStack[] bags,
        DeliveryItem[] wanted,ChestStack[]? live=null)=>
        visit.Deposits!.Next(visit.Retainers,bags,wanted,
            (config.RetainerAssignments.GetValueOrDefault(Player.ContentId)??[]).ToArray(),OrganizeCategory,
            config.RetrievalPresets,live==null?0:visit.Active,live);

    private ChestStack[] CollectionTransferStock(bool retainer)
    {
        RefreshGearSetProtection();
        return OrganizerInventory(retainer,false).Concat(OrganizerInventory(retainer,true))
            .Where(s=>s.Item!=0 && s.Quantity>0 && s.Limit>0 && CollectionCopyAllowed(s)).ToArray();
    }

    private unsafe void SubmitCollectionTransfer(CollectionBellVisit visit,DateTimeOffset now,Func<ChestStack[],DeliveryItem[]> select)
    {
        var source=CollectionTransferStock(!visit.Entrust);
        var wanted=select(source);
        var target=OrganizerInventory(visit.Entrust,false).Concat(OrganizerInventory(visit.Entrust,true)).ToArray();
        bool blocked=false;
        ChestMove? move;
        if(visit.Entrust)
        {
            var next=CollectionDestination(visit,source,wanted,target);
            visit.NextRetainer=next.Owner;
            move=next.Move;
        }
        else move=CollectionRetainersPolicy.Next(source,target,wanted,null,out blocked);
        if(move==null)
        {
            visit.Full=!visit.Entrust && blocked;
            visit.Go(CollectionBellStep.Close,now,"Closing "+StorageRetainerName(visit.Active));
            return;
        }
        var manager=InventoryManager.Instance();
        if(manager==null)return;
        if(CrystalStorage.IsItem(move.Source.Item))
            visit.Port!.BeginCrystalTransfer(visit.Active,move);
        else
        {
            EnsureChestMove();
            chestMove!(manager,(InventoryType)move.Source.Container,(ushort)move.Source.Slot,
                (InventoryType)move.Destination.Container,(ushort)move.Destination.Slot,move.Quantity);
        }
        visit.Pending=move;
        visit.Submitted=now;
        visit.Go(CollectionBellStep.Verify,now,$"Confirming transfer of item {move.Source.Item}",20);
    }

    private void VerifyCollectionTransfer(CollectionBellVisit visit,DateTimeOffset now,Action<DeliveryItem> moved)
    {
        var move=visit.Pending!;
        var source=ReadChestContainer(move.Source.Container).Single(s=>s.Slot==move.Source.Slot);
        var target=ReadChestContainer(move.Destination.Container).Single(s=>s.Slot==move.Destination.Slot);
        var elapsed=now-visit.Submitted;
        var crystal=CrystalStorage.IsItem(move.Source.Item);
        var result=crystal?OrganizerTransferRecovery.CheckLive(move,source,target,elapsed):
            OrganizerTransferRecovery.Check(move,source,target,elapsed);
        if(crystal && visit.Port!.CheckCrystalPrompt(visit.Active,move,source,target,result))
        {
            visit.Submitted=now;
            visit.Go(CollectionBellStep.Verify,now,visit.Status,20);
            return;
        }
        if(result==OrganizerTransferState.Waiting)return;
        if(result!=OrganizerTransferState.Confirmed)
            throw new InvalidOperationException($"Item {move.Source.Item} transfer unconfirmed. No retry sent.");
        visit.Pending=null;
        visit.Confirmed++;
        visit.Port!.CollectionChanged();
        visit.Deposits?.Confirmed(visit.Active,move);
        moved(new(move.Source.Item,move.Source.Hq,move.Quantity));
        retainerCaptureStability.ConfirmTransfer(visit.Owner,visit.Active);
        ReportStorageTransfer(visit.Entrust?"Entrusted":"Withdrew",move.Source.Item,move.Source.Hq,
            move.Quantity,StorageRetainerName(visit.Active));
        visit.Go(CollectionBellStep.Transfer,now,"Checking "+StorageRetainerName(visit.Active));
    }
}
