using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;

internal static class VentureMaximum1026Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Maximum Venture restock · "+why);
            checks++;
        }

        // Existing settings on disk predate BuyMaximum.
        var cfg=JsonSerializer.Deserialize<SupplySettings>(
            """{"Enabled":true,"Buy":true,"Deliver":true,"Target":24,"Restock":4,"Recover":4,"Resume":8,"Reserve":3,"KeepSeals":10,"Batch":200,"Daily":2000}""")!;
        Check(cfg.Valid() && cfg.BuyMaximum && cfg.KeepSeals==10 && cfg.Batch==200 && cfg.Daily==2000,
            "existing settings preserve spending limits and default to maximum");
        var capped=cfg with{BuyMaximum=false};
        Check(JsonSerializer.Deserialize<SupplySettings>(JsonSerializer.Serialize(capped))==capped,
            "explicit hourly cap survives reload");
        var ready=new SupplyForecast(3*2/18d,2,3,0){DispatchCost=2};
        Check(ready.TargetTokens(cfg)==8 && ready.RestockBatch(capped,41772,0)==6,"hourly cap is opt-in");
        Check(ready.PurchaseTotal(cfg,41772,0)==208 && ready.RestockBatch(cfg,41772,0)==200,
            "whole visit vs first batch");
        Check(!ready.NeedsDeliveryForRestock(cfg,41772,0,false),"enough seals without delivering gear");

        void Visit(int seals,int expected,int left,params int[] batches)
        {
            var f=ready;
            int today=0;
            Check(f.PurchaseTotal(cfg,seals,today)==expected,"visit preview");
            foreach(int batch in batches)
            {
                int n=f.RestockBatch(cfg,seals,today,started:today>0);
                Check(n==batch && n<=cfg.Batch && seals-200*n>=cfg.KeepSeals,"authorized batch "+batch);
                Check(VentureSupplyPolicy.MatchReceipt(f.Tokens,f.Tokens+n,seals,seals-200*n,n),"receipt");
                today+=n;seals-=200*n;
                f=f with{Tokens=f.Tokens+n};
            }
            Check(today==expected && seals==left && f.Tokens==2+expected &&
                f.RestockBatch(cfg,seals,today,started:true)==0,"stop at last affordable whole Venture");
        }
        Visit(41772,208,172,200,8);
        Visit(9489,47,89,47);
        Visit(1829,9,29,9);
        Visit(90000,449,200,200,200,49);
        Visit(410,2,10,2);
        Visit(209,0,209);
        var after=ready with{Tokens=202};
        Check(!after.NeedsRestock(cfg) && after.RestockBatch(cfg,1772,200)==0 &&
            after.RestockBatch(cfg,1772,200,started:true)==8,"continue a verified visit without waking a fresh one");
        Check(!VentureSupplyPolicy.MatchReceipt(2,201,41772,1772,200) &&
            !VentureSupplyPolicy.MatchReceipt(2,202,41772,1972,200),"require both deltas");
        Check(after.RestockBatch(cfg with{Daily=205},1772,200,true)==5 &&
            after.RestockBatch(cfg with{Batch=3},1772,200,true)==3 &&
            after.RestockBatch(cfg with{KeepSeals=1000},1772,200,true)==3,"recheck each limit for the next batch");
        Check(ready.PurchaseTotal(cfg,41772,1998)==2 && ready.Buy(cfg,41772,2000)==0,
            "daily allowance across visits");
        Check((after with{Tokens=64998}).Buy(cfg,1772,200)==2 &&
            (after with{Tokens=65000}).Buy(cfg,1772,200)==0,"inventory cap");
        foreach(var forbidden in new[]{cfg with{Buy=false},cfg with{Enabled=false},cfg with{Daily=0},cfg with{Batch=0}})
            Check(after.RestockBatch(forbidden,1772,200,true)==0,"permissions and valid limits throughout");
        Check(after.Buy(cfg,1772,-1)==0 && after.Buy(cfg,-1,200)==0 &&
            (after with{Tokens=-1}).Buy(cfg,1772,200)==0 && (after with{Unknown=1}).Buy(cfg,1772,200)==0,
            "unknown balances or tasks cannot spend");
        Console.WriteLine($"Maximum Venture restock 1026 · {checks} checks passed");
    }
}
