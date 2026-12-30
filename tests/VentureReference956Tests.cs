using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Policy=EquinoxCompanion.VentureRewardPolicy;
using Use=EquinoxCompanion.VentureRewardPolicy.ReferenceUse;

internal static class VentureReference956Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Venture reference · "+why);
            checks++;
        }
        const uint item=35061,home=410;
        const ulong owner=12345;
        const int limit=25000;
        var now=DateTimeOffset.UtcNow;
        var opened=now.AddSeconds(-10);
        var rules=new SellerSettings{Enabled=true,PercentUndercut=true,UndercutPercent=1,RoundTo=1};
        var cfg=new SupplySettings(Enabled:true,Deliver:true,SaleLimit:limit){ListRewards=true};
        var stamp=new SupplyStamp(item,0,31,now.ToUnixTimeSeconds(),true,"Emerald");
        var piece=new SupplyPiece(item,0,31,"Insufficient home market data",stamp,true){Rarity=2,PriceCandidate=true};
        var cheap=new MarketListing("Europe",30,"Other",false,24999,1,"",now.AddMinutes(-50).ToUnixTimeSeconds());
        var expensive=cheap with{Price=33000};
        var result=new MarketResult([expensive,cheap,cheap with{Price=25000,Hq=true},cheap with{Price=10,Quantity=2},
            cheap with{Price=1,Reviewed=now.AddHours(-2).ToUnixTimeSeconds()}],[],now){PlainItem=item};
        VentureMarket.WorldPrice? Low(MarketResult data)
        {
            var sale=Policy.ReferencePrice(item,home,limit,data,opened,rules,now,out var proof);
            if(proof!=null && sale.CanApply)throw new InvalidOperationException("Conflicting sale and delivery");
            return proof;
        }
        var history=new SellerComparison(item,home,now,true,[],true,
            Enumerable.Repeat(new SellerSale(18600,false,1,now.AddDays(-1)),20).ToArray());
        Use Plan(SellerComparison? live,int? calculated,Policy.LookupFailure? error=null)=>
            Policy.ReferencePlan(item,home,limit,live,error,opened,rules,now,false,calculated,null,true);
        Check(Plan(history,18600)==Use.HqOrDelivery && Plan(null,null,new(item,home,opened,1879048195))==Use.Listing,
            "missing live listing and a failed comparison both allow a search");
        var ask=history with{Offers=[new(1,20000,false,1)]};
        Check(Plan(ask,19800)==Use.None && VentureMarket.FromBell(owner,home,piece,limit,ask,opened,now)!=null,
            "reliable low home quote still takes priority");
        Check(Plan(ask with{History=[]},19800)==Use.Information &&
            Plan(ask with{Offers=[new(1,25100,false,1)],History=[]},24849)==Use.None &&
            Plan(ask with{HistoryComplete=false},19800)==Use.None && Plan(history with{Complete=false},null)==Use.None,
            "corroborate thin history without bypassing a high ask or partial capture");
        var quote=Low(result);
        Check(quote?.Listing==cheap,"cheapest fresh plain NQ single, before Seller adjustment");
        Check(Low(result with{Listings=[cheap with{Price=limit}]})==null &&
            Low(result with{Listings=[cheap with{Price=25100}]})==null,"equality and undercut below the ceiling stay protected");
        var high=Policy.ReferencePrice(item,home,limit,result with{Listings=[expensive]},opened,rules,now,out var handIn);
        Check(high.Price==32670 && handIn==null,"high reference still posts");
        Check(Low(result with{PlainItem=item+1})==null && Low(result with{FailedRegions=["Japan"]})==null &&
            Low(result with{FetchedAt=opened.AddSeconds(-1)})==null && Low(result with{FetchedAt=now.AddSeconds(2)})==null,
            "mismatched, incomplete and stale searches");
        Check(Low(result with{Listings=[cheap with{WorldId=home}]})==null &&
            Low(result with{Listings=[cheap,expensive with{WorldId=home}]})==null &&
            Low(result with{Listings=[cheap with{Hq=true,Quantity=2},cheap with{Quantity=3},cheap with{Reviewed=now.AddHours(-2).ToUnixTimeSeconds()},
                cheap with{Reviewed=now.AddMinutes(1).ToUnixTimeSeconds()}]})==null,
            "no external match, conflicting home listing, multi-item stacks and age");
        var proof=new VentureMarket.BellPrice(owner,home,stamp,null,quote);
        var market=new VentureMarket();
        bool Allowed(DateTimeOffset at)=>market.AllowsReference(proof,owner,home,stamp,cfg,rules,at);
        Check(market.Record(proof,owner,home,piece,limit,now) && Allowed(now) &&
            market.Get(home,item)==null && !market.Within(home,item,limit,now),"single-run clearance leaves the home cache untouched");
        Check(!market.Record(proof,owner,home,piece with{StoreReward=true},limit,now) &&
            !market.Record(proof,owner,home,piece with{PriceCandidate=false},limit,now) &&
            !market.Record(proof,owner,home,piece with{Rarity=4},limit,now) &&
            !market.Record(proof,owner,home,piece with{Rarity=1},limit,now),"storage, exclusions, relics and rarity");
        Check(!market.AllowsReference(proof,owner+1,home,stamp,cfg,rules,now) &&
            !market.AllowsReference(proof,owner,home+1,stamp,cfg,rules,now) &&
            !market.AllowsReference(proof,owner,home,stamp with{Slot=30},cfg,rules,now) &&
            !market.AllowsReference(proof,owner,home,stamp with{At=stamp.At-1},cfg,rules,now),"character, world, slot and receipt");
        Check(!Allowed(now.AddMinutes(11)) && !Allowed(now.AddMinutes(16)) &&
            !market.AllowsReference(proof,owner,home,stamp,cfg with{Deliver=false},rules,now) &&
            !market.AllowsReference(proof,owner,home,stamp,cfg with{SaleLimit=26000},rules,now),"recheck age, permissions and exact limit");
        rules.MinimumPrices[item]=15000;
        Check(!Allowed(now) && Low(result)==null,"minimum price remains protected");
        rules.MinimumPrices.Clear();
        rules.ExcludedItems.Add(item);
        Check(!Allowed(now) && Low(result)==null,"seller exclusion remains protected");
        rules.ExcludedItems.Clear();
        var proofs=new Dictionary<SupplyStamp,VentureMarket.BellPrice>{{stamp,proof}};
        var live=Allowed(now)?piece with{Block=""}:piece;
        Check(Policy.AfterListing(live,[],proofs) && !Policy.AfterListing(live with{Receipt=stamp with{At=stamp.At-1}},[],proofs),
            "only the inspected reward joins the cleanup batch");
        var check=market.Begin(owner,home,[live],now,proofs)!;
        var approved=VentureMarket.Approve([live],null,check,owner,home);
        Check(check.Done && approved.Length==1 && VentureMarket.Approve([piece],null,check,owner,home).Length==0,
            "price check accepts the live exact reward while respecting new holds");
        var selected=live with{Index=3,Seals=1862};
        string? Block(SupplyPiece candidate)=>VentureReceiptPolicy.DeliveryBlock(selected,true,approved,true,[candidate],8000,8000,90000);
        Check(Block(live)==null && Block(piece)!=null && Block(live with{Slot=30})!=null,
            "officer confirmation rechecks price, protection and location");
        Check(!market.Begin(owner,home,[piece],now)!.Done && !market.Begin(owner,home,[live],now.AddMinutes(11),proofs)!.Done,
            "no authorization in a later run or after the listing expires");
        var homeHigh=new VentureMarket.BellPrice(owner,home,stamp,new(item,30000,5,30000,"Home",now));
        Check(market.Record(homeHigh,owner,home,piece,40000,now) && !Allowed(now) &&
            !market.Record(proof,owner,home,piece,limit,now),"new expensive home data vetoes the external reference");
        Console.WriteLine($"PASS 956 Where Is Cheap · {checks} price, cleanup and officer checks");
    }
}
