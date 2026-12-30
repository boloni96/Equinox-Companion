using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Policy=EquinoxCompanion.VentureRewardPolicy;
using Use=EquinoxCompanion.VentureRewardPolicy.ReferenceUse;

internal static class VentureHq1012Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("NQ price cap · "+why);
            checks++;
        }
        const uint item=35061,home=410;
        const int limit=25000;
        var now=DateTimeOffset.FromUnixTimeSeconds(1798610735);
        var opened=now.AddSeconds(-7);
        var requested=now.AddSeconds(-3);
        var rules=new SellerSettings{Enabled=true,PercentUndercut=true,UndercutPercent=1,RoundTo=100};
        var nq=new SellerOffer(8,40000,false,1);
        var hq=new SellerOffer(9,18017,true,1);
        var live=new SellerComparison(item,home,opened.AddSeconds(1),true,[nq,hq],false,[]);
        var only=live with{Offers=[hq]};
        var owned=new HashSet<ulong>{8};
        SellerDecision Price(SellerComparison data,int ceiling=limit,bool actualHq=false,bool other=false)=>
            Policy.Price(item,home,ceiling,data,owned,rules,now,false,out _,actualHq,other);
        Use Plan(SellerComparison data,bool manual=false)=>Policy.ReferencePlan(item,home,limit,data,null,
            opened,rules,now,false,Price(data).Price,null,true,false,manual);
        Check(Price(live).Price==18017 && Price(live,other:true).Price==18017 && Plan(live)==Use.None,
            "cheaper HQ beats even an owned NQ offer, without rounding or undercutting");
        Check(Price(live with{Offers=[hq with{Price=21000},nq,hq]}).Price==18017 &&
            Price(live with{Offers=[hq with{Price=39999},nq]}).Price==39999,"minimum raw HQ, even a one gil difference");
        Check(Price(live with{Offers=[hq with{Price=40100},nq]}).Price==40000 &&
            Price(live with{Offers=[hq with{Price=40000},nq with{RetainerId=7}]}).Price==39600,
            "lower or equal NQ retains ordinary Seller pricing");
        Check(!Price(live,0).CanApply && !Price(live,actualHq:true).CanApply &&
            !Price(live with{Offers=[nq]},actualHq:true).CanApply,"zero limit and actual HQ protections");
        Check(Plan(only)==Use.CheckNq && Plan(only,true)==Use.None && Price(only,other:true).Price==18017,
            "verified gear checks NQ, manual Other Gear remains home first");
        foreach(var ignored in new[]{hq with{Quantity=2},hq with{Materia="17"},hq with{Materia=null},hq with{Mannequin=true}})
            Check(Price(live with{Offers=[ignored,nq]}).Price==40000,"only plain single HQ offers cap NQ");
        Check(!Price(live with{Complete=false}).CanApply && !Price(live with{Error="partial"}).CanApply &&
            !Price(live with{Offers=[hq,nq with{Materia=null}]}).CanApply,"no partial or ambiguous comparison");

        var normal=new MarketListing("Europe",30,"Other",false,40000,1,"",now.ToUnixTimeSeconds());
        var high=normal with{Price=18017,Hq=true};
        MarketResult Data(params MarketListing[] rows)=>new(rows,[],now){PlainItem=item};
        SellerDecision Search(MarketResult data,SellerComparison? bell=null)
        {
            var sale=Policy.ReferencePrice(item,home,limit,data,requested,rules,now,out var proof,bell);
            if(proof!=null && (sale.CanApply || proof.Listing.Hq))throw new InvalidOperationException("HQ delivery overlap");
            return sale;
        }
        Check(Search(Data(),only).Price==18017 && Search(Data(normal),only).Price==18017,
            "empty or more expensive NQ results preserve the live price");
        Check(Search(Data(normal,high)).Price==18017 && Search(Data(high)).Price==18017,
            "regional HQ match also posts below ceiling");
        Check(Search(Data(high with{Price=50000},normal)).Price==39600 &&
            Search(Data(normal),only with{Offers=[hq with{Price=45000}]}).Price==39600,
            "a cheaper regional NQ retains ordinary rules");
        Check(!Search(Data(),live).CanApply && !Search(Data(),only with{ItemId=item+1}).CanApply &&
            !Search(Data(),only with{At=now.AddMinutes(-6)}).CanApply && !Search(Data(),only with{At=now}).CanApply,
            "only the original HQ-only bell comparison can survive the search");
        Check(!Search(Data() with{FailedRegions=["Japan"]},only).CanApply &&
            !Search(Data() with{PlainItem=item+1},only).CanApply && !Search(Data() with{FetchedAt=opened},only).CanApply &&
            !Search(Data(high with{Reviewed=now.AddHours(-2).ToUnixTimeSeconds()})).CanApply,
            "failure, identity, request time and listing freshness");
        SellerDecision AfterLowHistory(MarketResult data)=>
            Policy.ReferencePrice(item,home,limit,data,requested,rules,now,out _,hqOrDelivery:true);
        Check(AfterLowHistory(Data(high)).Price==18017 && AfterLowHistory(Data(high,normal)).Price==18017 &&
            !AfterLowHistory(Data(normal)).CanApply,"low historical sales allow an HQ match but cannot promote an NQ sale");
        var cheap=normal with{Price=16000};
        var low=Policy.ReferencePrice(item,home,limit,Data(cheap),requested,rules,now,out var proof,only);
        Check(!low.CanApply && proof?.Listing==cheap,"cheaper NQ can still qualify on its own");
        var stamp=new SupplyStamp(item,0,3,now.ToUnixTimeSeconds(),true,"Scout");
        var gear=new SupplyPiece(item,0,3,"",stamp,true){Rarity=2,PriceCandidate=true};
        var bothLow=live with{Offers=[nq with{Price=20000},hq],HistoryComplete=true,
            History=Enumerable.Repeat(new SellerSale(17500,false,1,now),4).ToArray()};
        Check(Price(bothLow).Price==18017 && VentureMarket.FromBell(123,home,gear,limit,bothLow,opened,now)==null,
            "cheaper HQ preempts a would-be live NQ hand-in");
        rules.MinimumPrices[item]=18018;
        Check(!Price(live).CanApply && !Search(Data(high,normal)).CanApply && !Search(Data(),only).CanApply,
            "one gil above the HQ ask keeps the piece");
        rules.MinimumPrices[item]=45000;
        Check(!Price(live with{Offers=[nq,hq with{Price=43000}]}).CanApply &&
            !Search(Data(normal,high with{Price=43000})).CanApply,"never promote cheaper NQ above HQ via a minimum");
        rules.MinimumPrices[item]=18017;
        Check(Price(live).Price==18017 && Search(Data(),only).Price==18017,"exact minimum can match");
        rules.ExcludedItems.Add(item);
        Check(!Price(live).CanApply && !Search(Data(high)).CanApply && Plan(only)==Use.None,"exclusion blocks every path");
        rules.ExcludedItems.Clear();rules.Enabled=false;
        Check(!Price(live).CanApply && !Search(Data(high)).CanApply && Plan(only)==Use.None,"Seller off blocks every path");
        Console.WriteLine($"PASS Companion 1012 · {checks} HQ matching, minimum and GC protections");
    }
}
