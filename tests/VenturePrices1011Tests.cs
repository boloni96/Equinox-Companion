using EquinoxCompanion;
using System.Runtime.CompilerServices;
using Policy=EquinoxCompanion.VentureRewardPolicy;
using Use=EquinoxCompanion.VentureRewardPolicy.ReferenceUse;

internal static class VenturePrices1011Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("FC header and GC pricing · "+why);
            checks++;
        }
        int[] header=[0,0,0,0,30,0,0,123456,0,179469];
        long? Balance(string? name="Our FC",int rank=30)=>FcBalanceMonitor.Header(header,rank,"Our FC",name);
        Check(Balance()==179469 && Balance(" Our FC ")==179469,"separate actual credits from rank progress");
        Check(Balance("Other FC")==null && Balance(null)==null && Balance(rank:5)==null,"another FC or missing identity");
        Check(FcBalanceMonitor.Header(header.AsSpan(0,9),30,"Our FC","Our FC")==null,"partial FC window");
        header[3]=1;
        Check(Balance()==null,"unavailable company data");
        header[3]=0;header[9]=-1;
        Check(Balance()==null,"negative sentinel not a zero balance");
        header[9]=0;
        Check(Balance()==0,"a populated header can show zero");
        const uint home=410,item=35058;
        const int limit=25000;
        var at=DateTimeOffset.FromUnixTimeSeconds(1798610735);
        var opened=at.AddSeconds(-5);
        var settings=new SellerSettings{Enabled=true};
        var low=new SellerOffer(1,12500,true,1);
        var live=new SellerComparison(item,home,at,true,[low],true,[]);
        Use Plan(SellerComparison data,bool delivery=true,int? price=null)=>Policy.ReferencePlan(item,home,limit,
            data,null,opened,settings,at,false,price,null,delivery);
        Check(Plan(live)==Use.Information && Plan(live,false)==Use.None,"thin history seeks corroboration only in cleanup");
        Check(Plan(live with{HistoryComplete=false})==Use.None && Plan(live with{Complete=false})==Use.None,
            "incomplete home comparison cannot authorize GC");
        Check(Plan(live with{Offers=[low with{Price=29000}]},price:29000)==Use.CheckNq &&
            Plan(live with{Offers=[low with{Price=25010}]},price:25010)==Use.CheckNq,"check NQ even above the ceiling");
        Check(Plan(live with{History=[new SellerSale(55000,false,1,at)]})==Use.None,"a low HQ ask cannot override expensive sales");
        var nq=new MarketListing("Japan",31,"Yojimbo",false,10000,1,"",at.ToUnixTimeSeconds());
        var external=new MarketResult([nq],[],at){PlainItem=item};
        VentureMarket.WorldPrice? Ref(MarketResult result)
        {
            var decision=Policy.ReferencePrice(item,home,limit,result,opened,settings,at,out var proof);
            if(decision.CanApply && proof!=null)throw new InvalidOperationException("Sale and hand-in overlap");
            return proof;
        }
        Check(Ref(external)?.Listing==nq,"fresh single NQ under ceiling can reach officer check");
        var hq=nq with{Hq=true};
        Check(Ref(external with{Listings=[hq]})?.Listing==hq &&
            Ref(external with{Listings=[hq,nq]})?.Listing==nq,"HQ can fill a missing NQ price and NQ wins ties");
        Check(Ref(external with{Listings=[nq with{Price=limit}]})==null &&
            Ref(external with{Listings=[hq with{Price=limit}]})==null,"neither quality qualifies at the regional ceiling");
        Check(Ref(external with{Listings=[nq,nq with{WorldId=home,Price=26000}]})==null &&
            Ref(external with{FailedRegions=["Europe"]})==null,"expensive home listing or missing market data");
        var quote=new MarketSearch.LootPrices(item,9000,2,9500,"Home",at);
        Check(VentureMarket.MissingQuote(quote).Contains("2/3") && VentureMarket.MissingQuote(quote with{Sales=3,Asking=null})
            .Contains("no NQ listing"),"show why a quote is incomplete");
        Console.WriteLine($"PASS Companion 1011 · {checks} FC header and gear price checks");
    }
}
