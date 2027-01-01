using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class VentureReserve1071Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int count=0;
        void Check(bool ok,string scenario)
        {
            if(!ok)throw new InvalidOperationException("Venture reserve · "+scenario);
            count++;
        }
        var cfg=new SupplySettings(Enabled:true,Buy:true,Deliver:true,Target:24,Restock:4,Recover:4,
            Resume:8,Reserve:3,KeepSeals:10,Batch:200,Daily:2000)
            {BuyMaterials=true,MaterialHours=48,MaterialDailySeals=1000000};
        var locked=cfg with{UseReserveForAssignments=false};
        var level=new VentureOrder(true,VentureMode.Level){QuickAtTen=true};
        var due=new VentureRetainer("1","Test retainer",5,9,344,100);
        Check(SupplyForecast.RepriceReturn(level,due,100),"wait for low level reward");
        Check(!SupplyForecast.RepriceReturn(level,due,99) && !SupplyForecast.RepriceReturn(level,due with{Return=0},100),
            "ignore future and unverified returns");
        Check(!SupplyForecast.RepriceReturn(level with{Enabled=false},due,100) &&
            !SupplyForecast.RepriceReturn(level with{QuickAtTen=false},due,100) &&
            !SupplyForecast.RepriceReturn(level,due with{Level=11},100),"only transitioning orders");
        var old=new SupplyForecast(2.0/18,2,1,0){DispatchCost=2};
        Check(old.For(3)==1 && VentureMaterialPolicy.LimitVentures(cfg,old,6)==4,"old rate before collection");
        var sirhere=new SupplyForecast(2,6,1,0){DispatchCost=2};
        Check(sirhere.For(3)==6 && sirhere.DispatchGap(cfg)==2 && sirhere.UsesReserve(cfg,2),"new Quick reserve");
        Check(!sirhere.CanAssign(locked,2,true) && !sirhere.CanAssign(cfg,2,false),"strict mode and ineligible assignment");
        Check(!VentureMaterialPolicy.Covered(cfg,sirhere,false),"no premature materials");
        Check(sirhere.RestockBatch(cfg,556,4)==2 && sirhere.DispatchSealShortfall(locked,556)==0,
            "remaining seals cover two more");
        Check((sirhere with{Tokens=4,DispatchCost=0}).RestockBatch(cfg,556,4)==2,"after assignment");
        Check((sirhere with{Tokens=0,DispatchCost=0}).RestockBatch(cfg,1356,0)==6,"defer the first trip until after Quick");
        var caelen=new SupplyForecast(4,7,2,0){DispatchCost=4};
        Check(caelen.DispatchGap(cfg)==9 && caelen.For(3)==12 && caelen.UsesReserve(cfg,2),"first Quick despite low coverage");
        Check((caelen with{Tokens=5}).UsesReserve(cfg,2) && caelen.CanAssign(cfg,4,true),"second Quick despite low coverage");
        Check(caelen.DispatchSealShortfall(cfg,29)==0 && caelen.DispatchSealShortfall(locked,29)==1781,"dispatch shortfall by policy");
        var after=caelen with{Tokens=3,DispatchCost=0};
        Check(after.NeedsRestock(cfg) && after.NeedsDeliveryForRestock(cfg,29,0,false) &&
            after.RestockBatch(cfg,29,0)==0 && !VentureMaterialPolicy.Covered(cfg,after,false),"recheck eligible gear, no imaginary seals");
        Check(after.RestockBatch(cfg,209,0)==0 && after.RestockBatch(cfg,210,0)==1 &&
            after.RestockBatch(cfg,9999,2000)==0 && after.RestockBatch(cfg with{Buy=false},9999,0)==0,
            "preserve seal minimum, daily cap and permission");
        Check(VenturePlanReport.SpendingBlock(7,2,caelen,cfg,true)=="" &&
            VenturePlanReport.SpendingBlock(7,2,caelen,cfg,false).Contains("reserve"),"only enabled assignments and approved helpers");
        Check(!string.IsNullOrEmpty(VenturePlanReport.SpendingBlock(1,2,caelen,cfg,true)) &&
            !string.IsNullOrEmpty(VenturePlanReport.SpendingBlock(-1,2,caelen,cfg,true)) &&
            !string.IsNullOrEmpty(VenturePlanReport.SpendingBlock(7,2,caelen with{Unknown=1},cfg,true)),
            "actual cost, missing inventory and unknown orders");
        var helpers=new SupplyForecast(4,4,2,0){DispatchCost=4};
        int budget=0;
        Check(VentureSupplyPolicy.HelperCount(cfg,helpers,2,default,0,0)==2 &&
            VentureSupplyPolicy.HelperCount(locked,helpers,2,default,0,0)==0,"use reserve for Quick helpers");
        Check(VentureSupplyPolicy.HelperCount(cfg,helpers with{Tokens=1},2,default,0,0)==0 &&
            VentureSupplyPolicy.HelperCount(cfg with{Assist=false},helpers,2,default,0,0)==0,
            "real token and permission limits");
        Check(VentureSupplyPolicy.FundHelper(2,2,ref budget) && !VentureSupplyPolicy.FundHelper(1,2,ref budget),
            "equal cost swap allowed, no theft from a second order");
        budget=1;
        Check(VentureSupplyPolicy.FundHelper(1,2,ref budget) && budget==0 &&
            !VentureSupplyPolicy.FundHelper(1,2,ref budget),"use each extra Venture once");
        Check(VentureSupplyPolicy.HelperCount(cfg,helpers,2,new(10,9500,0),0,0)>0 &&
            VentureSupplyPolicy.HelperCount(cfg,helpers,2,new(10,3000,0),0,0)==0,"profitable vs loss-making recovery");
        for(int mask=0;mask<16;mask++)
            Check(SupplyForecast.RecheckAfterBell((mask&1)!=0,(mask&2)!=0,(mask&4)!=0,(mask&8)!=0)==
                (mask is 1 or 2 or 3),"one stock check after the bell "+mask);
        Console.WriteLine($"PASS Venture reserve 1071 · {count} checks");
    }
}
