using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Policy=EquinoxCompanion.VentureRewardPolicy;
using Use=EquinoxCompanion.VentureRewardPolicy.ReferenceUse;

internal static class VentureHistory1014Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("GC sales history · "+why);
            checks++;
        }
        const uint home=410,item=35061;
        const int limit=25000;
        const ulong owner=123;
        var now=DateTimeOffset.FromUnixTimeSeconds(1798610735);
        var opened=now.AddSeconds(-5);
        var rules=new SellerSettings{Enabled=true};
        var stamp=new SupplyStamp(item,0,4,now.ToUnixTimeSeconds(),true,"Scout");
        var piece=new SupplyPiece(item,0,4,"Price missing",stamp,true){Rarity=2,PriceCandidate=true};
        var nq=new SellerOffer(91,21000,false,1);
        var hq=new SellerOffer(92,15000,true,1);
        SellerSale N(int price)=>new(price,false,1,now.AddHours(-2));
        SellerSale H(int price)=>new(price,true,1,now.AddHours(-1));
        SellerComparison Quote(params SellerSale[] history)=>new(item,home,now,true,[nq],true,history);
        VentureMarket.BellPrice? Proof(SellerComparison data)=>
            VentureMarket.FromBell(owner,home,piece,limit,data,opened,now);
        Use Plan(SellerComparison data)=>Policy.ReferencePlan(item,home,limit,data,null,opened,rules,now,false,21000,null,true);

        var combined=Quote(N(23000),N(27000),H(25000));
        var only=Quote(H(19000),H(23000),H(25000)) with{Offers=[hq]};
        Check(Proof(combined)?.Quote is {Sales:3,HqSales:1,Median:25000,SaleMix:"2 NQ + 1 HQ"} &&
            Plan(combined)==Use.None,"two NQ plus one HQ reach the inclusive ceiling without a regional search");
        Check(Proof(only)?.Quote is {Sales:3,HqSales:3,Median:23000,Asking:null,HqAsking:15000,SaleMix:"3 HQ"} &&
            Plan(only)==Use.None,"HQ-only home evidence can price a verified NQ reward");
        Check(Proof(Quote(N(24500),H(25000),H(21000)))?.Quote is {Median:24500,HqSales:2},
            "one NQ and two HQ sales contribute equally");
        Check(Proof(Quote(N(20000),N(21000),N(22000),H(90000),H(90000),H(90000)))?.Quote is
            {Median:21000,Sales:3,HqSales:0,SaleMix:"3 NQ"},"three valid NQ sales take priority");
        var expensive=Quote(N(24000),N(26000),N(28000),H(2000),H(1000),H(1000));
        Check(Proof(expensive)==null && Plan(expensive)==Use.None,"cheap HQ cannot override a full expensive NQ market");
        var half=Quote(N(24000),H(25000),H(25001),H(26000));
        Check(Proof(half)==null && VentureMarket.RecentSales(half,now).Median==25001 &&
            Plan(half)==Use.None,"rounded-up mixed median stops approval and regional fallback");
        var thin=Quote(N(21000),H(19000));
        Check(Proof(thin)==null && Plan(thin)==Use.Information,"two total sales do not qualify the home quote");
        var bad=Quote(N(20000),H(21000),H(1) with{At=now.AddDays(-7).AddSeconds(-1)},H(1) with{At=now.AddSeconds(1)},
            H(1) with{Mannequin=true},H(1) with{Quantity=0},H(0),H(SellerPricing.MaxPrice+1));
        Check(Proof(bad)==null && VentureMarket.RecentSales(bad,now) is {Count:2,HqSales:1},"ignore invalid sales before counting");
        Check(Proof(Quote(N(19000),N(22000),N(50000) with{At=now.AddDays(-8)},H(24000)))?.Quote is
            {Sales:3,HqSales:1,Median:22000},"stale NQ cannot prevent HQ fallback");
        Check(Proof(only with{Offers=[]})==null && Proof(only with{Offers=[hq with{Price=25001}]})==null &&
            Proof(only with{HistoryComplete=false})==null && Proof(only with{WorldId=home+1})==null &&
            Proof(only with{ItemId=item+1})==null,"valid listing, complete capture, item and world still required");
        var data=Enumerable.Repeat(H(20000),23).Append(N(18000)).Append(N(19000));
        Check(VentureMarket.DeliverySales(data,now) is {Count:20,HqSales:18},"retain NQ observations and cap at 20");
        var market=new VentureMarket();
        var proof=Proof(combined)!;
        Check(market.Record(proof,owner,home,piece,limit,now) && market.Within(home,item,limit,now) &&
            !market.Within(home,item,limit-1,now) && market.Above(home,item,limit-1,now) &&
            market.Block(home,item,limit,now,true)=="" && market.Block(home,item,limit,now,false).Contains("2/3"),
            "unverified copy cannot inherit combined evidence even with a real NQ ask");
        Check(!market.Within(home,item,limit,now.AddMinutes(16)) &&
            !market.Record(proof,owner,home,piece with{Receipt=null},limit,now),"expiry and receipt checks remain in force");
        Check(!Policy.Price(item,home,limit,only,new HashSet<ulong>(),rules,now,false).CanApply &&
            Policy.Price(item,home,limit,only with{Offers=[hq with{Price=30000}]},new HashSet<ulong>(),rules,now,false).Price==30000,
            "history fallback does not lower the sale threshold");
        Console.WriteLine($"PASS Companion 1014 · {checks} GC history, source and ceiling checks");
    }
}
