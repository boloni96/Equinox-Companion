using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class SellerEditor955Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int n=0;
        void Check(bool pass,string name)
        {
            if(!pass)throw new InvalidOperationException("Manual Seller 955 · "+name);
            n++;
        }
        var now=DateTimeOffset.UtcNow;
        var opened=now.AddSeconds(-10);
        var compared=now.AddSeconds(-2);
        const uint home=410;
        var settings=new SellerSettings{Enabled=true,PercentUndercut=true,UndercutPercent=1,RoundTo=1,
            UseHistory=true,HistoryDays=90,MinimumHistorySales=3,MaximumIncreasePercent=100,RaiseCompetitivePrices=true};
        var owned=new HashSet<ulong>();
        SellerComparison Sales(uint item,int price,int count=20)=>new(item,home,compared,true,[],true,
            Enumerable.Repeat(new SellerSale(price,false,1,now.AddDays(-1)),count).ToArray());
        MarketStock Piece(uint id,int initial)=>new(9,id,"Gear",false,1,initial,now,Materia:"");
        SellerDecision Suggest(MarketStock item,SellerComparison? result,bool listed=false)=>
            SellerEditorPricing.Suggest(item,listed,home,result,owned,settings,now,false);
        foreach(var (id,initial,price) in new (uint,int,int)[]{(35061,650,18600),(37815,296,30000),(42886,709,28708),(39653,650,22222)})
        {
            var piece=Piece(id,initial);
            var sales=Sales(id,price);
            Check(Suggest(piece,sales).Price==price,"new item uses sale history");
            Check(!Suggest(piece,sales,true).CanApply,"100% increase cap stays on existing listings");
        }
        var hat=Piece(9052,130);
        var quotes=Sales(hat.ItemId,6001) with{Offers=[new(8,6001,false,1),new(9,1000,true,1)]};
        Check(Suggest(hat,quotes).Price==5940 && !Suggest(hat,quotes,true).CanApply,"Kirimu Tricorne · live NQ undercut");
        var ring=Piece(29480,296);
        var one=Sales(ring.ItemId,10000,1);
        var capture=new SellerComparisonCapture();
        capture.Begin(ring.ItemId,home,false,compared);
        capture.Response(ring.ItemId,0,0,compared);
        capture.ReceiveHistory(ring.ItemId,one.History,now);
        bool Search(MarketStock item,SellerComparison? prices,bool existing=false)=>
            SellerEditorPricing.SearchNeeded(item,existing,home,settings,capture,opened,now,prices,Suggest(item,prices,existing),false);
        Check(Search(ring,one) && !Search(ring,one,true),"one sale and no local offers · suggestion for a new listing only");
        Check(!Search(ring,Sales(ring.ItemId,28000)) && !Search(ring,one with{Offers=[new(8,31000,false,1)]}),
            "reliable local history or current quote wins");
        Check(!Search(hat,one) && !Search(ring with{Quantity=2},one) && !Search(ring with{Materia="512"},one) &&
            !Search(ring,one with{Complete=false}),"reject mixed context, stacks, melds and partial comparisons");
        capture.Begin(ring.ItemId,home,false,compared);
        capture.Response(ring.ItemId,0,1879048195,now);
        Check(Search(ring,null),"empty game error");
        var offer=new MarketListing("Test",15,"Other",false,30000,1,"",now.ToUnixTimeSeconds());
        var other=new MarketResult([offer,offer with{Hq=true,Price=35000},offer with{Price=125,Reviewed=now.AddHours(-2).ToUnixTimeSeconds()},
            offer with{Quantity=10,Price=2000}],[],now){PlainItem=ring.ItemId};
        SellerDecision External(MarketStock item,MarketResult result)=>
            SellerEditorPricing.SuggestReference(item,settings,result,compared,now);
        Check(External(ring,other).Price==29700 && External(ring with{Hq=true},other).Price==34650,
            "same quality, recent, single and one percent undercut");
        Check(!External(ring,other with{FailedRegions=["Japan"]}).CanApply && !External(hat,other).CanApply &&
            !External(ring,other with{FetchedAt=opened}).CanApply,"outage, mismatched or stale results");
        settings.ExcludedItems.Add(ring.ItemId);
        Check(!Search(ring,one) && !External(ring,other).CanApply,"seller exclusions remain active");
        const string body="""
        {"itemID":29480,"listings":[
          {"worldID":15,"quantity":1,"pricePerUnit":30000,"hq":false,"onMannequin":false,"materia":[]},
          {"worldID":16,"quantity":1,"pricePerUnit":35000,"hq":true,"onMannequin":false,"materia":[]},
          {"worldID":17,"quantity":1,"pricePerUnit":12000,"hq":true,"onMannequin":false,"materia":[1]}]}
        """;
        Check(MarketSearch.Parse(body,"Test",plainItem:ring.ItemId).Single().WorldId==15 &&
            MarketSearch.Parse(body,"Test",plainItem:ring.ItemId,plainHq:true).Single().WorldId==16,
            "the strict listing parser matches quality and excludes materia");
        Console.WriteLine($"PASS 955 · {n} manual editor, existing price guard and Where Is Cheap checks");
    }
}
