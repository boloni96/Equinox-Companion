using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Policy=EquinoxCompanion.VentureRewardPolicy;
using Use=EquinoxCompanion.VentureRewardPolicy.ReferenceUse;

internal static class VentureCeiling1013Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Venture ceiling · "+reason);
            checks++;
        }
        const int limit=25000;
        const uint home=410,item=35061;
        const ulong owner=123;
        var now=DateTimeOffset.FromUnixTimeSeconds(1798610735);
        var opened=now.AddSeconds(-10);
        var rules=new SellerSettings{Enabled=true,RoundTo=100,PercentUndercut=true,UndercutPercent=1};
        var stamp=new SupplyStamp(item,0,4,now.ToUnixTimeSeconds(),true,"Scout");
        var piece=new SupplyPiece(item,0,4,"Price missing",stamp,true){Rarity=2,PriceCandidate=true};
        var high=new SellerOffer(8,15000,true,1);
        var normal=new SellerOffer(9,40000,false,1);
        var live=new SellerComparison(item,home,opened.AddSeconds(1),true,[high],true,
            Enumerable.Repeat(new SellerSale(17000,false,1,now),3).ToArray());
        SellerDecision Price(SellerComparison data,out int? value)=>
            Policy.Price(item,home,limit,data,new HashSet<ulong>(),rules,now,false,out value);
        Use Plan(SellerComparison data,bool deliver=true)
        {
            Price(data,out var value);
            return Policy.ReferencePlan(item,home,limit,data,null,opened,rules,now,false,value,null,deliver);
        }
        VentureMarket.BellPrice? Proof(SellerComparison data)=>
            VentureMarket.FromBell(owner,home,piece,limit,data,opened,now);
        foreach(int amount in new[]{15000,24999,25000})
        foreach(bool missing in new[]{true,false})
        {
            var offer=high with{Price=amount};
            var data=live with{Offers=missing?[offer]:[normal,offer]};
            Check(!Price(data,out var raw).CanApply && raw==amount && Plan(data)==Use.None &&
                Plan(data,false)==Use.None,"use low HQ for home checks, never a sale or a replacement search");
            var proof=Proof(data)!;
            var market=new VentureMarket();
            Check(proof?.Quote?.EffectiveAsk==amount && proof.Quote.Asking==(missing?null:normal.Price) &&
                !market.Record(proof,owner+1,home,piece,limit,now) &&
                !market.Record(proof,owner,home,piece,amount-1,now) &&
                market.Record(proof,owner,home,piece,limit,now),"store verified evidence only under the matching ceiling");
            var eligible=piece with{Block=market.Block(home,item,limit,now,verified:true)};
            var evidence=new Dictionary<SupplyStamp,VentureMarket.BellPrice>{{stamp,proof!}};
            var visit=market.Begin(owner,home,[eligible],now,evidence)!;
            Check(visit.Done && eligible.Automatic && !market.Above(home,item,limit,now) &&
                !market.Within(home,item,limit,now.AddMinutes(16)) &&
                Policy.AfterListing(eligible,[],evidence) &&
                VentureMarket.Approve([eligible],null,visit,owner,home).Length==1 &&
                VentureMarket.Approve([eligible],null,visit,owner+1,home).Length==0,
                "only the eligible reward reaches the normal GC visit");
        }
        Check(!Policy.CanSubmitPrice(25000,limit) && !Policy.CanSubmitPrice(15000,limit) &&
            !Policy.CanSubmitPrice(15000,0) && Policy.CanSubmitPrice(25001,limit),
            "the final editor guard applies a strict positive ceiling");
        var thin=live with{History=live.History[..2]};
        Check(Plan(thin)==Use.Information && Plan(thin,false)==Use.None && Proof(thin)==null,
            "insufficient total sales cannot authorize a home delivery");
        var foreign=new MarketListing("Europe",30,"Other",false,19000,1,"",now.ToUnixTimeSeconds());
        var cheaperHq=foreign with{Hq=true,Price=15000};
        var pair=new MarketResult([foreign,cheaperHq],[],now){PlainItem=item};
        Check(!Policy.ReferencePrice(item,home,limit,pair,opened,rules,now,out var proofHq).CanApply &&
            proofHq?.Listing==cheaperHq,"the cheaper external HQ single is the GC reference");
        Check(Proof(live with{Offers=[high with{Materia="17"}]})==null &&
            Proof(live with{Offers=[high with{Mannequin=true}]})==null &&
            Proof(live with{Offers=[high,normal with{Materia=null}]})==null &&
            Proof(live with{Offers=[high with{Price=25001}]})==null,"do not turn in off invalid or expensive references");
        rules.MinimumPrices[item]=39000;
        Check(!Price(live with{Offers=[normal with{Price=19000}]},out _).CanApply &&
            !Price(live,out _).CanApply && Plan(thin)==Use.None,"a minimum cannot promote a low HQ or NQ ask");
        Console.WriteLine($"PASS Companion 1013 · {checks} ceiling, price source and GC routing checks");
    }
}
