using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private enum EquipmentPhase { Open, Context, Defer, Settle, Close, List, Select, Verify }

    // Both class preparation and ordinary upgrades must use the actual retainer
    // equipment window. A local slot update at SelectString can roll back.
    private sealed class EquipmentVisit(VentureRetainer row,int job,InventoryType bag,ushort slot,
        uint item,int held,int attempt,GearChange? change,DateTimeOffset now)
    {
        public readonly VentureRetainer Row=row;
        public readonly ulong Retainer=ulong.Parse(row.Id);
        public readonly int Job=job,Before=held,Destination=change?.Offer.Slot??0;
        public readonly uint Item=item,Old=change?.Old.Item??0;
        public readonly InventoryType Bag=bag;
        public readonly ushort Slot=slot;
        public readonly GearChange? Change=change;
        public int Attempt=attempt;
        public EquipmentPhase Phase;
        public DateTimeOffset Since=now,Stable;
        public (uint Worn,uint Source,int Held,bool Main)? Sample;
        public uint Window;
        public bool Sent,MissingEquip;
        public void Next(EquipmentPhase phase,DateTimeOffset at)
        {
            Phase=phase;Since=at;Sample=null;Stable=default;
        }
    }

    private static unsafe AtkUnitBase* RetainerGearWindow()
    {
        var agents=AgentModule.Instance();
        var status=agents==null?null:agents->GetAgentByInternalId(AgentId.RetainerStatus);
        var id=status!=null && status->IsAgentActive()?status->GetAddonId():0;
        var named=SellerAddon("RetainerCharacter");
        if(named!=null)return id==0 || named->Id==id?named:null;
        var units=RaptureAtkUnitManager.Instance();
        if(units==null || id is 0 or >ushort.MaxValue)return null;
        var addon=units->GetAddonById((ushort)id);
        return addon!=null && addon->IsReady && addon->IsVisible && addon->Id==id?addon:null;
    }

    private unsafe uint EquipmentMenu(ulong retainer)
    {
        var menu=SellerAddon("SelectString");
        if(menu==null || !RetrieverActive(retainer))return 0;
        var labels=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Addon>();
        string Label(uint id)=>labels.GetRow(id).Text.ExtractText();
        var entries=TransportChoices(menu);
        if(!RetainerMenuPolicy.ClassOptionMissing(entries,Label(2378),Label(2379),Label(2383),Label(2391)))return 0;
        bool has=entries.Any(x=>RetainerMenuPolicy.Matches(x,Label(2388)));
        bool empty=entries.Any(x=>RetainerMenuPolicy.Matches(x,Label(2389)));
        return has==empty?0u:has?2388u:2389u;
    }

    private unsafe void StartEquipment(VRun run,EquipmentVisit visit,DateTimeOffset now)
    {
        var label=EquipmentMenu(visit.Retainer);
        if(label==0 || StorageOperationsPending())return;
        if(visit.Destination==0 && (label==2389)!=(visit.Old==0))return;
        if(visit.Before<=0 || visit.Item==0 || visit.Row.Task!=0 || visit.Attempt is <1 or >2 ||
            visit.Destination is <0 or >12 or 5 || run.Equipment!=null || RetainerGearWindow()!=null ||
            VisibleFollowAddon("ContextMenu") || VisibleFollowAddon("SelectYesno"))
            throw new InvalidOperationException("Cannot start a new retainer equipment visit.");
        if(!VentureChoice(label))return;
        run.Equipment=visit;
        run.Deadline=now.AddSeconds(60);
        run.Next=now.AddMilliseconds(500);
        RecordTravelPrompt("Opening retainer gear",new{visit.Retainer,visit.Job,visit.Item,visit.Destination,label,visit.Attempt});
    }

    private unsafe bool EquipmentActor(EquipmentVisit visit)
    {
        var rm=RetainerManager.Instance();
        if(rm==null || !rm->IsReady || rm->LastSelectedRetainerId!=visit.Retainer)return false;
        var ret=rm->GetActiveRetainer();
        if(ret==null || ret->RetainerId!=visit.Retainer)return false;
        if(!ret->Available || ret->ClassJob!=visit.Job || ret->VentureId!=0 || ret->Level<1 ||
            ret->Level<visit.Row.Level || ret->NameString!=visit.Row.Name)
            throw new InvalidOperationException("Retainer identity, class or venture changed during equipment check.");
        return true;
    }

    private unsafe void CheckEquipmentSource(VRun run,EquipmentVisit visit)
    {
        string cid=run.Target.Id;
        var sets=SupplyGearSets();
        var gear=sets==null?null:GearReading(visit.Job,sets);
        var piece=gear?.FirstOrDefault(x=>x.Slot==visit.Destination);
        var stock=GearStock();
        if(!ventureSynced || sets==null || sets.Contains(visit.Item) || SupplyReserved(visit.Item) ||
            piece==null || piece.Item!=visit.Old || piece.Protected || stock==null ||
            !stock.TryGetValue(visit.Item,out var slots) || !slots.Contains((visit.Bag,visit.Slot)) ||
            GearCount(visit.Item)!=visit.Before || StorageOperationsPending())
            throw new InvalidOperationException("Equipment, inventory or protection changed before equipping.");
        if(visit.Change is {} change)
        {
            CheckGearOrders(run);
            if(piece!=change.Old || change.Offer.Item!=visit.Item ||
                !VendorPieces(visit.Job).Contains(change.Offer) ||
                change.Offer.TwoHand && gear!.Any(x=>x.Slot==1 && x.Item!=0) ||
                run.Gear.Moving!=null || (run.Gear.OwnedOnly?change.Buy || !VS.CanFitOwned(cid):VS.Review.Contains(cid)))
                throw new InvalidOperationException("Gear order changed before equipping.");
        }
        else if(run.Row.Id!=visit.Row.Id || run.Starter!=visit.Item || RunStarterJob(run,run.Row)!=visit.Job ||
            VS.HeldStarters.ContainsKey(run.Id) || VentureSupplyPolicy.Starter(visit.Job).Item!=visit.Item ||
            VentureSupplyPolicy.Cap(VS.Owners.GetValueOrDefault(cid),visit.Job)<1 ||
            (run.PrepStage==4)!=VS.Review.Contains(cid) || run.PrepStage==4 &&
                !VentureStarterPolicy.Matches(VS,cid,run.Target.ContentId,run.Row,visit.Job,visit.Item,SearchItemName(visit.Item)))
            throw new InvalidOperationException("Starter assignment or review changed before equipping.");
    }

    private void ReserveEquipment(VRun run,EquipmentVisit visit,DateTimeOffset now)
    {
        string cid=run.Target.Id;
        var action=$"Equip {SearchItemName(visit.Item)} on {visit.Row.Name}";
        if(visit.Change is {} change)
        {
            if(run.Gear.OwnedOnly)VS.BeginOwnedFit(cid,action);
            else VS.BeginReview(cid,action);
            run.Gear.Moving=change;
            run.Gear.Bag=visit.Bag;run.Gear.Slot=visit.Slot;
        }
        else
        {
            if(run.PrepStage!=4)VS.BeginReview(cid,action);
            VS.PendingStarters[cid]=new(run.Target.ContentId,visit.Row.Id,visit.Job,visit.Item,
                (int)visit.Bag,visit.Slot,visit.Before,visit.Attempt,now.ToUnixTimeSeconds(),true);
            run.PrepStage=4;run.StarterSample=null;
        }
        ventureDirty=true;
        SaveConfiguration();
        visit.Sent=true;
        visit.Next(EquipmentPhase.Settle,now);
    }

    // EquippedItemsInventoryType is also used to calculate displayed item
    // levels. It can still point at the player inside RetainerCharacter.
    // Never change it or use it as a destination. For a missing command only,
    // verify the same window, the real source and both empty retainer hands.
    private static unsafe bool EmptyRetainerHand(EquipmentVisit v,AtkUnitBase* window,InventoryManager* inv)
    {
        var source=inv->GetInventoryContainer(v.Bag);
        var target=inv->GetInventoryContainer(InventoryType.RetainerEquippedItems);
        if(inv->EquippedItemsInventoryType!=InventoryType.EquippedItems ||
            !TradeItemShortcutNative.ContainerSlotAvailable(source,v.Bag,v.Slot) ||
            !TradeItemShortcutNative.ContainerSlotAvailable(target,InventoryType.RetainerEquippedItems,12) ||
            source->Items[v.Slot].ItemId!=v.Item || source->Items[v.Slot].Quantity!=1)return false;
        return VentureEquipmentPolicy.EmptyHandFallback(v.MissingEquip,
            v.Window==window->Id && SellerAddon("RetainerCharacter")==window,
            v.Bag is InventoryType.ArmoryMainHand or InventoryType.Inventory1 or InventoryType.Inventory2 or
                InventoryType.Inventory3 or InventoryType.Inventory4,
            v.Destination,v.Old,target->Items[0].ItemId,target->Items[1].ItemId);
    }

    private void DeferEquipment(VRun run,EquipmentVisit v,DateTimeOffset now)
    {
        if(v.Sent || run.Gear.Moving!=null)
            throw new InvalidOperationException("Cannot skip an unverified gear transaction.");
        var reason="Equip to Retainer unavailable · "+SearchItemName(v.Item)+" kept";
        run.Equipment=null;
        if(v.Change==null && run.PrepStage==4){HoldStarter(run,now,reason);return;}
        VentureSkippedOrder(run,v.Row,reason);
        var b=run.Gear;
        b.Lines.Add(v.Row.Name+" · "+reason);
        if(run.Stage==VStage.Gear)
        {
            if(b.Phase!=VentureGearPhase.FitMenu || !b.Inspect.TryPeek(out var row) || row.Id!=v.Row.Id ||
                !b.Jobs.Remove(row.Id,out var skipped))
                throw new InvalidOperationException("Gear queue changed while closing the retainer.");
            if(b.FittingStock)
            {
                b.Buy=VentureEquipmentPolicy.WithoutPurchases(b.Buy,skipped.Changes);
                b.Price=b.Buy.Sum(x=>x.Price);
            }
            b.Index=0;
            run.Done.Add(row.Id);
            run.Deadline=now.AddSeconds(600);
            b.To(VentureGearPhase.FitClose,now);
            return;
        }
        b.Jobs.Remove(v.Row.Id);
        b.Index=0;
        run.RefreshStarter=false;
        run.Go(VStage.Close,now,40);
    }

    private unsafe void SendEquipment(VRun run,EquipmentVisit v,AtkUnitBase* window,InventoryManager* inv,DateTimeOffset now)
    {
        if(v.Sent || window->Id==0 || v.Window!=0 && v.Window!=window->Id)
            throw new InvalidOperationException("Retainer equipment window changed.");
        v.Window=window->Id;
        CheckEquipmentSource(run,v);
        if(v.Phase==EquipmentPhase.Open)
        {
            if(VisibleFollowAddon("ContextMenu"))throw new InvalidOperationException("Unexpected item menu.");
            // The native Equip to Retainer command chooses the only main-hand slot.
            // Slot-specific upgrades must land on the exact inspected slot instead.
            if(v.Destination==0 && v.Attempt==1)
            {
                var context=AgentInventoryContext.Instance();
                if(context==null || context->IsAgentActive())return;
                v.Next(EquipmentPhase.Context,now);
                context->OpenForItemSlot(v.Bag,v.Slot,0,window->Id);
                return;
            }
            if(inv->EquippedItemsInventoryType!=InventoryType.RetainerEquippedItems && !EmptyRetainerHand(v,window,inv))
            {
                if(now-v.Since>=TimeSpan.FromSeconds(3))v.Next(EquipmentPhase.Defer,now);
                ventureStatus=v.Row.Name+" · waiting for retainer equipment mode";
                return;
            }
            ReserveEquipment(run,v,now);
            int result=inv->MoveItemSlot(v.Bag,v.Slot,InventoryType.RetainerEquippedItems,(ushort)v.Destination);
            RecordTravelPrompt("Retainer gear slot move",new{v.Retainer,v.Job,v.Item,v.Bag,v.Slot,v.Destination,v.Attempt,result});
            return;
        }
        var agent=AgentInventoryContext.Instance();
        var menu=SellerAddon("ContextMenu");
        if(menu==null || agent==null || !agent->IsAgentActive())
        {
            if(menu==null && agent!=null && !agent->IsAgentActive() && now-v.Since>TimeSpan.FromSeconds(3))
            {
                v.Attempt=2;
                v.Next(inv->EquippedItemsInventoryType==InventoryType.RetainerEquippedItems?
                    EquipmentPhase.Open:EquipmentPhase.Defer,now);
            }
            return;
        }
        if(agent->OwnerAddonId!=window->Id || agent->TargetInventoryId!=v.Bag || agent->TargetInventorySlotId!=v.Slot ||
            agent->TargetInventorySlot==null || agent->TargetInventorySlot->ItemId!=v.Item)
            throw new InvalidOperationException("Retainer item menu owner or source changed.");
        // Only the active native entries belong to this menu. Keep indices
        // intact even if a label is empty or an entry has a different type.
        int count=agent->ContextItemCount;
        if(count is <1 or >32 || agent->EventParams.Length<8+count)return;
        var labels=new List<string>(count);
        for(int i=0;i<count;i++)
        {
            var entry=agent->EventParams[8+i];
            labels.Add(((int)entry.Type&15) is 8 or 10 ? TravelMenuText(entry.String.Value)??"" : "");
        }
        var text=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Addon>().GetRow(2372).Text.ExtractText();
        int index=VentureEquipmentPolicy.EquipIndex(labels,text,agent->ContextItemDisabledMask,agent->ContextItemSubmenuMask);
        if(index<0)
        {
            if(now-v.Since<TimeSpan.FromSeconds(1))return;
            RecordTravelPrompt("Retainer gear command unavailable",new{v.Retainer,v.Item,labels,
                disabled=agent->ContextItemDisabledMask,submenus=agent->ContextItemSubmenuMask,mode=inv->EquippedItemsInventoryType.ToString()});
            // No callback on an absent, disabled or ambiguous command. Recheck
            // all actor, protection and slot guards after the menu has closed.
            v.MissingEquip=VentureEquipmentPolicy.MissingEquip(labels,text);
            menu->Close(true);
            v.Attempt=2;
            v.Next(v.MissingEquip?EquipmentPhase.Open:EquipmentPhase.Defer,now);
            run.Next=now.AddMilliseconds(650);
            return;
        }
        var args=stackalloc AtkValue[5];
        for(int i=0;i<5;i++)args[i]=new(){Type=AtkValueType.Int,Int=0};
        args[1].Int=index;
        ReserveEquipment(run,v,now);
        menu->FireCallback(5,args,true);
        RecordTravelPrompt("Equip to Retainer requested",new{v.Retainer,v.Job,v.Item,v.Bag,v.Slot,index});
    }

    private unsafe void TickEquipment(VRun run,EquipmentVisit v,DateTimeOffset now)
    {
        if(run.Port==null || run.Port.Character!=Player.ContentId || run.Port.World!=Player.CurrentWorld.RowId ||
            Client.TerritoryType!=run.Territory || run.Target.ContentId!=Player.ContentId.ToString() ||
            Player.CurrentWorld.RowId!=Player.HomeWorld.RowId || !Conditions[ConditionFlag.OccupiedSummoningBell] ||
            sellerRun.Running || organizeRunning || chestRunning || retainerGilRunning || retrievalRun.Running ||
            TraderRunning || run.Gear.Interrupted)
            throw new InvalidOperationException("Retainer gear visit lost its bell or character.");
        ventureStatus=v.Row.Name+" · "+SearchItemName(v.Item)+" · "+v.Phase;
        if(!run.Port.Prepare() || VisibleFollowAddon("SelectYesno") || VisibleFollowAddon("InputNumeric") ||
            VisibleFollowAddon("Request") || VisibleFollowAddon("Bank") || VisibleFollowAddon("Shop"))return;
        var page=v.Sent && v.Destination==0?RetainerPage.StarterResult:RetainerPage.Menu;
        if(WaitForRetainerDialogue(v.Retainer,page,v.Job,closing:v.Phase==EquipmentPhase.List))return;
        var inv=InventoryManager.Instance();
        if(inv==null || StorageOperationsPending())return;
        if(v.Phase==EquipmentPhase.List)
        {
            if(!VisibleFollowAddon("RetainerList")){run.Port.Close(v.Retainer);return;}
            v.Next(EquipmentPhase.Select,now);
            return;
        }
        if(v.Phase==EquipmentPhase.Select)
        {
            if(run.Port.Select(v.Retainer))v.Next(EquipmentPhase.Verify,now);
            return;
        }
        if(!EquipmentActor(v))return;
        var window=RetainerGearWindow();
        if(v.Phase==EquipmentPhase.Defer)
        {
            if(VisibleFollowAddon("ContextMenu"))return;
            if(window==null)
            {
                if(EquipmentMenu(v.Retainer)!=0)DeferEquipment(run,v,now);
                return;
            }
            if(window->Id!=v.Window)throw new InvalidOperationException("Gear window replaced.");
            CheckEquipmentSource(run,v);
            window->Close(true);
            run.Next=now.AddMilliseconds(650);
            return;
        }
        if(v.Phase is EquipmentPhase.Open or EquipmentPhase.Context)
        {
            if(window==null || now-v.Since<TimeSpan.FromMilliseconds(400))return;
            SendEquipment(run,v,window,inv,now);
            return;
        }
        if(v.Phase==EquipmentPhase.Close)
        {
            if(window==null && EquipmentMenu(v.Retainer)!=0)v.Next(EquipmentPhase.List,now);
            return;
        }
        if(!v.Sent || VisibleFollowAddon("ContextMenu"))return;
        var bag=inv->GetInventoryContainer(v.Bag);
        var gear=inv->GetInventoryContainer(InventoryType.RetainerEquippedItems);
        if(bag==null || !bag->IsLoaded || bag->Items==null || v.Slot>=bag->Size ||
            gear==null || !gear->IsLoaded || gear->Items==null || gear->Size<13)return;
        uint worn=gear->Items[v.Destination].ItemId,source=bag->Items[v.Slot].ItemId;
        int held=GearCount(v.Item);
        if(v.Phase==EquipmentPhase.Settle)
        {
            // Neither a synchronous return value nor a transient client-side slot
            // change proves that the game saved the equip on this retainer.
            if(now-v.Since<TimeSpan.FromMilliseconds(1200) ||
                worn!=v.Item && now-v.Since<TimeSpan.FromSeconds(4))return;
            if(window!=null && window->Id!=v.Window)throw new InvalidOperationException("Gear window replaced.");
            RecordTravelPrompt("Retainer gear before closing",new{v.Retainer,v.Item,worn,source,held});
            if(window!=null)window->Close(true);
            v.Next(EquipmentPhase.Close,now);
            return;
        }
        if(v.Phase!=EquipmentPhase.Verify || window!=null)return;
        uint menu=EquipmentMenu(v.Retainer);
        if(menu==0)return;
        var sample=(worn,source,held,menu==2388);
        if(v.Sample!=sample){v.Sample=sample;v.Stable=now;return;}
        var result=VentureEquipmentPolicy.Receipt(true,false,now-v.Stable>=TimeSpan.FromMilliseconds(750),
            menu==2388,v.Destination,v.Item,v.Old,v.Before,worn,source,held);
        if(result==EquipmentReceipt.Wait || result!=EquipmentReceipt.Verified && now-v.Since<TimeSpan.FromSeconds(4))return;
        RecordTravelPrompt("Retainer gear after reselection",new{v.Retainer,v.Job,v.Item,v.Destination,
            v.Attempt,v.Before,held,worn,source,menu,result=result.ToString()});
        run.Gear.Changed=now;
        run.StarterSample=null;
        run.Deadline=now.AddSeconds(run.Stage==VStage.Gear?600:30);
        run.Equipment=null;
        if(result==EquipmentReceipt.Verified)return;
        if(result==EquipmentReceipt.Unchanged && v.Change==null && v.Attempt==1)
        {
            run.RecheckingStarter=true;
            VentureNote(run.Target.Name,v.Row.Name+" · no change after reopening · checking the original slot for one retry");
            return;
        }
        if(v.Change==null)
        {
            HoldStarter(run,now,"gear did not match after reopening · "+result);
            return;
        }
        // A receipt conflict freezes only the affected character. Never issue
        // another upgrade or dispatch from an unconfirmed inventory state.
        if(!run.ReviewHolds.Contains(run.Target.Name))run.ReviewHolds.Add(run.Target.Name);
        run.LastSkip=v.Row.Name+" · gear on hold after reopening · "+result;
        VentureNote(run.Target.Name,run.LastSkip);
        run.Row=v.Row;run.Retainer=v.Retainer;run.EndStarterVisit=true;
        run.Go(VStage.Close,now,40);
    }
}
