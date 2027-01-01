namespace EquinoxCompanion;
internal sealed class ChestSnapshotGate
{
    private (ulong Character,ulong Company,uint World,uint Page) identity;
    private ChestStack[]? sample;
    private DateTimeOffset since, lastSample, nextRecord;
    internal void Reset(){sample=null;since=lastSample=nextRecord=default;}
    internal bool Observe(ulong character,ulong company,uint world,uint page,ChestStack[] slots,DateTimeOffset now)
    {
        var current=(character,company,world,page);
        lastSample=now;
        if(sample==null||identity!=current||!sample.AsSpan().SequenceEqual(slots)){
            identity=current;sample=slots.ToArray();since=now;return false;
        }
        return now-since>=TimeSpan.FromMilliseconds(750);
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
