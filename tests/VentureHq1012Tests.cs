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
        var hq=new SellerOffer(9,30017,true,1);
        var live=new SellerComparison(item,home,opened.AddSeconds(1),true,[nq,hq],false,[]);
        var only=live with{Offers=[hq]};
        var owned=new HashSet<ulong>{8};
        SellerDecision Price(SellerComparison data,int ceiling=limit,bool actualHq=false,bool other=false)=>
            Policy.Price(item,home,ceiling,data,owned,rules,now,false,out _,actualHq,other);
        Use Plan(SellerComparison data,bool manual=false)=>Policy.ReferencePlan(item,home,limit,data,null,
            opened,rules,now,false,Price(data).Price,null,true,false,manual);
        Check(Price(live).Price==30017 && Price(live,other:true).Price==30017 && Plan(live)==Use.None,
            "cheaper HQ beats even an owned NQ offer, without rounding or undercutting");
        Check(Price(live with{Offers=[hq with{Price=31000},nq,hq]}).Price==30017 &&
            Price(live with{Offers=[hq with{Price=39999},nq]}).Price==39999,"minimum raw HQ, even a one gil difference");
        Check(Price(live with{Offers=[hq with{Price=40100},nq]}).Price==40000 &&
            Price(live with{Offers=[hq with{Price=40000},nq with{RetainerId=7}]}).Price==39600,
            "lower or equal NQ retains ordinary Seller pricing");
        Check(!Price(live,0).CanApply && !Price(live with{Offers=[nq,hq with{Price=18017}]},actualHq:true).CanApply &&
            !Price(live with{Offers=[nq]},actualHq:true).CanApply,"zero limit and actual HQ protections");
        Check(Plan(only)==Use.CheckNq && Plan(only,true)==Use.None && Price(only,other:true).Price==30017,
            "verified gear checks NQ, manual Other Gear remains home first");
        foreach(var ignored in new[]{hq with{Quantity=2},hq with{Materia="17"},hq with{Materia=null},hq with{Mannequin=true}})
            Check(Price(live with{Offers=[ignored,nq]}).Price==40000,"only plain single HQ offers cap NQ");
        Check(!Price(live with{Complete=false}).CanApply && !Price(live with{Error="partial"}).CanApply &&
            !Price(live with{Offers=[hq,nq with{Materia=null}]}).CanApply,"no partial or ambiguous comparison");

        var normal=new MarketListing("Europe",30,"Other",false,40000,1,"",now.ToUnixTimeSeconds());
        var high=normal with{Price=30017,Hq=true};
        MarketResult Data(params MarketListing[] rows)=>new(rows,[],now){PlainItem=item};
        SellerDecision Search(MarketResult data,SellerComparison? bell=null)
        {
            var sale=Policy.ReferencePrice(item,home,limit,data,requested,rules,now,out var proof,bell);
            if(proof!=null && (sale.CanApply || !proof.Valid(home,item,limit,now)))
                throw new InvalidOperationException("Invalid or conflicting delivery price");
            return sale;
        }
        Check(Search(Data(),only).Price==30017 && Search(Data(normal),only).Price==30017,
            "empty or more expensive NQ results preserve the live price");
        Check(Search(Data(normal,high)).Price==30017 && Search(Data(high)).Price==30017,
            "regional HQ match posts at the exact price above the ceiling");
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
        Check(AfterLowHistory(Data(high)).Price==30017 && AfterLowHistory(Data(high,normal)).Price==30017 &&
            !AfterLowHistory(Data(normal)).CanApply,"low historical sales allow an HQ match but cannot promote an NQ sale");
        var cheap=normal with{Price=16000};
        var low=Policy.ReferencePrice(item,home,limit,Data(cheap),requested,rules,now,out var proof,only);
        Check(!low.CanApply && proof?.Listing==cheap,"cheaper NQ can still qualify on its own");
        var stamp=new SupplyStamp(item,0,3,now.ToUnixTimeSeconds(),true,"Scout");
        var gear=new SupplyPiece(item,0,3,"",stamp,true){Rarity=2,PriceCandidate=true};
        var lowOnly=only with{Offers=[hq with{Price=15000}],HistoryComplete=true,
            History=Enumerable.Repeat(new SellerSale(17500,false,1,now),3).ToArray()};
        var bothLow=lowOnly with{Offers=[nq with{Price=20000},hq with{Price=15000}]};
        VentureMarket.BellPrice? Proof(SellerComparison quote)=>VentureMarket.FromBell(123,home,gear,limit,quote,opened,now);
        Check(!Price(lowOnly).CanApply && Proof(lowOnly)?.Quote is {Asking:null,HqAsking:15000,Sales:3,Median:17500},
            "a sole low HQ ask and three verified NQ sales can qualify for GC without inventing an NQ listing");
        Check(!Price(bothLow).CanApply && Proof(bothLow)!=null,
            "a lower HQ ask does not divert eligible NQ gear from delivery");
        Check(Proof(lowOnly with{HistoryComplete=false})==null && Proof(lowOnly with{History=lowOnly.History[..2]})==null &&
            Proof(lowOnly with{History=Enumerable.Repeat(new SellerSale(17500,true,1,now),3).ToArray()})?.Quote is {Sales:3,HqSales:3,Median:17500} &&
            Proof(lowOnly with{History=Enumerable.Repeat(new SellerSale(25001,false,1,now),3).ToArray()})==null,
            "the HQ ask needs complete and sufficient low sales history, including HQ when NQ is missing");
        foreach(int value in new[]{15000,limit-1,limit})
        {
            var cheapHq=hq with{Price=value};
            var sole=only with{Offers=[cheapHq]};
            var mixed=live with{Offers=[nq,cheapHq]};
            var foreign=high with{Price=value};
            Check(!Price(sole).CanApply && !Price(mixed).CanApply &&
                !Price(sole,other:true).CanApply && !Price(mixed,other:true).CanApply,
                "missing or expensive NQ cannot bypass the live ceiling");
            Check(!Search(Data(),sole).CanApply && !Search(Data(normal),sole).CanApply &&
                !Search(Data(foreign)).CanApply && !Search(Data(normal,foreign)).CanApply &&
                !AfterLowHistory(Data(foreign)).CanApply,"all HQ search paths respect the ceiling");
        }
        Check(Price(lowOnly,10000).Price==15000 && Price(live with{Offers=[hq with{Price=18017},nq]},10000).Price==18017,
            "a lower configured ceiling allows an exact match, including an unrounded price");
        rules.MinimumPrices[item]=30018;
        Check(!Price(live).CanApply && !Search(Data(high,normal)).CanApply && !Search(Data(),only).CanApply,
            "one gil above the HQ ask keeps the piece");
        Check(!Price(lowOnly).CanApply && !Price(bothLow,other:true).CanApply &&
            !Search(Data(high with{Price=15000})).CanApply && !Search(Data(),lowOnly).CanApply,
            "a Seller minimum cannot promote a low HQ ask above the ceiling");
        rules.MinimumPrices[item]=45000;
        Check(!Price(live with{Offers=[nq,hq with{Price=43000}]}).CanApply &&
            !Search(Data(normal,high with{Price=43000})).CanApply,"never promote cheaper NQ above HQ via a minimum");
        rules.MinimumPrices[item]=30017;
        Check(Price(live).Price==30017 && Search(Data(),only).Price==30017,"exact minimum can match");
        rules.ExcludedItems.Add(item);
        Check(!Price(live).CanApply && !Search(Data(high)).CanApply && Plan(only)==Use.None,"exclusion blocks every path");
        rules.ExcludedItems.Clear();rules.Enabled=false;
        Check(!Price(live).CanApply && !Search(Data(high)).CanApply && Plan(only)==Use.None,"Seller off blocks every path");
        Console.WriteLine($"PASS Companion 1012 · {checks} HQ matching, minimum and GC protections");
    }
}
