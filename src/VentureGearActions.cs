using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;
namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private static unsafe List<(ulong Id,uint Gil)> GearBalances()
    {
        var rm=RetainerManager.Instance();
        List<(ulong,uint)> result=[];
        if(rm==null || !rm->IsReady || rm->GetRetainerCount() is 0 or >10)return result;
        for(uint i=0;i<rm->GetRetainerCount();i++)
        {
            var r=rm->GetRetainerBySortedIndex(i);
            if(r!=null && r->Available && r->RetainerId!=0 && r->Gil>0)result.Add((r->RetainerId,r->Gil));
        }
        return result;
    }
    private void CheckGearOrders(VRun run)
    {
        var b=run.Gear;
        var cid=run.Target.Id;
        if(!b.Rules.Auto || b.Rules!=GearRules(cid) || !ventureSynced)
            throw new InvalidOperationException("Check gear permissions or pairing before continuing.");
        foreach(var job in b.Jobs.Values)
        {
            var key=VK(cid,job.Row);
            if(job.Starter>0 ? VS.Prepare.GetValueOrDefault(key)!=job.Starter :
                VOrder(key)!=job.Order || !job.Order.Enabled || GearGoal(key,job.Row,job.Order)?.Id!=job.Goal)
                throw new InvalidOperationException("Gear assignment changed for "+job.Row.Name);
        }
    }
    private void CheckGearStock(GearBatch b)
    {
        var stock=GearStock();
        var sets=SupplyGearSets();
        if(stock==null || sets==null || b.Expected.Any(e=>(stock.GetValueOrDefault(e.Key)?.Count??0)!=e.Value ||
            sets.Contains(e.Key) || SupplyReserved(e.Key)))
            throw new InvalidOperationException("Gear stock or protection changed. Recheck the combined shopping list.");
    }
    private unsafe void TickGearFunds(VRun run,DateTimeOffset now)
    {
        var b=run.Gear;
        var cid=run.Target.Id;
        var (id,amount)=b.Donors.Peek();
        if(WaitForRetainerDialogue(id))return;
        var inv=InventoryManager.Instance();
        if(inv==null)return;
        if(b.Phase==VentureGearPhase.BankClose)
        {
            if(!VisibleFollowAddon("RetainerList") && !run.Port!.Close(id))return;
            b.Donors.Dequeue();
            b.To(b.Donors.Count>0?VentureGearPhase.Bank:VentureGearPhase.Leave,now);return;
        }
        if(b.Phase==VentureGearPhase.Bank)
        {
            CheckGearOrders(run);
            if(!b.Rules.Withdraw || VS.Review.Contains(cid) || inv->GetGil()!=b.Wallet || VisibleFollowAddon("Bank"))
                throw new InvalidOperationException("Unexpected balance or bank window. No withdrawal sent.");
            if(!run.Port!.Select(id)){VentureRetainerTalk(run,id,now);return;}
            b.To(VentureGearPhase.BankMenu,now);return;
        }
        var rm=RetainerManager.Instance();
        var ret=rm==null?null:rm->GetActiveRetainer();
        if(ret==null || ret->RetainerId!=id || rm->LastSelectedRetainerId!=id || !rm->IsReady)return;
        var bank=SellerAddon("Bank");
        if(b.Phase==VentureGearPhase.Received)
        {
            if(inv->GetGil()!=b.Wallet+amount || ret->Gil!=b.Source-amount)return;
            b.Wallet+=amount;
            SupplyVerified(cid);
            VentureNote(run.Target.Name,$"Gear · received {amount:N0} gil from {ret->NameString}");
            if(bank!=null)bank->Close(true);
            b.To(VentureGearPhase.BankClose,now);return;
        }
        if(b.Phase==VentureGearPhase.BankMenu)
        {
            if(bank!=null)throw new InvalidOperationException("Unexpected gil window.");
            if(!VentureChoice(2379)){VentureRetainerTalk(run,id,now);return;}
            b.To(VentureGearPhase.Amount,now);return;
        }
        if(bank==null || !bank->IsReady || !bank->IsVisible)return;
        var button=bank->GetComponentButtonById(35);
        if(button==null || button->ButtonTextNode==null)return;
        var action=TravelMenuText(button->ButtonTextNode->NodeText.StringPtr)??"";
        var labels=DataManager.GetExcelSheet<Lumina.Excel.Sheets.Addon>();
        bool withdraw=RetainerMenuPolicy.Matches(action,labels.GetRow(922).Text.ExtractText());
        bool proceed=RetainerMenuPolicy.Matches(action,labels.GetRow(924).Text.ExtractText());
        if(!withdraw && (!proceed || ret->Gil==b.Wallet))
            throw new InvalidOperationException("Cannot verify withdrawal direction. No transfer confirmed.");
        if(ret->Gil<amount || b.Wallet!=inv->GetGil() || ReadRetainerBankSource(bank)!=ret->Gil)
            throw new InvalidOperationException("Retainer balance changed. No withdrawal confirmed.");
        if(b.Phase==VentureGearPhase.Amount)
        {
            b.Source=ret->Gil;
            var args=stackalloc AtkValue[2];
            args[0]=new(){Type=AtkValueType.Int,Int=3};args[1]=new(){Type=AtkValueType.UInt,UInt=amount};
            b.To(VentureGearPhase.Confirm,now);bank->FireCallback(2,args);return;
        }
        if(!button->IsEnabled)return;
        var input=bank->GetComponentNodeById(32);
        var numeric=input==null?null:input->GetAsAtkComponentNumericInput();
        if(numeric==null || numeric->Value!=amount || ret->Gil!=b.Source || VS.Review.Contains(cid))
            throw new InvalidOperationException("Gear withdrawal amount changed. Nothing confirmed.");
        CheckGearOrders(run);
        CheckGearStock(b);
        var confirm=stackalloc AtkValue[2];
        confirm[0]=new(){Type=AtkValueType.Int,Int=0};confirm[1]=default;
        SupplyPending(cid,$"Withdraw {amount:N0} gil from {ret->NameString} · {b.Wallet:N0} gil in bags before withdrawal");
        b.To(VentureGearPhase.Received,now);
        bank->FireCallback(2,confirm);
    }

    private unsafe bool FitGear(VRun run,VentureRetainer row,DateTimeOffset now)
    {
        var b=run.Gear;
        if(!b.Jobs.TryGetValue(row.Id,out var job) || job.Starter>0)return true;
        var cid=run.Target.Id;
        var inv=InventoryManager.Instance();
        if(inv==null || !RetrieverActive(ulong.Parse(row.Id)) || !VisibleFollowAddon("SelectString"))return false;
        var target=inv->GetInventoryContainer(InventoryType.RetainerEquippedItems);
        if(target==null || !target->IsLoaded || target->Size<13 || target->Items==null)return false;
        var manager=RetainerManager.Instance();
        var active=manager==null || !manager->IsReady?null:manager->GetActiveRetainer();
        if(active==null || active->RetainerId!=ulong.Parse(row.Id))return false;
        if(!VentureGearPolicy.CanEquip(row.Task,active->VentureId) || row.Job!=job.Row.Job || row.Level<job.Row.Level)
            throw new InvalidOperationException("Retainer changed before equipping.");
        var changes=VentureGearPolicy.Fitting(job.Changes,b.FittingStock);
        if(b.Moving is {} moved)
        {
            var stock=GearStock();
            var bag=inv->GetInventoryContainer(b.Bag);
            if(stock==null || bag==null || !bag->IsLoaded || bag->Items==null || bag->Size<=b.Slot)return false;
            if(target->Items[moved.Offer.Slot].ItemId!=moved.Offer.Item ||
                bag->Items[b.Slot].ItemId!=moved.Old.Item)return false;
            if(b.OwnedOnly)
            {
                if(!VS.PendingFits.Remove(cid))throw new InvalidOperationException("Missing gear verification.");
                ventureDirty=true;
                SaveConfiguration();
            }
            else SupplyVerified(cid);
            if(b.FittingStock)VentureGearPolicy.AccountForSwap(b.Expected,moved);
            run.Equipped++;
            b.Lines.Add(row.Name+" · equipped "+SearchItemName(moved.Offer.Item)+(moved.Buy?" · purchased":" · owned"));
            VentureNote(run.Target.Name,b.Lines[^1]);
            b.Index++;b.Moving=null;
            CaptureVentures(run.Target,now);
        }
        if(b.Index>=changes.Length)
        {
            b.Index=0;
            if(b.FittingStock && job.Changes.Any(c=>c.Buy))
                b.Jobs[row.Id]=job with{Changes=job.Changes.Where(c=>c.Buy).ToArray()};
            else b.Jobs.Remove(row.Id);
            VS.GearReports[cid]=new(SupplyNow,b.Lines.ToArray(),b.Price,b.Outcome);
            ventureDirty=true;
            return true;
        }
        CheckGearOrders(run);
        var change=changes[b.Index];
        var offer=change.Offer;
        var sets=SupplyGearSets();
        if(sets==null || GearReading(row.Job,sets) is not {} reading || GearStock() is not {} inventory)return false;
        var before=reading.FirstOrDefault(x=>x.Slot==offer.Slot);
        if(before!=change.Old || before.Protected || sets.Contains(offer.Item) || SupplyReserved(offer.Item) ||
            !inventory.TryGetValue(offer.Item,out var slots) || slots.Count==0 ||
            !VendorPieces(row.Job).Contains(offer) || row.Level<offer.Level ||
            (b.OwnedOnly ? change.Buy || !VS.CanFitOwned(cid) : VS.Review.Contains(cid)) ||
            offer.TwoHand && target->Items[1].ItemId!=0)
            throw new InvalidOperationException("Gear or protection changed. Check "+row.Name+" before continuing.");
        (b.Bag,b.Slot)=slots[0];
        // A single swap keeps the old piece. Require receipts at both ends before another move.
        b.Moving=change;
        var action=$"Equip {SearchItemName(offer.Item)} on {row.Name}";
        if(b.OwnedOnly)
        {
            VS.BeginOwnedFit(cid,action);
            ventureDirty=true;
            SaveConfiguration();
        }
        else SupplyPending(cid,action);
        b.Changed=now;
        run.Deadline=now.AddSeconds(35);
        inv->MoveItemSlot(b.Bag,b.Slot,InventoryType.RetainerEquippedItems,(ushort)offer.Slot);
        return false;
    }
}
