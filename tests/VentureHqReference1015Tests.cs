using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Policy=EquinoxCompanion.VentureRewardPolicy;
using Use=EquinoxCompanion.VentureRewardPolicy.ReferenceUse;

internal static class VentureHqReference1015Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Where Is Cheap GC · "+why);
            checks++;
        }
        const uint item=35061,home=410;
        const ulong owner=123;
        const int limit=25000;
        var now=DateTimeOffset.FromUnixTimeSeconds(1798610735);
        var opened=now.AddSeconds(-10);
        var requested=now.AddSeconds(-3);
        var rules=new SellerSettings{Enabled=true};
        var cfg=new SupplySettings(Enabled:true,Deliver:true,SaleLimit:limit){ListRewards=true};
        var stamp=new SupplyStamp(item,0,4,now.ToUnixTimeSeconds(),true,"Scout");
        var piece=new SupplyPiece(item,0,4,"Price missing",stamp,true){Rarity=2,PriceCandidate=true};
        var normal=new MarketListing("Europe",30,"Other",false,18000,1,"",now.ToUnixTimeSeconds());
        var high=normal with{Hq=true,WorldId=31,World="Nearby",Price=15000,Reviewed=now.AddMinutes(-50).ToUnixTimeSeconds()};
        var live=new SellerComparison(item,home,opened.AddSeconds(1),true,[new(1,16000,true,1)],true,
            [new(17000,false,1,opened),new(19000,true,1,opened)]);
        Use Plan(SellerComparison data,bool deliver=true)=>Policy.ReferencePlan(item,home,limit,data,null,
            opened,rules,now,false,(int)data.Offers[0].Price,null,deliver);
        var above=live with{Offers=[new(2,40000,true,1)]};
        Check(Plan(live)==Use.Information && Plan(live with{Offers=[new(1,16000,false,1)]})==Use.Information &&
            Policy.NeedsHqListings(Use.Information,true) && Plan(live,false)==Use.None,
            "thin history checks both regional qualities during cleanup");
        Check(Plan(above)==Use.CheckNq && Policy.NeedsHqListings(Use.CheckNq,true) &&
            !Policy.NeedsHqListings(Use.CheckNq,false) && Policy.NeedsHqListings(Use.Listing,true) &&
            Policy.NeedsHqListings(Use.HqOrDelivery,true),"all GC searches include HQ even with a live HQ price");
        MarketResult Data(params MarketListing[] rows)=>new(rows,[],now){PlainItem=item};
        VentureMarket.WorldPrice? Proof(MarketResult data,SellerComparison? comparison=null,int ceiling=limit)
        {
            var sale=Policy.ReferencePrice(item,home,ceiling,data,requested,rules,now,out var reference,comparison);
            if(reference!=null && (sale.CanApply || !reference.Valid(home,item,ceiling,now)))
                throw new InvalidOperationException("Conflicting price decisions");
            return reference;
        }
        var reference=Proof(Data(high));
        Check(reference?.Listing==high && reference.SourceLabel.Contains("Nearby") && reference.SourceLabel.Contains("HQ"),
            "a sole HQ reference preserves its world and quality");
        Check(Proof(Data(high,normal))?.Listing==high && Proof(Data(normal,high))?.Listing==high &&
            Proof(Data(normal with{Price=40000},high))?.Listing==high,"choose the cheaper HQ before any sale");
        Check(Proof(Data(high with{Price=18000},normal))?.Listing==normal &&
            Proof(Data(high with{Price=19000},normal))?.Listing==normal,"NQ wins equal and cheaper comparisons");
        Check(Proof(Data(high),above)?.Listing==high && Proof(Data(),above)==null &&
            Proof(Data(high),above with{Complete=false})==null,"live HQ cannot supply its own foreign evidence");
        Check(Proof(Data(high with{WorldId=home}))==null &&
            Proof(Data(high,normal with{Price=40000,WorldId=home}))==null &&
            Proof(Data(normal,high with{WorldId=home,Price=40000}))==null,"home identity and expensive home veto");
        Check(Proof(Data(high with{Price=24999}))!=null && Proof(Data(high with{Price=25000}))==null &&
            Proof(Data(high with{Price=25001}))==null && Proof(Data(high),ceiling:0)==null &&
            Proof(Data(high),ceiling:14000)==null,"the same strict regional ceiling governs both qualities");
        foreach(var invalid in new[]{high with{WorldId=0},high with{Price=0},high with{Quantity=2},
            high with{Reviewed=now.AddHours(-1).ToUnixTimeSeconds()-1},high with{Reviewed=now.ToUnixTimeSeconds()+1}})
            Check(Proof(Data(invalid))==null && Proof(Data(invalid,normal))?.Listing==normal,"reject invalid HQ without hiding NQ");
        Check(Proof(Data(high) with{FailedRegions=["Europe"]})==null &&
            Proof(Data(high) with{PlainItem=item+1})==null && Proof(Data(high) with{FetchedAt=opened})==null,
            "reject incomplete searches, wrong item and previous request");
        var market=new VentureMarket();
        var proof=new VentureMarket.BellPrice(owner,home,stamp,null,reference);
        bool Allowed(DateTimeOffset time)=>market.AllowsReference(proof,owner,home,stamp,cfg,rules,time);
        Check(market.Record(proof,owner,home,piece,limit,now) && Allowed(now) &&
            !Allowed(now.AddMinutes(11)) && market.Get(home,item)==null,"one-hour listing freshness and no home cache pollution");
        Check(!market.AllowsReference(proof,owner+1,home,stamp,cfg,rules,now) &&
            !market.AllowsReference(proof,owner,home,stamp with{Slot=7},cfg,rules,now) &&
            !market.AllowsReference(proof,owner,home,stamp,cfg with{Deliver=false},rules,now) &&
            !market.AllowsReference(proof,owner,home,stamp,cfg with{SaleLimit=30000},rules,now),
            "reconfirm owner, receipt, permissions and unchanged limit");
        var allowed=piece with{Block=""};
        var proofs=new Dictionary<SupplyStamp,VentureMarket.BellPrice>{{stamp,proof}};
        var visit=market.Begin(owner,home,[allowed],now,proofs)!;
        Check(visit.Done && Policy.AfterListing(allowed,[],proofs) &&
            VentureMarket.Approve([allowed],null,visit,owner,home).Length==1 &&
            !Policy.AfterListing(allowed with{Receipt=stamp with{At=stamp.At-1}},[],proofs),
            "only the actual inspected NQ reward advances");
        rules.MinimumPrices[item]=10000;
        Check(Proof(Data(high))==null && !Allowed(now),"minimum protects the reward before and after lookup");
        rules.MinimumPrices.Clear();
        rules.ExcludedItems.Add(item);
        Check(Proof(Data(high))==null && !Allowed(now),"exclusions protect the reward before and after lookup");
        Console.WriteLine($"PASS Companion 1015 · {checks} Where Is Cheap HQ and GC routing checks");
    }
}
