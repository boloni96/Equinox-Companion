using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // One authorized move, outside the bell. Retain the original slot and
    // snapshot until this particular reward has finished at the retainer.
    private sealed class VentureArmouryMove(SupplyPiece source,string label,DateTimeOffset now)
    {
        public readonly SupplyPiece Source=source;
        public readonly HashSet<string> Labels=new(StringComparer.Ordinal){label};
        public DateTimeOffset Since=now;
        public uint Board;
        public bool Opened,Requested,Sent;
        public TradeItemMenuSelection? Selection;
        public Dictionary<(int Bag,int Slot),uint>? Before;
        public SupplyPiece? Moved;
    }

    private static unsafe bool ArmouryMenuTarget(VentureArmouryMove move,ulong owner,out TradeItemShortcutTarget target)
    {
        target=default;
        var p=move.Source;
        var a=AgentInventoryContext.Instance();
        var inv=InventoryManager.Instance();
        var bag=(InventoryType)p.Bag;
        if(owner==0 || !move.Requested || move.Sent || move.Board==0 || inv==null || a==null ||
            a->OwnerAddonId!=move.Board || a->TargetInventoryId!=bag || a->TargetInventorySlotId!=p.Slot ||
            !TradeItemShortcutNative.ContainerSlotAvailable(inv->GetInventoryContainer(bag),bag,p.Slot))return false;
        var slot=inv->GetInventorySlot(bag,p.Slot);
        if(!PlainPiece(slot,p.OtherHq) || slot->ItemId!=p.Id ||
           !TradeItemShortcutNative.CaptureItem(slot,a->TargetInventorySlot,bag,p.Slot,out target))return false;
        target=target with{Character=owner};
        return true;
    }

    // The displayed index can differ from the native one when another plugin
    // adds menu entries. Read setup values while the game still owns them.
    private unsafe void CaptureVentureArmouryMenu(AddonArgs args)
    {
        if(ventureRun?.Posting is not {Phase:PostPhase.Move,Armoury:{Requested:true,Sent:false} move})return;
        move.Selection=null;
        try
        {
            var ptr=args switch{AddonSetupArgs a=>a.AtkValues,AddonRefreshArgs a=>a.AtkValues,_=>0};
            var count=args switch{AddonSetupArgs a=>a.AtkValueCount,AddonRefreshArgs a=>a.AtkValueCount,_=>0u};
            if(ptr==0 || count>72 || !ArmouryMenuTarget(move,Player.ContentId,out var target) ||
               TradeItemShortcutNative.NativeEntry(AgentInventoryContext.Instance(),move.Labels)<0)return;
            string label=move.Labels.Single();
            var index=TradeItemShortcutNative.DisplayedEntry((AtkValue*)ptr,(int)count,label);
            if(index>=0)move.Selection=new(args.Addon.Address,target,label,index,Environment.TickCount64);
        }
        catch(Exception e){Log.Debug(e,"Cannot verify Return to Inventory menu");}
    }

    private static unsafe void CloseVentureArmoury(VentureArmouryMove? move,ulong owner)
    {
        if(move==null || move.Board==0)return;
        var menu=SellerAddon("ContextMenu");
        if(menu!=null)
        {
            if(!ArmouryMenuTarget(move,owner,out _))return;
            menu->Close(true);
        }
        if(move.Opened)
        {
            var board=SellerAddon("ArmouryBoard");
            if(board!=null && board->Id==move.Board)board->Close(true);
        }
        move.Board=0;
    }

    private unsafe void RequestVentureArmouryMove(VRun run,VentureArmouryMove move,
        Dictionary<(int Bag,int Slot),uint> slots,DateTimeOffset now)
    {
        var module=AgentModule.Instance();
        var board=module==null?null:module->GetAgentByInternalId(AgentId.ArmouryBoard);
        var context=AgentInventoryContext.Instance();
        if(context==null || board==null || move.Sent)return;
        var p=move.Source;
        var menu=SellerAddon("ContextMenu");
        var window=SellerAddon("ArmouryBoard");
        if(!move.Requested)
        {
            if(menu!=null || context->IsAgentActive())return;
            if(!board->IsAgentActive())
            {
                if(!move.Opened && window==null){move.Opened=true;board->Show();}
                return;
            }
            if(window==null || window->Id==0 || window->Id!=board->GetAddonId())return;
            move.Board=window->Id;
            move.Requested=true;
            move.Since=now;
            context->OpenForItemSlot((InventoryType)p.Bag,p.Slot,0,move.Board);
            return;
        }
        if(window==null || window->Id!=move.Board || !board->IsAgentActive() || board->GetAddonId()!=move.Board)
            throw new InvalidOperationException("Armoury Chest window changed. No item command sent.");
        if(menu==null || !context->IsAgentActive() || move.Selection==null)
        {
            if(now-move.Since<TimeSpan.FromSeconds(3))return;
            RecordTravelPrompt("Venture Armoury command unavailable",new{p.Id,p.Bag,p.Slot,
                visible=menu!=null,active=context->IsAgentActive(),owner=context->OwnerAddonId==move.Board,
                native=menu!=null && context->IsAgentActive()?TradeItemShortcutNative.NativeEntry(context,move.Labels):-1,displayed=move.Selection?.Index});
            throw new InvalidOperationException("Cannot verify Return to Inventory for "+SearchItemName(p.Id)+". Gear kept.");
        }
        if(!ArmouryMenuTarget(move,run.Owner,out var target) ||
           TradeItemShortcutNative.NativeEntry(context,move.Labels)<0 ||
           !move.Selection.Matches((nint)menu,target,move.Labels.Single(),Environment.TickCount64))
            throw new InvalidOperationException("Armoury item or menu changed. No item command sent.");
        move.Before=slots;
        move.Sent=true;
        move.Since=now;
        ((AddonContextMenu*)menu)->OnMenuSelected(move.Selection.Index,0);
        RecordTravelPrompt("Venture Return to Inventory",new{p.Id,p.Bag,p.Slot});
    }

    private unsafe void CheckVentureArmouryReturn(VRun run,VenturePosting visit,SupplyPiece sent,
        Dictionary<(int Bag,int Slot),uint> live,MarketStock[] reopened,DateTimeOffset now)
    {
        var cid=run.Target.Id;
        if(visit.Armoury is not {Moved:{} moved,Before:{} before} move || !VentureRewardPolicy.SameCopies(sent,moved) ||
           !visit.Queue.Peek().SameDrop(move.Source) || !VS.Review.Contains(cid) ||
           !VentureRewardPolicy.ReversedTransfer(move.Source,sent,before,live,visit.Stock,reopened))
        {visit.StableSince=default;return;}
        if(visit.StableSince==default){visit.StableSince=now;return;}
        if(now-visit.StableSince<TimeSpan.FromSeconds(2))return;

        // The exact pending transfer reversed. Roll back only its live stamp.
        // Keep the persisted review lock. Never retry the sale or infer a
        // replacement from a historical item ID.
        var original=move.Source;
        var inv=InventoryManager.Instance();
        if(inv==null || !PlainPiece(inv->GetInventorySlot((InventoryType)original.Bag,original.Slot)) ||
           VS.Loot.GetValueOrDefault(cid) is not {} loot)return;
        var copies=loot.Where(s=>!s.Retired && s.Item==sent.Id).ToArray();
        if(copies.Length!=(sent.VerifiedLocations?.Length??1) ||
            copies.Distinct(VentureReceiptPolicy.SameReward).Count()!=copies.Length ||
            sent.VerifiedLocations is {} positions &&
            !positions.ToHashSet().SetEquals(copies.Select(s=>(s.Bag,s.Slot))))return;
        int index=loot.IndexOf(sent.Receipt!);
        if(index<0)return;
        loot[index]=original.Receipt!;
        visit.ReceiptDetail="Back in "+SupplyLocation(original.Bag,original.Slot)+" · no new listing on the refreshed list";
        VS.ReviewDetails[cid]=VS.ReviewDetails.GetValueOrDefault(cid)+" · "+visit.ReceiptDetail;
        ventureDirty=true;previewRefresh=0;
        SaveConfiguration();
        if(!TryLeaveUnconfirmedListing(run,now))
            StopVentures($"Check {SearchItemName(sent.Id)} · {visit.ReceiptDetail} · listing on hold.",true);
    }
}
