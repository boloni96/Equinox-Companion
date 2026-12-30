using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class VentureDispatch1025Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Dispatch funding · "+reason);
            checks++;
        }

        var cfg=new SupplySettings(Enabled:true,Buy:true,Deliver:true,Target:24,Restock:4,Recover:4,
            Resume:8,Reserve:3,KeepSeals:10,Batch:200,Daily:2000,SaleLimit:25000);
        var idle=new VentureRetainer("1","Archer",5,1,0,0);
        var away=idle with{Id="2",Task=343,Return=101};
        var returned=away with{Return=100};
        int Due(VentureRetainer r)=>SupplyForecast.CostDue(r,2,100);
        Check(Due(idle)==2 && Due(returned)==2,"idle or due exactly now");
        Check(Due(away)==0 && Due(away with{Return=0})==0 && Due(idle with{Job=0})==0,"away, unconfirmed or no job");
        var f=new SupplyForecast(3*2/18d,2,3,0){DispatchCost=Due(idle)+Due(away)+Due(away with{Id="3"})};
        Check(f.Hours==6 && !f.Below(cfg.Restock) && f.For(cfg.Reserve)==1,"three 18-hour orders, six hours in bags");
        Check(f.NeedsRestock(cfg) && f.DispatchGap(cfg)==1 && !f.CanSpend(cfg,2),"two cannot fund two plus reserve");
        foreach(int seals in new[]{41772,9489})
        {
            Check(!f.NeedsDeliveryForRestock(cfg,seals,0,false),"existing seals first");
            Check(f.RestockBatch(cfg with{BuyMaximum=false},seals,0)==6,"optional hourly cap buys six to reach eight");
            Check(VentureSupplyPolicy.MatchReceipt(2,8,seals,seals-1200,6),"verified spend");
        }
        var pair=new SupplyForecast(2*2/18d,2,2,0);
        Check(!pair.NeedsRestock(cfg) && pair.RestockBatch(cfg,1829,0)==0,"no extra trip while both away");
        var two=pair with{DispatchCost=4};
        Check(two.DispatchGap(cfg)==3 && two.RestockBatch(cfg,1829,0)==9,"buy nine when both return");
        Check(!two.NeedsDeliveryForRestock(cfg,1829,0,false),"two returning retainers already funded");
        Check((f with{Tokens=3}).DispatchGap(cfg)==0 && !(f with{Tokens=3}).NeedsRestock(cfg),
            "exact dispatch cost and protected balance");
        Check((f with{DispatchCost=6,Tokens=6}).DispatchGap(cfg)==1,"reserve covers the entire round");
        var one=new SupplyForecast(2/18d,2,1,0){DispatchCost=2};
        Check(one.RestockBatch(cfg,210,0)==1,"single long venture");
        Check(one.RestockBatch(cfg with{Target=8,BuyMaximum=false},210,0)==1,"hourly target smaller than one dispatch plus reserve");
        Check(!f.NeedsDeliveryForRestock(cfg,210,0,false) && f.RestockBatch(cfg,210,0)==1,"exactly one affordable");
        Check(f.NeedsDeliveryForRestock(cfg,209,0,false) && f.RestockBatch(cfg,209,0)==0,"ten seals protected");
        Check(two.NeedsDeliveryForRestock(cfg,410,0,false) && !two.NeedsDeliveryForRestock(cfg,610,0,false),
            "partial funds for two ready orders");
        Check(!two.NeedsDeliveryForRestock(cfg,410,1998,false) && two.RestockBatch(cfg,410,1998)==2,
            "a daily limit cannot be fixed by handing in more gear");
        Check(!two.NeedsDeliveryForRestock(cfg,10,2000,false) && two.RestockBatch(cfg,5000,2000)==0,"daily cap");
        Check(two.RestockBatch(cfg with{Batch=1},1829,0)==1,"batch cap");
        Check(!f.NeedsDeliveryForRestock(cfg with{Deliver=false},10,0,false),"delivery permission");
        foreach(var blocked in new[]{cfg with{Buy=false},cfg with{Enabled=false},cfg with{Reserve=5}})
            Check(f.RestockBatch(blocked,9489,0)==0 && !f.NeedsDeliveryForRestock(blocked,10,0,false) &&
                !f.CanRetryDispatch(blocked,2),"unapproved or invalid settings");
        foreach(var unknown in new[]{f with{Unknown=1},f with{Tokens=-1},f with{Rate=0}})
            Check(!unknown.NeedsRestock(cfg) && !unknown.CanRetryDispatch(cfg,2) &&
                !unknown.NeedsDeliveryForRestock(cfg,10,0,false),"unknown assignment, inventory or rate");
        Check(f.NeedsDeliveryForRestock(cfg,10,0,false) && !f.CanRetryDispatch(cfg,2),"no dispatch before purchase");
        Check(f.RestockBatch(cfg,1010,0)==5 && (f with{Tokens=7}).CanRetryDispatch(cfg,2),
            "fresh seals can fund the withheld order");
        Check(!VentureSupplyPolicy.MatchReceipt(2,7,1010,210,5),"mismatched purchase receipt");
        var task=new VenturePlanReport.TaskInfo(343,"Field Exploration I",2,1080,"");
        var prediction=VenturePlanReport.Predict(new(idle),100,new(true,VentureMode.Level),null,null,task,
            false,false,49,2,f,cfg);
        Check(prediction.Action.Contains("restock") && prediction.Check.Contains("reserve"),"report explains the gap");
        Console.WriteLine($"Venture dispatch 1025 · {checks} checks passed");
    }
}
