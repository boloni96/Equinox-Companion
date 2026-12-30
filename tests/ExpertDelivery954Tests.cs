using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Policy=EquinoxCompanion.VentureRewardPolicy;
using Use=EquinoxCompanion.VentureRewardPolicy.ReferenceUse;

internal static class ExpertDelivery954Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checkedCases=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Expert Delivery 954 · "+label);
            checkedCases++;
        }
        // The same two GC entries were rejected four times despite verified NQ slots.
        void Officer(uint item,int bag,int slot,int index)
        {
            var gear=new ExpertDeliveryScan.Gear(item,bag,slot,false,true);
            var officer=new ExpertDeliveryScan.Offer(item,bag>3?2:1,bag,slot,1912,false,true);
            var piece=new SupplyPiece(item,bag,slot,"",new(item,bag,slot,100,true),true){Rarity=2};
            var selected=piece with{Index=index,Seals=officer.Seals};
            Check(officer.Block(piece,gear)==null && (officer with{HqHint=false}).Block(piece,gear)==null,
                "confirmed NQ inventory wins over either officer flag");
            Check((officer with{HqHint=false}).Block(piece,gear with{Hq=true})=="HQ gear" &&
                officer.Block(piece,gear with{Hq=true,Plain=false})=="HQ gear","real HQ remains protected");
            Check(officer.Block(piece,null)!=null && officer.Block(piece,gear with{Plain=false})!=null &&
                officer.Block(piece,gear with{Item=item+1})!=null,"unreadable, modified or replaced gear");
            Check((officer with{Slot=slot+1}).Block(piece,gear)!=null &&
                (officer with{Location=0}).Block(piece,gear)!=null && (officer with{Bag=bag+1}).Block(piece,gear)!=null &&
                (officer with{Item=item+1}).Block(piece,gear)!=null,"wrong officer item, inventory or slot");
            Check((officer with{GearSet=true}).Block(piece,gear)!=null && (officer with{Seals=0}).Block(piece,gear)!=null &&
                officer.Block(piece with{Block="Above market ceiling"},gear)!=null,"gear set, award and price guards remain");
            bool Deliver(ExpertDeliveryScan.Gear? live,SupplyPiece current,bool filtered=true)=>
                VentureReceiptPolicy.DeliveryBlock(selected,filtered,[piece],true,[current],8956,8956,90000)==null &&
                ExpertDeliveryScan.SlotBlock(selected,live)==null;
            Check(Deliver(gear,piece) && !Deliver(gear,piece,false) && !Deliver(gear,piece with{Receipt=null}),
                "the same approved verified reward under Hide Gear Set Items");
            Check(!Deliver(gear with{Hq=true},piece) && !Deliver(null,piece) && !Deliver(gear with{Slot=slot+1},piece) &&
                !Deliver(gear,piece with{Block="Protected"}),"re-read at the confirmation");
            Check(VentureReceiptPolicy.DeliveryReceived(selected,8956,10868,false,new(){[(bag,slot)]=0}) &&
                !VentureReceiptPolicy.DeliveryReceived(selected,8956,10868,false,new(){[(bag,slot)]=item}),
                "wait for both seal credit and removal");
        }
        Officer(37770,0,16,3);
        Officer(37789,3203,21,2);
        Console.WriteLine($"PASS 954 Expert Delivery · {checkedCases} inventory, officer and confirmation checks");

        checkedCases=0;
        const uint ring=37815,home=410;
        const int limit=25000,gameError=1879048195;
        var now=DateTimeOffset.UtcNow;
        var opened=now.AddSeconds(-12);
        var capture=new SellerComparisonCapture();
        var rules=new SellerSettings{Enabled=true,PercentUndercut=true,UndercutPercent=1,RoundTo=1};
        Policy.LookupFailure? Missing()=>Policy.Unavailable(capture,ring,home,opened,now);
        Use Plan(Policy.LookupFailure? failure,SellerComparison? result=null,int? calculated=null,MarketSearch.LootPrices? quote=null)=>
            Policy.ReferencePlan(ring,home,limit,result,failure,opened,rules,now,false,calculated,quote);

        capture.Begin(ring,home,false,now.AddSeconds(-1));
        Check(Missing()==null,"do not interrupt a running comparison");
        capture.Response(ring,0,gameError,now);
        var failed=Missing();
        Check(failed is {Error:gameError} && Plan(failed)==Use.Listing,"zero-row game error can escalate to a fresh search");
        Check(Plan(failed,quote:new(ring,18600,20,null,"Home",now))==Use.HqOrDelivery &&
            Plan(failed,quote:new(ring,0,0,21000,"Home",now))==Use.Information,"low home history permits an HQ match, a low home NQ listing blocks repricing");
        Check(Plan(failed!.Value with{Item=ring+1})==Use.None && Plan(failed.Value with{World=home+1})==Use.None &&
            Plan(failed.Value with{At=opened.AddSeconds(-1)})==Use.None,"never reuse a failed lookup on another item, world or editor");
        rules.ExcludedItems.Add(ring);
        Check(Plan(failed)==Use.None,"exclusion survives an error");
        rules.ExcludedItems.Clear();
        capture.Begin(ring,home,false,opened);
        Check(Missing() is {Error:0} && Plan(Missing())==Use.Listing,"bounded timeout with no response");
        capture.ReceiveOffers(1,[new(123,ring,new(10,19000,false,1))],now);
        Check(Missing()==null,"an incomplete set of offers cannot become a pricing reference");
        capture.Begin(ring,home,false,opened);
        capture.Response(ring,2,gameError,now);
        Check(Missing()==null,"an error claiming rows is not an empty market");
        capture.Begin(ring,home,false,opened);
        capture.ReceiveHistory(ring,[new(12000,false,1,now)],now);
        Check(Missing()==null,"partial history is not a silent timeout");
        capture.Begin(ring,home,true,opened);
        Check(Missing()==null,"no HQ search");
        var empty=new SellerComparison(ring,home,now,true,[],true,[]);
        Check(Plan(null,empty)==Use.Listing && Plan(null,empty with{Complete=false})==Use.None &&
            Plan(null,empty with{Error="incomplete"})==Use.None,"successful empty market versus unverified response");
        var low=empty with{Offers=[new(8,21000,false,1)]};
        Check(Plan(null,low,20790)==Use.None && Plan(failed,low)==Use.None,"matched home listings and mixed evidence");
        const uint lorica=35061;
        var history=new SellerComparison(lorica,home,now,true,[],true,
            Enumerable.Repeat(new SellerSale(18600,false,1,now.AddHours(-1)),20).ToArray());
        Policy.Price(lorica,home,limit,history,new HashSet<ulong>(),rules,now,false,out var calculated);
        Check(calculated==18600 &&
            Policy.ReferencePlan(lorica,home,limit,history,null,opened,rules,now,false,calculated,null)==Use.HqOrDelivery,
            "a low local sales price without an ask allows an HQ match or NQ delivery check");
        var reward=new SupplyPiece(lorica,0,31,"Insufficient home market data",new(lorica,0,31,100,true),true){PriceCandidate=true};
        Check(VentureMarket.FromBell(1,home,reward,limit,history,opened,now)==null,"history alone cannot authorize a hand-in");
        var listing=new MarketListing("A",30,"Other",false,31000,1,"",now.ToUnixTimeSeconds());
        var result=new MarketResult([listing,listing with{Price=30000},listing with{Price=100,Hq=true},
            listing with{Price=500,Reviewed=now.AddHours(-2).ToUnixTimeSeconds()}],[],now){PlainItem=ring};
        SellerDecision Price(MarketResult r)=>Policy.ReferencePrice(ring,home,limit,r,opened,rules,now);
        Check(!Price(result).CanApply,"a cheap HQ offer blocks posting even with more expensive NQ listings");
        Check(Price(result with{Listings=[listing,listing with{Price=25001,Hq=true}]}).Price==25001,
            "a cheaper HQ offer one gil above the ceiling is matched without an undercut");
        Check(Price(result with{Listings=result.Listings.Where(x=>!x.Hq).ToArray()}).Price==29700,
            "cheapest matching recent NQ listing with the one percent adjustment");
        Check(!Price(result with{Listings=[listing with{Price=25100}]}).CanApply &&
            !Price(result with{Listings=[listing with{Price=20000}]}).CanApply,"both reference and final listing must exceed the ceiling");
        Check(!Price(result with{FailedRegions=["Japan"]}).CanApply &&
            Price(result with{FailedRegions=["Japan"]}).Reason.Contains("Japan"),"identify incomplete searches");
        Console.WriteLine($"PASS 954 Where Is Cheap · {checkedCases} retainer error, timeout, price and protection checks");
    }
}
