namespace EquinoxCompanion;
internal sealed class ChestSnapshotGate
{
    private (ulong Character,ulong Company,uint World,uint Page) identity;
    private ChestStack[]? sample;
    private DateTimeOffset since, lastSample, nextRecord;
    private ChestMove? confirmed;
    private bool stable, quick;
    internal void Reset()
    {
        sample=null;since=lastSample=nextRecord=default;
        confirmed=null;stable=quick=false;
    }

    // Only collection calls this, after both the transfer receipt and the
    // independent character inventory count agree. It cannot authorize a move.
    internal void AfterWithdrawal(ChestMove move)
    {
        if (!stable || confirmed != null || move.Source.Container != identity.Page ||
            move.Quantity <= 0 || move.Quantity > move.Source.Quantity ||
            move.Source.Container is not (4000 or 4001 or 4100 or 4101 or >= 20000 and <= 20004 or 22001) ||
            (move.Source.Container == 22001 ? move.Destination.Container != 2001 : move.Destination.Container > 3))
        {
            Reset();
            return;
        }
        confirmed=move;
        stable=false;
    }

    private static bool OnlyExpectedChange(ChestStack[] before,ChestStack[] after,ChestMove move)
    {
        var source=move.Source;
        int index=source.Slot;
        if(before.Length!=after.Length || (uint)index>=(uint)before.Length || before[index]!=source)return false;
        for(int i=0;i<before.Length;i++)
            if(i!=index && before[i]!=after[i])return false;
        var actual=after[index];
        int left=source.Quantity-move.Quantity;
        if(left==0 && source.Container!=22001)
            return actual.Container==source.Container && actual.Slot==index && actual.Item==0 && actual.Quantity==0;
        return actual==(source with {Quantity=left});
    }
    internal bool Observe(ulong character,ulong company,uint world,uint page,ChestStack[] slots,DateTimeOffset now)
    {
        var current=(character,company,world,page);
        lastSample=now;
        if(confirmed!=null||sample==null||identity!=current||!sample.AsSpan().SequenceEqual(slots)){
            // A changed neighbour, stale first read, different owner/page or
            // changed permissions all revert to the full initial settling time.
            quick=confirmed!=null && sample!=null && identity==current && OnlyExpectedChange(sample,slots,confirmed);
            confirmed=null;stable=false;
            identity=current;sample=slots.ToArray();since=now;return false;
        }
        stable=now-since>=TimeSpan.FromMilliseconds(quick ? 200 : 750);
        return stable;
    }

    // The caller has verified the tab and its inventory. Only throttle the
    // current unchanged page. A temporarily unavailable actor can retry.
    internal bool BeginRecord(bool sync,bool unchanged,bool reportAccess,DateTimeOffset now)
    {
        if(!sync){nextRecord=default;return false;}
        if(unchanged && !reportAccess && now<nextRecord)return false;
        nextRecord=now.AddSeconds(1);
        return true;
    }

    // Access is reported for the whole FC, but freshness belongs to each
    // actor and tab. The previous observation must match that exact key.
    internal bool ForceRecord(string key,DateTimeOffset? last,bool reportAccess,DateTimeOffset now)
    {
        var interval=StorageCaptureGate.RefreshInterval(key);
        bool refresh=reportAccess || last==null || now-last.Value>=interval;
        nextRecord=(refresh?now:last.GetValueOrDefault())+interval;
        return refresh;
    }

    // Permissions may include item tabs the FC chest does not display. Require a
    // live, settled sibling page before treating an absent control as unavailable.
    internal bool CanSkipMissingTab(ulong character, ulong company, uint world, uint requested,
        DateTimeOffset missingSince, DateTimeOffset now) =>
        sample != null && identity.Character == character && identity.Company == company && identity.World == world &&
        requested is >= 20000 and <= 20004 && identity.Page is >= 20000 and <= 20004 && identity.Page != requested &&
        missingSince != default && now - missingSince >= TimeSpan.FromSeconds(2) &&
        now - since >= TimeSpan.FromSeconds(2) && now - lastSample <= TimeSpan.FromMilliseconds(500);
}
