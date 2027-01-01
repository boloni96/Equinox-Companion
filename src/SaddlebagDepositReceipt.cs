namespace EquinoxCompanion;
internal sealed class SaddlebagDepositReceipt(long bagsBefore,long saddleBefore,int maximum)
{
    internal enum Result { Waiting, Settled, Reverted, Unchanged, Unconfirmed }
    private DateTimeOffset? stableAt;
    private DateTimeOffset? unchangedAt;
    private bool packingChanged;
    private int seenQuantity;
    internal int Quantity=>seenQuantity;
    internal long BagsBefore=>bagsBefore;
    internal long SaddleBefore=>saddleBefore;

    // Only optional packing can abandon a confirmed no-op. A single changed
    // observation rules that out, even if the original counts reappear.
    internal Result ObservePacking(long bags,long saddle,bool sameSlots,bool clear,
        DateTimeOffset now,DateTimeOffset deadline)
    {
        var receipt=Observe(bags,saddle,now);
        if(receipt!=Result.Waiting)return receipt;
        packingChanged|=bags!=bagsBefore || saddle!=saddleBefore || !sameSlots;
        if(now<deadline)return Result.Waiting;
        if(now>deadline.AddSeconds(2))return Result.Unconfirmed;
        if(packingChanged || !clear)
        {
            unchangedAt=null;
            return Result.Waiting;
        }
        unchangedAt??=now;
        return now-unchangedAt.Value>=TimeSpan.FromMilliseconds(500)?Result.Unchanged:Result.Waiting;
    }

    // On a fast first poll the client may still be applying only part of
    // a transfer. Only start counting early samples for a full withdrawal.
    internal Result ObserveRemoval(long store,long inventory,DateTimeOffset now,DateTimeOffset submitted)
    {
        if(!stableAt.HasValue && now-submitted<TimeSpan.FromMilliseconds(750) &&
            (bagsBefore-store!=maximum || inventory-saddleBefore!=maximum))return Result.Waiting;
        return Observe(store,inventory,now);
    }

    internal Result Observe(long bags,long saddle,DateTimeOffset now)
    {
        var removed=bagsBefore-bags;var added=saddle-saddleBefore;
        if(removed<=0||removed!=added||removed>maximum){
            if(stableAt.HasValue)return Result.Reverted;
            return Result.Waiting;
        }
        if(seenQuantity>removed)return Result.Reverted;
        if(seenQuantity!=(int)removed){seenQuantity=(int)removed;stableAt=now;return Result.Waiting;}
        return stableAt.HasValue&&now>stableAt.Value?Result.Settled:Result.Waiting;
    }
}
