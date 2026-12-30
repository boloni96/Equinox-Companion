using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;

internal static class VentureFallback935Tests
{
    private sealed class FakeMarket(long time):HttpMessageHandler
    {
        public bool Wrong;
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            var uri=request.RequestUri!;
            bool high=uri.Query.Contains("hq=true");
            if(!high && !uri.Query.Contains("hq=false") || !uri.AbsolutePath.EndsWith("/101"))throw new InvalidOperationException("Wrong query");
            Calls++;
            object Offer(long price,bool hq=false,bool mannequin=false,int[]? melds=null,long? stamp=null)=>new{
                pricePerUnit=price,quantity=1,hq,onMannequin=mannequin,materia=melds??[],worldID=99,worldName="Test World",lastReviewTime=stamp??time};
            var body=new{itemID=Wrong && uri.AbsolutePath.Contains("Japan")?102:101,
                listings=high ? new[]{Offer(48000,true)} : new[]{Offer(12,true),Offer(13,mannequin:true),Offer(14,melds:[10]),Offer(15,stamp:time-3700),
                    Offer(16,stamp:time+3600),Offer(38000),Offer(32000)}};
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(body))});
        }
    }
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label){
            if(!ok)throw new InvalidOperationException("Venture fallback · "+label);
            checks++;
        }
        const uint home=53,id=101;
        const ulong owner=12345;
        const int limit=25000;
        var now=DateTimeOffset.UtcNow;
        var opened=now.AddSeconds(-5);
        var stamp=new SupplyStamp(101,3200,2,now.ToUnixTimeSeconds(),true,"Test");
        var piece=new SupplyPiece(id,3200,2,"Insufficient home market data",stamp,true){PriceCandidate=true};
        var cfg=new SupplySettings(Enabled:true,Buy:true,Deliver:true,SaleLimit:limit,ArmouryRewards:true){ListRewards=true};
        var market=new VentureMarket();
        var check=market.Begin(owner,home,[piece],now)!;
        bool Can(SupplyPiece p)=>VentureRewardPolicy.CanInspect(p,piece,cfg,market,check,owner,home,now);
        Check(!Can(piece),"wait for home quote");
        market.Cancel();
        Check(!Can(piece) && !check.Tracks(owner,home,piece),"cancellation cannot enter seller");
        check=market.Begin(owner,home,[piece],now)!;
        using var search=new MarketSearch(new FakeMarket(now.ToUnixTimeSeconds()));
        market.Tick(search,owner,home,now.AddSeconds(16));
        Check(Can(piece) && !check.Includes(owner,home,piece) && !check.Tracks(owner+1,home,piece) &&
            !check.Tracks(owner,54,piece),"timeout permits live check only");
        Check(!Can(piece with{PriceCandidate=false}) && !Can(piece with{Receipt=null}) &&
            !Can(piece with{StoreReward=true}) && !Can(piece with{Block=""}) &&
            !VentureRewardPolicy.CanCompare(piece,cfg with{SaleLimit=0},market,home,now),"permissions and first copies");
        var relocated=stamp with{Bag=1,Slot=8};
        var bag=piece with{Bag=1,Slot=8,Receipt=relocated};
        Check(Can(bag) && !Can(bag with{Receipt=relocated with{At=stamp.At+1}}) &&
            !VentureRewardPolicy.CanInspect(bag,piece,cfg with{ArmouryRewards=false},market,check,owner,home,now),
            "verified transfer keeps original source permission");
        SupplyPiece[] batch=[piece];
        VentureRewardPolicy.MoveSelection(batch,piece,bag with{Receipt=relocated with{At=stamp.At+1}});
        Check(batch[0]==piece,"unrelated move rejected");
        VentureRewardPolicy.MoveSelection(batch,piece,bag);
        Check(batch[0]==bag,"manual batch follows the verified move");
        var rules=new SellerSettings{Enabled=true,UndercutGil=1,RoundTo=1};
        SellerSale Sale(int price)=>new(price,false,1,now.AddHours(-1));
        var cheap=new SellerComparison(id,home,now,true,[new(8,20000,false,1)],true,[Sale(23000),Sale(24000),Sale(25000)]);
        var empty=cheap with{Offers=[],History=[]};
        SellerDecision Decide(SellerComparison c)=>VentureRewardPolicy.Price(id,home,limit,c,new HashSet<ulong>(),rules,now,false);
        VentureMarket.BellPrice? Proof(SellerComparison c)=>VentureMarket.FromBell(owner,home,bag,limit,c,opened,now);
        Check(Decide(cheap with{Offers=[new(8,25002,false,1)]}).Price==25001 &&
            !Decide(cheap with{Offers=[new(8,25001,false,1)]}).CanApply &&
            Proof(cheap with{Offers=[new(8,25001,false,1)]})==null,"final price boundary never permits mistaken delivery");
        Check(Proof(cheap with{History=[]})==null && Proof(cheap with{HistoryComplete=false})==null &&
            Proof(cheap with{History=[Sale(25000),Sale(25000),Sale(25001),Sale(30000)]})==null &&
            Proof(cheap with{Offers=[new(8,4,true,1)]})==null && Proof(cheap with{Offers=[]})==null &&
            Proof(cheap with{At=opened.AddMinutes(-1)})==null && Proof(cheap with{WorldId=55})==null &&
            Proof(cheap with{ItemId=201})==null,"incomplete, stale, different or expensive comparison held");
        var proof=Proof(cheap)!;
        Check(!market.Record(proof,owner+1,home,bag,limit,now) && !market.Record(proof,owner,home,piece,limit,now) &&
            !market.Record(proof,owner,home,bag,limit,now.AddMinutes(16)) &&
            market.Record(proof,owner,home,bag,limit,now),"same reward and owner only");
        var cleared=bag with{Block=""};
        var evidence=new Dictionary<SupplyStamp,VentureMarket.BellPrice>{{relocated,proof}};
        var approved=market.Begin(owner,home,[cleared],now,evidence)!;
        Check(approved.Done && market.Within(home,id,limit,now) && !Can(bag) &&
            VentureMarket.Approve([cleared],null,approved,owner,home).Length==1 &&
            VentureMarket.Approve([cleared],null,approved,owner,54).Length==0,"one-session low live quote");
        Check(!market.Begin(owner,home,[cleared],now)!.Done,"cached quote by itself is insufficient");
        bool May(SellerComparison c,MarketSearch.LootPrices? q=null){
            VentureRewardPolicy.Price(id,home,limit,c,new HashSet<ulong>(),rules,now,false,out int? price);
            return VentureRewardPolicy.NeedsReference(id,home,limit,c,opened,rules,now,false,price,q);
        }
        Check(May(empty) && !May(empty with{Complete=false}) && !May(empty with{At=opened.AddSeconds(-1)}) &&
            !May(empty with{WorldId=99}) && !May(empty with{Error="game error"}) &&
            !May(cheap with{History=[]}) && !May(empty with{History=cheap.History}) &&
            !May(empty,new(id,0,0,20000,"Test",now)),"no bypass for a low home price or broken capture");
        var server=new FakeMarket(now.ToUnixTimeSeconds());
        using var client=new MarketSearch(server);
        var result=client.VentureListings(id,CancellationToken.None).GetAwaiter().GetResult();
        var end=DateTimeOffset.UtcNow;
        SellerDecision Reference(MarketResult r)=>VentureRewardPolicy.ReferencePrice(id,home,limit,r,now,rules,end);
        Check(server.Calls==8 && result.Listings.Length==20 && result.Listings.Count(x=>x.Hq)==4 && Reference(result).Price==31999 &&
            Reference(result).Reason.Contains("Test World"),"cheapest recent NQ plain listing across four regions");
        var row=result.Listings.First();
        Check(!Reference(result with{PlainItem=102}).CanApply && !Reference(result with{Listings=[]}).CanApply &&
            !Reference(result with{FetchedAt=now.AddMinutes(-2)}).CanApply &&
            !Reference(result with{Listings=[row with{Price=25001,Reviewed=now.ToUnixTimeSeconds()}]}).CanApply &&
            !Reference(result with{Listings=[row with{Price=31000,WorldId=home,Reviewed=now.ToUnixTimeSeconds()}]}).CanApply,
            "reference item, age, world and final ceiling");
        rules.MinimumPrices[id]=35000;
        Check(Reference(result).Price==35000 && !Reference(result with{Listings=[row with{Price=20000,Reviewed=now.ToUnixTimeSeconds()}]}).CanApply,
            "minimum cannot promote a cheap reference");
        rules.ExcludedItems.Add(id);
        Check(!Reference(result).CanApply && !May(empty),"seller exclusions");
        rules.ExcludedItems.Clear();
        server.Wrong=true;
        var partial=client.VentureListings(id,CancellationToken.None).GetAwaiter().GetResult();
        end=DateTimeOffset.UtcNow;
        Check(partial.FailedRegions.SequenceEqual(["Japan"]) && !Reference(partial).CanApply,"incomplete region or mismatched response");
        Console.WriteLine($"PASS 935 venture fallback · {checks} checks · live retainer, Where Is Cheap and Expert Delivery");
    }
}
