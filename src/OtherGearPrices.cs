namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Scope by the character's home world even when they are visiting another DC.
    // Only immutable world IDs and names travel to the HTTP worker.
    private (string Dc,IReadOnlyDictionary<uint,string> Worlds)? otherScope;
    private (string Dc,IReadOnlyDictionary<uint,string> Worlds)? OtherGearScope(uint home)
    {
        if(home==0)return null;
        if(otherScope is {} cached && cached.Worlds.ContainsKey(home))return cached;
        var dc=MarketDataCenter(home);
        if(string.IsNullOrWhiteSpace(dc) || dc=="Unknown")return null;
        var worlds=DataManager.GetExcelSheet<Lumina.Excel.Sheets.World>()
            .Where(w=>w.RowId!=0 && w.IsTravelWorld() && w.LogicalDc().Name.ToString()==dc)
            .ToDictionary(w=>w.RowId,w=>w.Name.ToString());
        if(!worlds.ContainsKey(home) || worlds.Values.Any(string.IsNullOrWhiteSpace))return null;
        otherScope=(dc,worlds);
        return otherScope;
    }

    private string OtherDcName=>Player.IsLoaded && Player.HomeWorld.RowId!=0 &&
        MarketDataCenter(Player.HomeWorld.RowId) is {Length:>0} dc && dc!="Unknown"?dc:"home DC";

    // Display only. No cached quote enters the GC price checks or authorizes a sale.
    private sealed record OtherQuote(MarketListing? Ask,string Text,DateTimeOffset Until);
    private readonly Dictionary<(uint Item,bool Hq),OtherQuote> otherQuotes=[];
    private ulong otherQuoteOwner;
    private uint otherQuoteHome;
    private sealed class OtherPriceRun(string dc,IReadOnlyDictionary<uint,string> worlds,
        (bool Hq,uint[] Items)[] batches)
    {
        internal readonly string Dc=dc;
        internal readonly IReadOnlyDictionary<uint,string> Worlds=worlds;
        internal readonly (bool Hq,uint[] Items)[] Batches=batches;
        internal readonly int Total=batches.Sum(x=>x.Items.Length);
        internal int Index,Checked,Priced,Failed;
        internal DateTimeOffset Next;
        internal CancellationTokenSource? Stop;
        internal Task<Dictionary<uint,MarketResult>>? Query;
    }
    private OtherPriceRun? otherPriceRun;
    private bool OtherPricesBusy=>otherPriceRun!=null;
    private string OtherPriceStatus {get;set;}="";
    private bool OtherQuoteOwnerMatches=>Player.IsLoaded && otherQuoteOwner!=0 &&
        Player.ContentId==otherQuoteOwner && Player.HomeWorld.RowId==otherQuoteHome;

    private OtherQuote? OtherQuoteFor(SupplyPiece piece)=>
        otherQuotes.Count>0 && piece.OtherTradable && OtherQuoteOwnerMatches?otherQuotes.GetValueOrDefault((piece.Id,piece.OtherHq)):null;
    private MarketListing? OtherAsk(SupplyPiece piece)=>
        OtherQuoteFor(piece) is {} quote && DateTimeOffset.UtcNow<quote.Until?quote.Ask:null;
    private string OtherPriceText(SupplyPiece piece)=>
        OtherQuoteFor(piece) is not {} quote?"":DateTimeOffset.UtcNow>=quote.Until?"Price expired · check again":quote.Text;

    private void CancelOtherPrices()
    {
        if(otherPriceRun is {} run)
        {
            run.Stop?.Cancel();
            run.Stop?.Dispose();
            if(run.Query is {} query)
                _=query.ContinueWith(t=>{_=t.Exception;},CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted,TaskScheduler.Default);
        }
        otherPriceRun=null;
        otherQuotes.Clear();
        otherQuoteOwner=0;otherQuoteHome=0;
        OtherPriceStatus="";
    }

    private void CheckOtherPrices(SupplyPiece[] pieces)
    {
        if(!OtherQuoteOwnerMatches)CancelOtherPrices();
        if(OtherPricesBusy || !Player.IsLoaded || Player.ContentId==0)return;
        uint home=Player.HomeWorld.RowId;
        if(OtherGearScope(home) is not {} scope)
        {OtherPriceStatus="Cannot verify the home data center.";return;}
        var batches=pieces.Where(p=>p.OtherTradable && p.Id!=0).GroupBy(p=>p.OtherHq)
            .SelectMany(g=>g.Select(p=>p.Id).Distinct().Chunk(20).Select(ids=>(Hq:g.Key,Items:ids))).ToArray();
        if(batches.Length==0){OtherPriceStatus="No marketable gear selected.";return;}
        otherQuoteOwner=Player.ContentId;
        otherQuoteHome=home;
        if(otherQuotes.Count>1000)otherQuotes.Clear();
        foreach(var batch in batches)
            foreach(uint id in batch.Items)otherQuotes.Remove((id,batch.Hq));
        otherPriceRun=new(scope.Dc,scope.Worlds,batches);
        OtherPriceStatus=$"{scope.Dc} · Checking 0/{otherPriceRun.Total}";
    }

    private void TickOtherPrices(DateTimeOffset now)
    {
        if(otherQuoteOwner==0)return;
        if(!OtherQuoteOwnerMatches){CancelOtherPrices();return;}
        if(otherPriceRun is not {} run || now<run.Next)return;
        var (hq,items)=run.Batches[run.Index];
        if(run.Query==null)
        {
            run.Stop=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var token=run.Stop.Token;
            run.Query=Task.Run(()=>marketSearch.GearListings(run.Dc,run.Worlds,items,hq,token,includeHqReference:true),token);
            return;
        }
        if(!run.Query.IsCompleted)return;
        // The worker may have finished between the frame timestamp and this read.
        now=DateTimeOffset.UtcNow;
        var results=run.Query.IsCompletedSuccessfully && run.Stop?.IsCancellationRequested==false?run.Query.Result:null;
        _=run.Query.Exception;
        run.Query=null;
        run.Stop?.Dispose();run.Stop=null;
        int failedBefore=run.Failed;
        foreach(uint id in items)
        {
            var key=(id,hq);
            run.Checked++;
            if(results==null || !results.TryGetValue(id,out var result) || result.PlainItem!=id ||
                result.FailedRegions.Length!=0 || result.FetchedAt>now)
            {
                otherQuotes[key]=new(null,"Price check unavailable",now.AddMinutes(1));
                run.Failed++;
                continue;
            }
            var ask=VentureRewardPolicy.OtherAsk(result,id,otherQuoteHome,hq,run.Worlds,now);
            var until=result.FetchedAt.AddMinutes(15);
            if(ask==null)
            {
                otherQuotes[key]=new(null,$"No recent matching listing on {run.Dc}",until);
                continue;
            }
            var expiry=DateTimeOffset.FromUnixTimeSeconds(ask.Reviewed).AddHours(1);
            var source=ask.WorldId==otherQuoteHome?"Home":run.Dc;
            var quality=hq?"HQ":ask.Hq?"HQ reference for NQ":"NQ";
            string text=$"{quality} · {source} · {run.Worlds[ask.WorldId]} · {ask.Price:N0} gil";
            otherQuotes[key]=new(ask,text,until<expiry?until:expiry);
            run.Priced++;
        }
        run.Index++;
        bool done=run.Index==run.Batches.Length;
        OtherPriceStatus=$"{run.Dc} · {(done?"Checked":"Checking")} {run.Checked}/{run.Total} · {run.Priced} priced"+
            (run.Checked>run.Priced+run.Failed?$" · {run.Checked-run.Priced-run.Failed} without a recent listing":"")+
            (run.Failed>0?$" · {run.Failed} unavailable":"");
        if(done)otherPriceRun=null;
        else run.Next=now.AddMilliseconds(run.Failed>failedBefore?2000:500);
    }
}
