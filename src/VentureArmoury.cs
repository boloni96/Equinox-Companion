using FFXIVClientStructs.FFXIV.Client.Game;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // The sale editor accepts the source container and slot. Check the actual
    // container size as well as the gear allowlist before passing either value.
    private static unsafe bool VentureListingSlotReady(SupplyPiece piece)
    {
        if(!VentureReceiptPolicy.GearLocation(piece.Bag,piece.Slot))return false;
        var manager=InventoryManager.Instance();
        if(manager==null)return false;
        var type=(InventoryType)piece.Bag;
        var bag=manager->GetInventoryContainer(type);
        if(!TradeItemShortcutNative.ContainerSlotAvailable(bag,type,piece.Slot))return false;
        var slot=bag->GetInventorySlot(piece.Slot);
        return PlainPiece(slot,piece.OtherHq) && slot->ItemId==piece.Id &&
            slot->Container==type && slot->Slot==piece.Slot;
    }

    private void CheckVentureListingReturn(VRun run,VenturePosting visit,SupplyPiece sent,
        Dictionary<(int Bag,int Slot),uint> live,MarketStock[] reopened,DateTimeOffset now)
    {
        var cid=run.Target.Id;
        if(!VS.Review.Contains(cid) || !VentureRewardPolicy.SameCopies(sent,visit.Queue.Peek()) ||
           !VentureRewardPolicy.ListingReturned(sent,live,visit.Stock,reopened) || !VentureListingSlotReady(sent))
        {visit.StableSince=default;return;}
        if(visit.StableSince==default){visit.StableSince=now;return;}
        if(now-visit.StableSince<TimeSpan.FromSeconds(2))return;

        // A transient listing can disappear after the retainer is recalled.
        // The original receipt never moved. Keep the review hold and never retry.
        visit.ReceiptDetail="Back in "+SupplyLocation(sent.Bag,sent.Slot)+" · no new listing on the refreshed list";
        VS.ReviewDetails[cid]=VS.ReviewDetails.GetValueOrDefault(cid)+" · "+visit.ReceiptDetail;
        ventureDirty=true;previewRefresh=0;
        SaveConfiguration();
        if(!TryLeaveUnconfirmedListing(run,now))
            StopVentures($"Check {SearchItemName(sent.Id)} · {visit.ReceiptDetail} · listing on hold.",true);
    }
}
