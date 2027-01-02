namespace EquinoxCompanion;

// A visible quantity editor is an unfinished offer, even if the provisional
// quantity happens to equal the request. Never advance until it has closed.
internal enum ItemOfferQuantityDecision { Wait, EnterQuantity, Complete, Reject }
internal static class ItemOfferQuantityPolicy
{
    internal static readonly TimeSpan OfferTimeout=TimeSpan.FromSeconds(8);

    internal static ItemOfferQuantityDecision Decide(long before,long observed,int requested,int available,
        bool selected,bool numericVisible,bool quantitySent,double elapsedMs,bool stableReceipt=false)
    {
        if(requested<=0||requested>available||before<0||observed<before||observed>before+available)
            return ItemOfferQuantityDecision.Reject;
        if(!selected)return observed==before?ItemOfferQuantityDecision.Wait:ItemOfferQuantityDecision.Reject;
        if(numericVisible)return quantitySent?ItemOfferQuantityDecision.Wait:ItemOfferQuantityDecision.EnterQuantity;
        // A stack initially adds one to the offer, sometimes several frames
        // before InputNumeric opens. This is not a quantity receipt. The
        // original per-item deadline keeps running while we wait for the UI.
        if(!quantitySent && available>1 && observed-before==1)return ItemOfferQuantityDecision.Wait;
        if(observed==before+requested)return elapsedMs>=800 || stableReceipt && (quantitySent || available==1)
            ?ItemOfferQuantityDecision.Complete:ItemOfferQuantityDecision.Wait;
        if(observed==before||elapsedMs<1500)return ItemOfferQuantityDecision.Wait;
        return ItemOfferQuantityDecision.Reject;
    }
}

// One instance per source slot. A reopen never resets the original deadline.
internal sealed class ItemOfferProgress
{
    private DateTimeOffset? missingSince,exactSince;
    private bool captured,dispatched;
    internal bool Reopened {get; private set;}
    internal void Captured()=>captured=true;
    internal void Dispatched()=>dispatched=true;
    internal void Interrupt(){missingSince=exactSince=null;}

    internal bool TryReopen(DateTimeOffset started,DateTimeOffset now,bool absent,bool untouched)
    {
        if(!captured || dispatched || Reopened || !absent || !untouched){
            missingSince=null;
            return false;
        }
        missingSince??=now;
        if(now-started<TimeSpan.FromMilliseconds(350) || now-missingSince.Value<TimeSpan.FromMilliseconds(150) ||
           now-started>=ItemOfferQuantityPolicy.OfferTimeout-TimeSpan.FromMilliseconds(1000))return false;
        Reopened=true;
        captured=false;
        Interrupt();
        return true;
    }

    internal bool StableReceipt(DateTimeOffset now,bool exact)
    {
        if(!dispatched || !exact){exactSince=null;return false;}
        exactSince??=now;
        return now-exactSince.Value>=TimeSpan.FromMilliseconds(100);
    }
}
