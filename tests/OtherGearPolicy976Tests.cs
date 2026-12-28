using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Policy=EquinoxCompanion.VentureRewardPolicy;
using Slots=System.Collections.Generic.Dictionary<(int Bag,int Slot),uint>;
using Use=EquinoxCompanion.VentureRewardPolicy.ReferenceUse;

internal static class OtherGearPolicy976Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Other gear · "+why);
            checks++;
        }

        const uint item=35061,home=410;
        const int limit=25000;
        var now=DateTimeOffset.FromUnixTimeSeconds(1798470000);
        var opened=now.AddSeconds(-10);
        var hq=new SupplyPiece(item,3500,1,"",null,true){Rarity=2,OtherHq=true,OtherPostable=true,PriceCandidate=true};
        var nq=hq with{OtherHq=false};
        var bag=nq with{Id=item+1,Bag=0,Slot=2};
        var stamp=new SupplyStamp(item,hq.Bag,hq.Slot,now.ToUnixTimeSeconds(),true,"Scout");
        var reward=nq with{Receipt=stamp};
        var cfg=new SupplySettings(Enabled:true,Deliver:true,BagGear:true,SaleLimit:limit,ArmouryRewards:true)
            {ListRewards=true,ManualArmoury=true};
        Check(Policy.OtherBatch([hq,bag]) && !Policy.OtherBatch([]) && !Policy.OtherBatch(null),
            "reviewed inventory and Armoury pieces only");
        Check(!Policy.OtherBatch([hq,nq with{Slot=2}]) && !Policy.OtherBatch([hq,hq with{Id=item+1}]),
            "no duplicate item IDs across qualities or two selections for one slot");
        Check(reward.Verified && Policy.Candidate(reward,cfg) && !reward.OtherTradable &&
            !Policy.OtherBatch([bag,reward]) && !(nq with{Receipt=stamp with{Retired=true}}).CanPostOther,
            "verified and expired venture receipts cannot join an Other batch");
        Check(hq.OtherTradable && !(hq with{OtherPostable=false}).CanPostOther &&
            !(hq with{Market=false}).CanPostOther && !(hq with{Rarity=4}).CanPostOther &&
            !(hq with{StoreReward=true}).CanPostOther && !(hq with{Id=1665}).CanPostOther,
            "checking a price grants no permission to post protected gear");
        Check(!(bag with{Slot=35}).CanPostOther && !(bag with{Bag=4}).CanPostOther &&
            !(hq with{Slot=100}).CanPostOther && !(hq with{Slot=-1}).CanPostOther,
            "reject locations outside inventory and Armoury bounds");
        Check(!hq.Verified && !hq.Automatic && !Policy.Candidate(hq,cfg,hq) && !Policy.InRun(hq,[hq]) &&
            !Policy.AfterListing(hq,[hq],new Dictionary<SupplyStamp,VentureMarket.BellPrice>()) &&
            VentureMarket.Candidates([hq],limit,null).Length==0,
            "selecting Other gear never authorizes automated sales or delivery");
        Check(Policy.OtherMatches(hq,hq,null) && !Policy.OtherMatches(nq,hq,null) &&
            !Policy.OtherMatches(hq with{OtherPostable=false},hq,null) && !Policy.OtherMatches(reward,nq,null),
            "fresh scan rechecks quality, protection and origin");

        var rules=new SellerSettings{Enabled=true,UndercutGil=1,RoundTo=1};
        var worlds=new Dictionary<uint,string>{{home,"Rafflesia"},{411,"Seraph"},{412,"Halicarnassus"}};
        var local=new MarketListing("Dynamis",home,worlds[home],true,57000,1,"",now.ToUnixTimeSeconds());
        var normal=local with{Hq=false,Price=31000};
        var second=local with{WorldId=411,World=worlds[411],Price=42000};
        var cheapest=local with{WorldId=412,World=worlds[412],Price=39000};
        MarketResult Data(params MarketListing[] listings)=>new(listings,[],now){PlainItem=item};
        MarketListing? Ask(MarketResult data,bool high=true)=>Policy.OtherAsk(data,item,home,high,worlds,now);
        SellerDecision Price(SupplyPiece piece,MarketResult data,int threshold=limit)=>
            Policy.OtherReference(piece,home,threshold,data,worlds,opened,rules,now);
        var combined=Data(second,normal,cheapest,local,local with{Price=60000});
        Check(Ask(combined)==local && Ask(combined,false)==normal &&
            Price(hq,combined).Price==56999 && Price(nq,combined).Price==30999,
            "a matching home listing takes priority over cheaper DC listings");
        var dc=Data(second,normal,cheapest);
        Check(Ask(dc)==cheapest && Price(hq,dc).Price==38999 && Price(nq,dc).Price==30999,
            "an NQ home listing cannot displace the cheapest matching HQ listing in the DC");
        Check(!Price(nq,Data(cheapest)).CanApply && !Price(hq,Data(normal)).CanApply,
            "no cross-quality fallback in either direction");
        Check(!Price(hq,Data(local with{Price=limit},second)).CanApply &&
            !Price(hq,Data(second with{Price=limit+1})).CanApply &&
            Price(hq,Data(second with{Price=limit+2})).Price==limit+1 && !Price(hq,dc,0).CanApply,
            "both the ask and adjusted price must exceed the enabled threshold");
        rules.MinimumPrices[item]=50000;
        Check(Price(hq,dc).Price==50000 && !Price(hq,Data(local with{Price=limit-1})).CanApply,
            "honor the Seller minimum without promoting a low home ask");
        rules.MinimumPrices.Clear();
        rules.ExcludedItems.Add(item);
        Check(!Price(hq,combined).CanApply,"a new Seller exclusion blocks submission");
        rules.ExcludedItems.Clear();
        rules.Enabled=false;
        Check(!Price(hq,dc).CanApply,"disabled Seller blocks submission");
        rules.Enabled=true;
        Check(!Price(reward,combined).CanApply && !Price(hq with{OtherPostable=false},combined).CanApply,
            "a fresh quote cannot override receipt or protection checks");
        Check(Ask(Data(local with{WorldId=413},second with{World=worlds[home]}))==null &&
            Policy.OtherAsk(dc,item,413,true,worlds,now)==null && Ask(dc with{PlainItem=item+1})==null &&
            Ask(dc with{FailedRegions=["Dynamis"]})==null,"reject unknown worlds, mismatched names, wrong items and partial results");
        Check(Ask(Data(local with{Quantity=2},second with{Reviewed=now.AddSeconds(1).ToUnixTimeSeconds()},
            cheapest with{Reviewed=now.AddHours(-2).ToUnixTimeSeconds()}))==null,
            "only fresh, single-item listings qualify");
        Check(Ask(dc with{FetchedAt=now.AddMinutes(-16)})==null && Ask(dc with{FetchedAt=now.AddSeconds(1)})==null &&
            Ask(dc with{FetchedAt=opened.AddSeconds(-1)})==cheapest && !Price(hq,dc with{FetchedAt=opened.AddSeconds(-1)}).CanApply &&
            !Policy.OtherReference(hq,home,limit,dc with{FetchedAt=now.AddSeconds(-61)},worlds,now.AddMinutes(-2),rules,now).CanApply,
            "a display quote can outlive the current posting request but cannot authorize a listing");

        var live=new SellerComparison(item,home,now,true,[new(4,57000,true,1),new(5,31000,false,1)],true,[]);
        SellerDecision Live(bool high)=>Policy.Price(item,home,limit,live,new HashSet<ulong>(),rules,now,false,out _,high);
        Use Plan(SellerComparison prices,bool high)=>Policy.ReferencePlan(item,home,limit,prices,null,
            opened,rules,now,false,null,null,hq:high);
        Check(Live(true).Price==56999 && Live(false).Price==30999,"the bell comparison uses the selected quality");
        var low=live with{Offers=[new(4,limit+1,true,1)]};
        Check(!Policy.Price(item,home,limit,low,new HashSet<ulong>(),rules,now,false,out var adjusted,true).CanApply &&
            adjusted==limit && Plan(low,true)==Use.None && Plan(low,false)==Use.Listing,
            "a low same-quality home comparison blocks fallback, an unmatched quality permits it");
        Check(Plan(live with{Complete=false},true)==Use.None && Plan(live with{At=opened.AddSeconds(-1)},true)==Use.None,
            "partial or old bell responses cannot trigger a DC sale");
        rules.MinimumPrices[item]=50000;
        Check(!Policy.Price(item,home,limit,live with{Offers=[new(4,limit,true,1)]},new HashSet<ulong>(),rules,
            now,false,out _,true,true).CanApply && Policy.Price(item,home,limit,live,new HashSet<ulong>(),rules,
            now,false,out _,false,true).Price==50000,"a minimum cannot promote a low live ask in manual posting");
        rules.MinimumPrices.Clear();
        var capture=new SellerComparisonCapture();
        capture.Begin(item,home,true,opened);
        capture.Response(item,0,1879048195,now);
        Check(Policy.Unavailable(capture,item,home,opened,now,true)!=null &&
            Policy.Unavailable(capture,item,home,opened,now)==null,"failed HQ requests grant no NQ fallback");

        var source=(hq.Bag,hq.Slot);
        var target=(Bag:3,Slot:34);
        var before=new Slots{[source]=item,[target]=0,[(0,0)]=0,[(0,2)]=bag.Id};
        var staged=new Slots(before){[source]=0,[target]=item};
        var sent=hq with{Bag=target.Bag,Slot=target.Slot};
        Check(Policy.ReturnedToInventory(hq,before,staged,true)==target &&
            Policy.ReturnedToInventory(hq,before,staged)==null && Policy.ReturnedToInventory(reward,before,staged,true)==null,
            "the Armoury transfer requires the correct sale mode");
        Check(Policy.ReturnedToInventory(hq,before,new Slots(staged){[(0,0)]=item},true)==null &&
            Policy.ReturnedToInventory(hq,before,new Slots(staged){[(0,2)]=0},true)==null,
            "a duplicate or unrelated inventory change prevents matching");
        Check(Policy.OtherMatches(sent,hq,sent) && !Policy.OtherMatches(sent,hq,null) &&
            !Policy.OtherMatches(sent,nq,sent) && !Policy.OtherMatches(sent with{OtherHq=false},hq,sent) &&
            !Policy.OtherMatches(sent with{Slot=1},hq,sent) && !Policy.OtherMatches(sent,hq with{Bag=1},sent),
            "only the confirmed destination retains the original Armoury selection and quality");

        var gone=new Slots(staged){[target]=0};
        var cap=new MarketStock(1,bag.Id,"Cap",false,1,27000,now,Materia:"");
        var listing=new MarketStock(5,item,"Spear",true,1,56999,now,Materia:"");
        var normalListing=listing with{Hq=false};
        bool Listed(SupplyPiece piece,MarketStock first,MarketStock reopened,Slots inventory)=>
            Policy.ListingConfirmed([cap],[cap,first],[cap,reopened],piece,listing.Price,inventory,true);
        Check(Listed(sent,listing,listing,gone) && Listed(sent with{OtherHq=false},normalListing,normalListing,gone),
            "HQ and NQ each confirm with their exact reopened listing");
        Check(!Listed(sent,normalListing,normalListing,gone) && !Listed(sent,listing,normalListing,gone) &&
            !Listed(sent with{OtherHq=false},listing,listing,gone),
            "the opposite quality cannot confirm an observed or reopened sale");
        Check(!Listed(sent,listing,listing,staged) && !Listed(sent,listing,listing,before) &&
            !Listed(sent,listing,listing with{Price=57000},gone) &&
            !Policy.ListingConfirmed([cap],null,[cap,listing],sent,listing.Price,gone,true),
            "a returned item, missing observation or changed listing is unresolved");
        Check(!Policy.ListingConfirmed([cap],[cap,normalListing],[cap,normalListing],sent with{OtherHq=false},listing.Price,gone),
            "the verified reward path never accepts an unverified manual listing");
        Console.WriteLine($"PASS 976 other gear policy · {checks} selection, pricing, transfer and listing checks");
    }
}
