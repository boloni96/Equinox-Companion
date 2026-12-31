using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Report=EquinoxCompanion.VenturePlanReport;

internal static class VentureReturnFundingTests
{
    [ModuleInitializer] internal static void Run()
    {
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Next Venture funding · "+reason);
        }

        var cfg=new SupplySettings(Enabled:true,Buy:true,Deliver:true,Restock:4,Reserve:3,
            KeepSeals:10,Batch:200,Daily:2000);
        var owner=new SupplyOwner(1,9,1356,50000,[]);
        var row=new VentureRetainer("1","GLA",1,6,344,200);
        var first=default(VentureReturnCost).Include(row with{Return=300},2,100)
            .Include(row,2,100).Include(row with{Return=100},2,100).Include(row with{Task=0},2,100);
        var f=new SupplyForecast(2/18d,2,1,0){NextReturn=first};
        Check(first.At==200 && first.Cost==2 && f.ReturnGap(cfg)==1,"one more needed on return");
        Check(!f.NeedsRestock(cfg) && f.RestockBatch(cfg,owner.Seals,0)==0,"no extra visit while away");
        var preview=Report.PreviewReturn(f,cfg,owner,0,100,false,0);
        var task=new Report.TaskInfo(344,"Field Exploration II",2,1080,"");
        var prediction=Report.Predict(new(row),100,new(true,VentureMode.Level),null,null,task,
            false,false,106,2,f,cfg,preview);
        Check(prediction.Check=="" && prediction.Action.Contains("On return") &&
            prediction.Action.Contains("restock up to 6") && prediction.Action.Contains(task.Name),
            "full affordable restock before assignment");
        Check((f with{DispatchCost=2}).RestockBatch(cfg,owner.Seals,0)==6,"same quote once due");
        Check(Report.PreviewReturn(f,cfg with{BuyMaximum=false},owner,0,100,false,0)?.Action.Contains("up to 1 ")==true,
            "hourly cap can still cover the reserve");
        Check(Report.PreviewReturn(f,cfg,owner with{Seals=209},0,100,false,0)?.Action.Contains("Expert Delivery")==true,
            "honour seal floor and check turn-ins");
        Check(Report.PreviewReturn(f,cfg with{Buy=false},owner,0,100,false,0)==null &&
            Report.PreviewReturn(f,cfg with{Enabled=false},owner,0,100,false,0)==null &&
            Report.PreviewReturn(f with{Unknown=1},cfg,owner,0,100,false,0)==null,"no unauthorized forecast");
        Check(Report.PreviewReturn(f,cfg,owner,0,100,true,0)?.Check.Contains("Review")==true &&
            Report.PreviewReturn(f,cfg,owner,0,100,false,201)?.Check.Contains("retry")==true,
            "respect pending receipts and retries");
        Check(Report.PreviewReturn(f,cfg,owner,2000,100,false,0)?.Check.Contains("daily")==true &&
            Report.PreviewReturn(f with{NextReturn=new(86400,2)},cfg,owner,2000,100,false,0)?.Check=="",
            "purchase cap resets on UTC day boundary");
        var pair=f with{NextReturn=first.Include(row with{Id="2"},2,100),Tokens=3,Rate=4/18d,Active=2};
        Check(pair.ReturnGap(cfg)==2 && (pair with{DispatchCost=2}).ReturnGap(cfg)==0,
            "one estimate for simultaneous returns, ready orders take precedence");
    }
}
