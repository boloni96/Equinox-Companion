using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;

internal static class VentureMarket924Tests
{
    private sealed class FakeMarket : HttpMessageHandler
    {
        internal readonly List<string> Paths=[];
        internal readonly List<string> Queries=[];
        internal Func<uint[],HttpResponseMessage> Reply=null!;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            string path=request.RequestUri!.AbsolutePath;
            Paths.Add(path);
            Queries.Add(request.RequestUri!.Query);
            var ids=path.Split('/')[^1].Split(',').Select(uint.Parse).ToArray();
            return Task.FromResult(Reply(ids));
        }
    }

    private static void Test(bool pass,string label)
    {
        if(!pass)throw new InvalidOperationException("Venture market · "+label);
    }

    [ModuleInitializer] internal static void Run()
    {
        const uint home=53;
        const ulong owner=1001;
        const int limit=5000;
        var started=DateTimeOffset.UtcNow;
        var time=started.ToUnixTimeSeconds()-30;
        var server=new FakeMarket();
        using var client=new MarketSearch(server);
        var market=new VentureMarket();
        HttpResponseMessage Json(object body)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(body))};
        object Quote(uint id,int ask=4900,uint world=home,int[]? sales=null,bool hq=false)=>new{
            itemID=id,worldID=world,worldName="Test",listings=new[]{new{pricePerUnit=ask,hq}},
            recentHistory=(sales??[4000,5000,6000]).Select(n=>new{timestamp=time,pricePerUnit=n,hq})};
        SupplyPiece Gear(uint id,int slot=1)=>new(id,0,slot,"Home market price unverified",
            new(id,0,slot,time,true,"Test"),true){PriceCandidate=true};
        var first=Gear(101);
        var second=Gear(102,2);
        var bound=Gear(103,3) with{Market=false,PriceCandidate=false,Block=""};
        var protectedGear=Gear(104,4) with{PriceCandidate=false,Block="Protected in Organizer"};
        var plain=Gear(105,5) with{Receipt=null,Block=""};
        SupplyPiece[] all=[first,second,bound,protectedGear,plain];
        Test(VentureMarket.Candidates(all,0,null).Length==0 &&
            VentureMarket.Candidates(all,limit,null).SequenceEqual([first,second]) &&
            VentureMarket.Candidates(all,limit,[plain]).SequenceEqual([plain]),"only eligible drops or exact manual selection");
        Test(market.Due(home,first,started) && !market.Due(home,protectedGear,started),"unpriced reward can wake recovery");
        void Poll(DateTimeOffset now)
        {
            for(int i=0;i<200 && market.Pending!=null && market.Next<=now;i++)
                if(!market.Tick(client,owner,home,now))Thread.Sleep(1);
        }
        server.Reply=_=>Json(new{worldID=home,items=new Dictionary<uint,object>{
            [101]=Quote(101),[102]=Quote(102,5001),[105]=Quote(105)}});
        var check=market.Begin(owner,home,[first,second,first],started)!;
        Test(!check.Done && !check.Includes(owner,home,first),"pending is not approval");
        Poll(started);
        var now=started.AddSeconds(3);
        Test(check.Done && server.Paths.Single()=="/api/v2/53/101,102" && market.Get(home,105)==null,
            "only the requested home and exact distinct item IDs");
        SupplyPiece Live(SupplyPiece p)=>p with{Block=market.Block(home,p.Id,limit,now,p.Verified)};
        var ready=Live(first);
        Test(ready.Automatic && !Live(second).Automatic && market.Block(home,101,0,now)!="" &&
            market.Block(home,101,4999,now)!="" && market.Block(54,101,limit,now)!="" &&
            market.Block(home,101,limit,now.AddMinutes(16))!="" && !market.Due(home,first,now),
            "median, asking price, lower ceiling, wrong world and freshness");
        Test(VentureMarket.Approve([ready,Live(second),bound],null,check,owner,home).SequenceEqual([ready,bound]) &&
            VentureMarket.Approve([ready,bound],[ready],check,owner,home).SequenceEqual([ready]) &&
            !check.Includes(owner+1,home,ready) && !check.Includes(owner,54,ready) &&
            !check.Includes(owner,home,ready with{Slot=6}) &&
            !check.Includes(owner,home,ready with{Receipt=ready.Receipt! with{At=time+1}}),
            "unmarketable gear is independent, no expanded approval or changed receipt");
        server.Reply=_=>Json(new{items=new Dictionary<uint,object>{
            [101]=Quote(102),[102]=Quote(102,world:54),[103]=Quote(103,sales:[20,30]),
            [104]=Quote(104,sales:[4900,5000,5001,6000]),[105]=Quote(105),[107]=Quote(107,hq:true)}});
        var partial=market.Begin(owner,home,[first,second,Gear(103),Gear(104),Gear(105),Gear(106),Gear(107)],now)!;
        Test(market.Get(home,101)==null,"prior cheap quote invalidated before refresh");
        Poll(now);
        now=now.AddSeconds(3);
        Test(partial.Done && !partial.Includes(owner,home,first) && !partial.Includes(owner,home,second) &&
            !Live(Gear(103)).Automatic && !Live(Gear(104)).Automatic && Live(Gear(105)).Automatic &&
            !Live(Gear(106)).Automatic,"wrong item, world, insufficient sales, half-gil excess and missing quote");
        var hqOnly=Live(Gear(107));
        var cfg=new SupplySettings(Enabled:true,Deliver:true,SaleLimit:limit){ListRewards=true};
        Test(market.Get(home,107) is {Sales:3,HqSales:3,Asking:null,HqAsking:null} && !hqOnly.Automatic &&
            VentureMarket.Approve([hqOnly],null,partial,owner,home).Length==0 &&
            VentureRewardPolicy.CanInspect(hqOnly,Gear(107),cfg,market,partial,owner,home,now),
            "HQ history alone cannot replace an unverified listing");
        var normal=new{pricePerUnit=4900,hq=false,quantity=1,materia=Array.Empty<int>(),onMannequin=false,lastReviewTime=time};
        var high=normal with{pricePerUnit=4000,hq=true};
        object Mixed(uint item,params object[] listings)=>new{itemID=item,listings,
            recentHistory=new[]{4000,4500,5000,1}.Select(n=>new{timestamp=time,pricePerUnit=n,hq=n==1})};
        server.Reply=_=>Json(new{worldID=home,items=new Dictionary<uint,object>{
            [111]=Mixed(111,normal,high with{pricePerUnit=6000},high),
            [112]=Mixed(112,high with{pricePerUnit=5100},normal),
            [113]=Mixed(113,normal,high with{lastReviewTime=time-3700},high with{lastReviewTime=time+3600},
                high with{quantity=2},high with{onMannequin=true},high with{materia=new[]{1}},
                high with{pricePerUnit=0},new{hq=true,pricePerUnit=200}),
            [114]=Mixed(114,normal,high with{pricePerUnit=4900}),
            [115]=Mixed(115,high),[116]=Mixed(116,high,normal with{pricePerUnit=5100})}});
        int issued=server.Paths.Count;
        var mixed=market.Begin(owner,home,Enumerable.Range(111,6).Select(i=>Gear((uint)i)).ToArray(),now)!;
        Poll(now);
        now=now.AddSeconds(3);
        var eligible=Live(Gear(111));
        Test(mixed.Done && server.Paths.Count==issued+1 && !server.Queries.Last().Contains("hq=") &&
            server.Queries.Last().Contains("listings=10") &&
            market.Get(home,111) is {Asking:4900,HqAsking:4000,Sales:3,HqSales:0,Median:4500},
            "one mixed home page keeps the lowest HQ single separate from NQ asks and sales");
        Test(eligible.Automatic && market.Within(home,111,limit,now) &&
            !market.Above(home,111,limit,now) && VentureMarket.Approve([eligible],null,mixed,owner,home).Length==1 &&
            !VentureRewardPolicy.CanInspect(eligible,Gear(111),cfg,market,mixed,owner,home,now),
            "cheaper HQ preserves an eligible NQ delivery and skips the sale editor");
        Test(market.Get(home,112) is {HqAsking:5100} && market.Get(home,113) is {HqAsking:null} &&
            Live(Gear(112)).Automatic && Live(Gear(113)).Automatic && Live(Gear(114)).Automatic,
            "higher, stale, future, non-plain, invalid and tied HQ asks cannot veto NQ delivery");
        Test(market.Get(home,115) is {Asking:null,HqAsking:4000,EffectiveAsk:4000,Sales:3} && Live(Gear(115)).Automatic &&
            !market.Above(home,116,limit,now) && Live(Gear(116)).Automatic &&
            market.Get(home,116) is {Asking:5100,EffectiveAsk:4000} && !market.Within(home,115,3999,now),
            "three real NQ sales plus a low HQ price qualify missing and more expensive NQ cases");
        Test(!Live(Gear(115) with{Receipt=null}).CanDeliver && !Live(Gear(116) with{Receipt=null}).CanDeliver,
            "a different manual copy does not inherit the verified HQ price substitution");
        var nqSale=new{timestamp=time,pricePerUnit=4900,hq=false,quantity=1,onMannequin=false};
        var hqSale=nqSale with{hq=true,pricePerUnit=5000};
        object History(uint id,object listing,params object[] recentHistory)=>new{itemID=id,listings=new[]{listing},recentHistory};
        server.Reply=_=>Json(new{worldID=home,items=new Dictionary<uint,object>{
            [121]=History(121,normal,nqSale,nqSale with{pricePerUnit=5100},hqSale),
            [122]=History(122,high,hqSale,hqSale,hqSale),
            [123]=History(123,normal,nqSale,hqSale,hqSale with{pricePerUnit=5001},hqSale with{pricePerUnit=5100}),
            [124]=History(124,normal,nqSale,nqSale with{pricePerUnit=5100},nqSale with{pricePerUnit=5200},
                hqSale,hqSale,hqSale,hqSale),
            [125]=History(125,normal,nqSale,hqSale,hqSale with{timestamp=time-8*86400},hqSale with{timestamp=time+3600},
                hqSale with{quantity=0},hqSale with{pricePerUnit=0},hqSale with{onMannequin=true},
                new{timestamp=time,pricePerUnit=100},new{itemID=999, timestamp=time,pricePerUnit=100,hq=true}),
            [126]=History(126,high with{pricePerUnit=5001},hqSale,hqSale,hqSale)}});
        issued=server.Paths.Count;
        var history=market.Begin(owner,home,Enumerable.Range(121,6).Select(i=>Gear((uint)i)).ToArray(),now)!;
        Poll(now);
        now=now.AddSeconds(3);
        Test(history.Done && server.Paths.Count==issued+1 &&
            market.Get(home,121) is {Sales:3,HqSales:1,Median:5000,Asking:4900} && Live(Gear(121)).Automatic &&
            !Live(Gear(121) with{Receipt=null}).CanDeliver,
            "two NQ sales plus one HQ sale meet the ceiling for the verified reward only");
        Test(market.Get(home,122) is {Sales:3,HqSales:3,Median:5000,Asking:null,HqAsking:4000} &&
            VentureMarket.Approve([Live(Gear(122))],null,history,owner,home).Length==1 &&
            !market.Within(home,122,4999,now) && !Live(Gear(126)).Automatic,
            "HQ-only history needs sufficient sales and an eligible ask under the same ceiling");
        Test(market.Get(home,123) is {Sales:4,HqSales:3,Median:5001} && !Live(Gear(123)).Automatic,
            "the mixed median uses all valid sales and rounds a half-gil excess up");
        Test(market.Get(home,124) is {Sales:3,HqSales:0,Median:5100} && !Live(Gear(124)).Automatic,
            "three NQ sales take priority even when adding HQ would lower the median enough for GC");
        Test(market.Get(home,125) is {Sales:2,HqSales:1} && !Live(Gear(125)).Automatic,
            "invalid, stale, future, mannequin, unidentified and unrelated sales cannot fill a history gap");
        server.Reply=ids=>Json(new{worldID=home,items=ids.ToDictionary(id=>id,id=>Quote(id))});
        var pieces=Enumerable.Range(201,41).Select(i=>Gear((uint)i)).ToArray();
        var many=market.Begin(owner,home,pieces,now)!;
        Poll(now);
        Test(many.Offset==40 && !many.Done,"multiple batches wait for the market cooldown");
        now=now.AddSeconds(3);Poll(now);
        Test(many.Done && many.Received.Count==41 && server.Paths.Last()=="/api/v2/53/241","last item beyond the first 40");
        now=now.AddSeconds(3);
        var changed=market.Begin(owner,home,[first],now)!;
        market.Tick(client,owner,home,now);
        market.Tick(client,owner+1,home,now);
        Test(changed.Done && !changed.Includes(owner,home,first) && market.Get(home,101)==null,"owner changed in flight");
        var timeout=market.Begin(owner,home,[first],now)!;
        market.Tick(client,owner,home,now.AddSeconds(16));
        Test(timeout.Done && !timeout.Includes(owner,home,first),"timeout keeps gear");
        server.Reply=_=>new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {Headers={RetryAfter=new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(1))}};
        var failed=market.Begin(owner,home,[first],now)!;
        Poll(now);
        Test(failed.Done && market.Next>=now.AddMinutes(1) &&
            VentureMarket.Approve([ready,bound],null,failed,owner,home).SequenceEqual([bound]),
            "rate-limited delivery keeps market gear and allows verified unmarketable rewards");
        Console.WriteLine("PASS venture home market · exact item, world, receipt, limit, partial replies, batching and timeout");
    }
}
