using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Policy=EquinoxCompanion.VentureRewardPolicy;

internal static class Cleanup937Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Companion 937 · "+label);
            checks++;
        }

        var cfg=new SupplySettings(Enabled:true,Buy:true,Deliver:true,KeepSeals:100,Daily:2000,SaleLimit:25000);
        Check(Policy.CleanupLabel(cfg,true)=="Store + check prices + post + deliver + restock" &&
            Policy.CleanupLabel(cfg with{KeepAppearances=false},true)=="Check prices + post + deliver + restock" &&
            Policy.CleanupLabel(cfg with{Buy=false,KeepAppearances=false},false)=="Check prices + deliver",
            "manual button reflects first copy, seller and purchase permissions");
        Check(Policy.StoreFirst(cfg,true) && !Policy.StoreFirst(cfg,false) &&
            Policy.StoreFirst(cfg with{StoreRewards=true},false) &&
            !Policy.StoreFirst(cfg with{KeepAppearances=false,StoreRewards=true},true) &&
            !Policy.StoreFirst(cfg with{KeepAppearances=false,StoreRewards=true},false),
            "first-copy switch and separate unattended permission");

        var start=DateTimeOffset.UnixEpoch.AddDays(10);
        var stamp=new SupplyStamp(101,1,8,start.ToUnixTimeSeconds(),true,"Test");
        var bound=new SupplyPiece(101,1,8,"",stamp,false);
        var trade=bound with{Id=102,Slot=9,Receipt=stamp with{Item=102,Slot=9},Market=true,PriceCandidate=true};
        var prices=new Dictionary<SupplyStamp,VentureMarket.BellPrice>();
        Check(Policy.AfterListing(bound,[bound],prices) &&
            !Policy.AfterListing(trade,[bound],prices) &&
            !Policy.AfterListing(trade,[trade with{Block="Above market ceiling"}],prices) &&
            !Policy.AfterListing(bound with{Receipt=stamp with{At=stamp.At+1}},[bound],prices) &&
            !Policy.InRun(bound,[]),"only cleared receipts survive the bell, including a restock-only run");
        var market=new VentureMarket();
        var proof=new VentureMarket.BellPrice(1,53,trade.Receipt!,new(102,19000,4,20000,"53",start));
        prices.Add(trade.Receipt!,proof);
        Check(market.Record(proof,1,53,trade,cfg.SaleLimit,start) &&
            Policy.AfterListing(trade,[bound],prices) &&
            !Policy.AfterListing(trade with{Receipt=trade.Receipt! with{At=0}},[bound],prices),
            "confirmed low live comparison joins the same trip");
        var quote=market.Begin(1,53,[trade],start,prices);
        Check(VentureMarket.Approve([bound,trade],null,quote,1,53).Length==2 &&
            VentureMarket.Approve([bound,trade],null,quote,2,53).SequenceEqual([bound]) &&
            VentureMarket.Approve([trade with{Block="Protected"}],null,quote,1,53).Length==0,
            "final approval still requires owner, world, eligibility and price");

        var f=new SupplyForecast(20,146,10,0);
        Check(f.RestockBatch(cfg,203,203)==0 && f.RestockBatch(cfg,2203,203)==10 &&
            f.RestockBatch(cfg,2203,1998)==2 && f.RestockBatch(cfg,2203,2000)==0,
            "new seals enable a purchase only inside the reserve and remaining daily allowance");
        Check(f.RestockBatch(cfg with{Restock=7},85000,203)==0 &&
            (f with{Tokens=160}).RestockBatch(cfg,85000,203)==0 &&
            (f with{Unknown=1}).RestockBatch(cfg,85000,203)==0 &&
            f.RestockBatch(cfg with{Buy=false},85000,203)==0 &&
            f.RestockBatch(cfg with{Enabled=false},85000,203)==0,
            "healthy, unknown and unauthorized purchases stay off");
        Check(f.RestockBatch(cfg,85000,203)==99 && (f with{Tokens=245}).Buy(cfg,65200,302)==99 &&
            (f with{Tokens=480}).Buy(cfg,20000,537)==99 &&
            (f with{Tokens=480}).Buy(cfg with{BuyMaximum=false},20000,537)==0,
            "confirmed restock continues past the hourly target only in maximum mode");

        var clock=new WorkshopEstimate(1,"GBR","materials",207675,start);
        clock.Sample(start,207675,bags:17145);
        clock.Sample(start.AddSeconds(15),207670,bags:17150);
        clock.Sample(start.AddSeconds(30),207665,bags:17155);
        clock.Sample(start.AddMinutes(1),207651,bags:17169);
        Check(clock.ActiveEta==null && clock.Learning=="Pace 60/120s","do not project one early node over the whole list");
        clock.Sample(start.AddMinutes(11),207411,bags:17409);
        var active=clock.ActiveEta;
        clock.Sample(start.AddMinutes(12),207411,"Submarines");
        clock.Sample(start.AddMinutes(25),207411,bags:17409);
        Check(active>0 && clock.ActiveEta==active && clock.PerHour==1440 && clock.Breaks==840 &&
            clock.RemainingSeconds(true)>2*active && clock.WithPausesEta==null,
            "11 minutes gathering plus a 14 minute break leaves active pace unchanged");
        clock.Sample(start.AddSeconds(1502),204079,bags:17409);
        Check(clock.Samples==4 && clock.PerHour<1440 && clock.Left==204079,"saved stock refresh does not create gathered units");
        clock.Sample(start.AddSeconds(1504),204079,"Storage");
        clock.Sample(start.AddSeconds(1562),202079,bags:19409);
        Check(clock.Samples==4 && clock.PerHour<1440 && clock.Left==202079,"withdrawal during a pause updates quantity only");
        clock.Sample(start.AddSeconds(4500),200903,bags:20585);
        Check(clock.Active==3600 && clock.Breaks==900 && clock.PerHour==1440 &&
            clock.WithPausesEta>clock.ActiveEta,"a separate projection can include repeated interruptions");
        Check(WorkshopEstimate.Duration(243*3600,true)=="10d 3h" && WorkshopEstimate.Duration(243*3600)=="10 days 3h" &&
            WorkshopEstimate.Duration(10*3600,true)=="10h 00m","long durations cannot be confused with 10 hours");
        Check(WorkshopEstimate.Duration(106*3600,true)=="4d 10h" &&
            WorkshopEstimate.Duration(106*3600+367,true)=="4d 10h 06m 07s" &&
            WorkshopEstimate.Duration(86399.9,true)=="1d 0h" && WorkshopEstimate.Duration(59.1,true)=="1m" &&
            WorkshopEstimate.Duration(.1,true)=="1s","Goddess timer rolls over days, hours, minutes and seconds");
        Console.WriteLine($"PASS 937 · {checks} cleanup, price, restock and gathering timer checks");
    }
}
