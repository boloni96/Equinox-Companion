using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;

internal static class OtherMarket976Tests
{
    private sealed class Feed : HttpMessageHandler
    {
        internal string Body="";
        internal HttpStatusCode Status=HttpStatusCode.OK;
        internal readonly List<Uri> Requests=[];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(Status){Content=new StringContent(Body)});
        }
    }

    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool pass,string reason)
        {
            if(!pass)throw new InvalidOperationException("Other gear market · "+reason);
            checks++;
        }
        var feed=new Feed();
        using var market=new MarketSearch(feed);
        var worlds=new Dictionary<uint,string>{{1,"Home"},{2,"Other"}};
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var ask=new{worldID=1,worldName="Home",pricePerUnit=50000,quantity=1,hq=false,
            onMannequin=false,materia=Array.Empty<int>(),lastReviewTime=now-15};
        var other=ask with{worldID=2,worldName="Other",pricePerUnit=30000};
        object Item(uint id,params object[] listings)=>new{itemID=id,dcName="Dynamis",listings};
        Dictionary<uint,MarketResult> Read(object body,uint[] ids,bool hq=false)
        {
            feed.Body=JsonSerializer.Serialize(body);
            return market.GearListings("Dynamis",worlds,ids,hq,CancellationToken.None).GetAwaiter().GetResult();
        }
        var reply=Read(new{dcName="Dynamis",items=new Dictionary<uint,object>{
            [101]=Item(101,ask,other,ask with{hq=true,pricePerUnit=5},other with{onMannequin=true,pricePerUnit=1},
                other with{materia=new[]{1},pricePerUnit=2},other with{quantity=2,pricePerUnit=3},
                other with{lastReviewTime=now-3605,pricePerUnit=4},ask with{lastReviewTime=now+3600}),
            [102]=Item(102,other),[103]=Item(112,ask),[104]=Item(104,ask),[105]=Item(105,ask)},
            unresolvedItems=new[]{104}},[101,102,103,104,101]);
        Check(feed.Requests.Count==1 && feed.Requests[0].AbsolutePath=="/api/v2/Dynamis/101,102,103,104" &&
            feed.Requests[0].Query.Contains("hq=false"),"one DC request, distinct items, exact quality");
        Check(reply.Count==2 && reply[101].PlainItem==101 && reply[102].PlainItem==102 &&
            reply[102].Listings.Single().WorldId==2,"only requested, resolved and matching identities");
        Check(reply[101].Listings is [{Price:30000,World:"Other"},{Price:50000,World:"Home"}],
            "retain higher home alongside the cheapest fresh, plain DC single");
        var high=Read(Item(101,ask,other with{hq=true}),[101],true);
        Check(high[101].Listings is [{Hq:true,WorldId:2}] && feed.Requests.Last().Query.Contains("hq=true"),"single item HQ");
        Check(Read(Item(101,ask with{pricePerUnit=41000}),[101])[101].Listings.Single().Price==41000 &&
              feed.Requests.Count==3,"fresh read without reusing the previous result");
        var partial=Read(new{items=new Dictionary<uint,object>{
            [201]=Item(201,ask),[202]=Item(202,new{worldID=2,pricePerUnit=1},ask),
            [203]=Item(203,ask with{worldID=9},ask),[204]=Item(204,ask with{worldName="Other"}),
            [205]=Item(205,ask with{pricePerUnit=0}),[206]=Item(206,other with{pricePerUnit=1000000000}),
            [207]=new{itemID=207,dcName="Crystal",listings=new[]{ask}},
            [208]=new{itemID=208,listingsCount=2,listings=new[]{ask}}}},
            [201,202,203,204,205,206,207,208,209]);
        Check(partial.Count==1 && partial.ContainsKey(201),"malformed, missing and outside-DC items isolated");
        Check(Read(new{dcName="Crystal",items=new Dictionary<uint,object>{{101,Item(101,ask)}}},[101]).Count==0 &&
            Read(Item(101,ask),[101,102]).Count==0,"wrong root DC and unexpected single-item response");
        Check(Read(Item(101),[101])[101].Listings.Length==0,"valid empty list has no quote");
        feed.Status=HttpStatusCode.TooManyRequests;
        Check(Read(Item(101,ask),[101]).Count==0,"rate limit cannot produce a price");
        int issued=feed.Requests.Count;
        Check(Read(Item(101),[]).Count==0 && Read(Item(101),[0]).Count==0 &&
            Read(Item(101),Enumerable.Repeat(1u,21).ToArray()).Count==0 &&
            feed.Requests.Count==issued,"no empty, invalid or oversized requests");
        bool cancelled=false;
        try{market.GearListings("Dynamis",worlds,[101],false,new CancellationToken(true)).GetAwaiter().GetResult();}
        catch(OperationCanceledException){cancelled=true;}
        Check(cancelled && feed.Requests.Count==issued,"caller cancellation propagates without another request");
        feed.Status=HttpStatusCode.OK;
        feed.Body=JsonSerializer.Serialize(Item(101,ask with{hq=true},other));
        var mixed=market.GearListings("Dynamis",worlds,[101],false,CancellationToken.None,includeHqReference:true)
            .GetAwaiter().GetResult();
        Check(!feed.Requests.Last().Query.Contains("hq=") &&
            mixed[101].Listings is [{Hq:false,WorldId:2},{Hq:true,WorldId:1}],
            "NQ gear lookup keeps both qualities intact for home and DC ranking");
        feed.Body=JsonSerializer.Serialize(new{itemID=101,listings=new[]{ask with{hq=true}}});
        int start=feed.Requests.Count;
        var venture=market.VentureListings(101,CancellationToken.None).GetAwaiter().GetResult();
        int regions=MarketSearch.Regions.Length;
        Check(feed.Requests.Count==start+2*regions &&
            feed.Requests.Skip(start).Take(regions).All(x=>x.Query.Contains("hq=false")) &&
            feed.Requests.Skip(start+regions).All(x=>x.Query.Contains("hq=true")) &&
            venture.Listings.Length==regions && venture.Listings.All(x=>x.Hq && x.Price==50000),
            "complete empty NQ search retains HQ listings");
        feed.Status=HttpStatusCode.TooManyRequests;
        start=feed.Requests.Count;
        var failed=market.VentureListings(101,CancellationToken.None).GetAwaiter().GetResult();
        Check(failed.FailedRegions.Length==regions && feed.Requests.Count==start+regions,
            "failed NQ search never triggers an HQ fallback");
        Console.WriteLine($"PASS 976 other gear DC · {checks} scoped batch, identity and freshness checks");
    }
}
