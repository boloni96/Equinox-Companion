namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private string returnsPairing="";
    private string returnsNotice="Local returns";
    private string PairedReturnsStatus=>VoyagesPaired ? returnsNotice : "Local returns · Journal sync is off or unpaired";
    private long pairedReturnsRevision;
    private Task<VoyageReturnResult>? returnsExchange;
    private CancellationTokenSource? returnsStop;
    private VoyageReturnCache? pairedReturns;
    private DateTimeOffset returnsPoll,returnsLastAttempt,returnsWatching;
    private VoyageHaul? returnsLastLocal;
    private int returnsLocalCount;
    private bool returnsHadRoster;
    private bool returnsRetry;
    private sealed record VisibleReturns(long Revision,int Count,VoyageHaul? Last,DateOnly Day,bool Paired,VoyageHaul[] Rows);
    private VisibleReturns? visibleReturns;

    private VoyageHaul[] VisibleVoyageHauls()
    {
        var local=config.VoyageHauls;
        var last=local.LastOrDefault();
        bool paired=VoyagesPaired && config.PairingKey==returnsPairing;
        var day=DateOnly.FromDateTime(DateTime.Now);
        if(visibleReturns is {} current && current.Revision==pairedReturnsRevision &&
            current.Count==local.Count && ReferenceEquals(current.Last,last) &&
            current.Day==day && current.Paired==paired)return current.Rows;
        var rows=VoyageReturnSharing.Merge(paired ? pairedReturns?.Hauls??[] : [],local,DateTimeOffset.UtcNow);
        visibleReturns=new(pairedReturnsRevision,local.Count,last,day,paired,rows);
        return rows;
    }

    private void WatchVoyageReturns()
    {
        var now=DateTimeOffset.UtcNow;
        returnsWatching=now.AddSeconds(3);
        if(!returnsRetry && returnsPoll>now.AddSeconds(10))returnsPoll=returnsLastAttempt.AddSeconds(10);
    }

    private void RefreshVoyageReturns()
    {
        if(VoyagesPaired && returnsExchange==null)returnsPoll=default;
    }

    private void StopVoyageReturns()
    {
        returnsStop?.Cancel();
        returnsStop?.Dispose();
        returnsStop=null;
        if(returnsExchange is {} pending)
            _=pending.ContinueWith(t=>{_=t.Exception;},TaskContinuationOptions.OnlyOnFaulted);
        returnsExchange=null;
        pairedReturns=null;
        visibleReturns=null;
        returnsLastLocal=null;
        returnsLocalCount=0;
        returnsHadRoster=returnsRetry=false;
        returnsPoll=returnsLastAttempt=default;
        pairedReturnsRevision++;
    }

    private void UpdateVoyageReturns(DateTimeOffset now)
    {
        string key=VoyagesPaired ? config.PairingKey : "";
        if(key!=returnsPairing)
        {
            StopVoyageReturns();
            returnsPairing=key;
            returnsNotice=key.Length==0 ? "Local returns" : "Checking paired returns…";
        }
        if(key.Length==0 || returnsExchange is {IsCompleted:false})return;
        if(returnsExchange is {} done)
        {
            returnsExchange=null;
            returnsStop?.Dispose();
            returnsStop=null;
            if(!done.IsCompletedSuccessfully)
            {
                _=done.Exception;
                returnsNotice="Shared returns unavailable · retrying in one minute";
                returnsRetry=true;
                returnsPoll=now.AddMinutes(1);
                return;
            }
            var result=done.Result;
            if(!ReferenceEquals(pairedReturns,result.Cache))
            {
                pairedReturns=result.Cache;
                pairedReturnsRevision++;
            }
            returnsRetry=result.Error.Length>0;
            string source=result.Cache.Hauls.Length==0 ? "Local returns" : "Local and saved returns";
            returnsNotice=returnsRetry ? source+" · "+result.Error :
                result.More ? $"Syncing paired returns… {result.Cache.Hauls.Length:N0} received" :
                !returnsHadRoster ? "Waiting for Journal profiles to share local returns…" :
                $"Paired returns synced · {now.LocalDateTime:HH:mm:ss}";
            returnsPoll=now.AddSeconds(returnsRetry ? 60 : result.More ? 2 : now<returnsWatching ? 10 : 60);
        }

        // New receipts (including a correction with the same list size) do not
        // wait for the next background read. No per-frame scans or disk I/O.
        var hauls=config.VoyageHauls;
        if(now<returnsLastAttempt.AddSeconds(2))return;
        if(now<returnsPoll && (returnsRetry || (returnsLocalCount==hauls.Count &&
            ReferenceEquals(returnsLastLocal,hauls.LastOrDefault()) && returnsHadRoster==(config.SharedRoster!=null))))return;

        var roster=config.SharedRoster;
        var local=hauls.ToArray();
        var previous=pairedReturns;
        var directory=Pi.GetPluginConfigDirectory();
        returnsLastAttempt=now;
        returnsHadRoster=roster!=null;
        returnsLocalCount=local.Length;
        returnsLastLocal=local.LastOrDefault();
        returnsStop=new();
        var token=returnsStop.Token;
        var connection=sync;
        returnsExchange=Task.Run(()=>connection.SyncVoyageReturns(key,directory,previous,local,roster,now,token),token);
    }
}
