using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;

internal static class VentureMarket1012Tests
{
    private sealed class Feed : HttpMessageHandler
    {
        internal required Func<Uri,HttpResponseMessage> Reply;
        internal readonly List<Uri> Requests=[];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            var uri=request.RequestUri!;
            Requests.Add(uri);
            return Task.FromResult(Reply(uri));
        }
    }

    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Venture market · "+label);
            checks++;
        }
        var now=DateTimeOffset.UtcNow;
        var row=new{itemID=101,worldID=11,pricePerUnit=49000,quantity=1,hq=false,onMannequin=false,
            materia=Array.Empty<int>(),lastReviewTime=now.AddMinutes(-5).ToUnixTimeSeconds()};
        string Body(params object[] rows)=>JsonSerializer.Serialize(new{itemID=101,listings=rows,listingsCount=rows.Length});
        var normal=Body(Enumerable.Repeat<object>(row,100).ToArray());
        var high=Body(row with{pricePerUnit=32000,hq=true});
        bool IsHigh(Uri uri)=>uri.Query.Contains("hq=true");
        DateTimeOffset? startedHigh=null;
        HttpResponseMessage Ok(string body)=>new(HttpStatusCode.OK){Content=new StringContent(body)};
        HttpResponseMessage Reply(Uri uri)
        {
            if(!IsHigh(uri))return Ok(normal);
            startedHigh??=DateTimeOffset.UtcNow;
            return Ok(high);
        }
        var feed=new Feed{Reply=Reply};
        using var market=new MarketSearch(feed);
        int regions=MarketSearch.Regions.Length;
        MarketResult Read(CancellationToken token=default)=>market.VentureListings(101,token).GetAwaiter().GetResult();
        var result=Read();
        Check(feed.Requests.Count==regions*2 && feed.Requests.All(x=>x.Query.Contains("listings=100")) &&
            feed.Requests.Take(regions).All(x=>x.Query.Contains("hq=false")) && feed.Requests.Skip(regions).All(IsHigh),
            "each quality gets a full regional page, NQ first");
        Check(result.PlainItem==101 && result.FailedRegions.Length==0 && result.FetchedAt>=now && result.FetchedAt<=startedHigh &&
            result.RecentSingles(false,DateTimeOffset.UtcNow).Count()==100*regions &&
            result.RecentSingles(true,DateTimeOffset.UtcNow).Count()==regions &&
            result.Listings[0] is {Hq:true,Price:32000},"both qualities survive the cap with the original NQ timestamp");

        feed.Requests.Clear();
        feed.Reply=uri=>Ok(Body(row with{pricePerUnit=31000}));
        var fresh=market.VentureNqListings(101,CancellationToken.None).GetAwaiter().GetResult();
        Check(feed.Requests.Count==regions && !feed.Requests.Any(IsHigh) &&
            fresh.Listings.Length==regions && fresh.Listings.All(x=>!x.Hq && x.Price==31000),
            "live HQ needs only an uncached NQ lookup");

        foreach(var bad in new[]{
            "{", """{"itemID":101,"listings":[],"hasData":false}""",
            """{"itemID":101,"listings":[],"listingsCount":1}""",
            """{"itemID":101,"listings":[],"regionName":"Europe"}""",
            Body(row with{itemID=102}),Body(row with{worldID=0}),Body(row with{pricePerUnit=0}),
            Body(row with{lastReviewTime=0}),Body(new{hq=false,worldID=11,pricePerUnit=49000,quantity=1})})
        {
            feed.Requests.Clear();
            feed.Reply=uri=>Ok(uri.AbsolutePath.Contains("/Japan/")?bad:Body());
            var failed=Read();
            Check(failed.FailedRegions.SequenceEqual(["Japan"]) && feed.Requests.Count==regions &&
                !feed.Requests.Any(IsHigh),"invalid NQ evidence cannot trigger HQ lookup");
        }
        feed.Reply=uri=>IsHigh(uri) && uri.AbsolutePath.Contains("/Europe/")
            ? new(HttpStatusCode.PartialContent){Content=new StringContent(high)} : Reply(uri);
        var partial=Read();
        Check(partial.FailedRegions.SequenceEqual(["Europe"]) && partial.Listings.Any(x=>!x.Hq),
            "partial HQ response leaves the combined search incomplete");

        using var stop=new CancellationTokenSource();
        feed.Requests.Clear();
        feed.Reply=uri=>{
            if(feed.Requests.Count==regions)stop.Cancel();
            return Ok(Body());
        };
        bool Cancelled()
        {
            try{Read(stop.Token);return false;}
            catch(OperationCanceledException){return true;}
        }
        Check(Cancelled() && !feed.Requests.Any(IsHigh),"cancellation prevents the HQ stage");
        feed.Requests.Clear();
        Check(Cancelled() && feed.Requests.Count==0,"pre-cancelled search sends no request");
        Console.WriteLine($"PASS 1012 venture market · {checks} search, quality, completeness and cancellation checks");
    }
}
