namespace EquinoxCompanion;

// All records are local to this pairing. The observed FC balance belongs to
// the whole FC. Its hand-in history keeps the contributing characters separate.
public sealed record VentureCreditBudget
{
    public long Balance {get;init;}=-1;
    public FcBalanceSource Source {get;init;}
    public long SavedAt {get;init;}
    public long Since {get;init;}
    public int Price {get;init;}=100;
    public int Scope {get;init;}=1;
    public int DailyTanks {get;init;}
    public int Total {get;init;}=10;
    public int Garden {get;init;}
    public int Runs {get;init;}
    public bool Manual {get;init;}
    public int ItemLevel {get;init;}
    public int Percent {get;init;}
    public bool DailyOverride {get;init;}
    public int DailyIncome {get;init;}
    public int IncomeTeam {get;init;}=10;
}

public sealed record VentureCreditDay(long Day,string Character,int Gear,long Credits,int Unknown);
public sealed class VentureCreditBook
{
    public Dictionary<string,VentureCreditBudget> Budgets {get;set;}=[];
    public Dictionary<string,List<VentureCreditDay>> History {get;set;}=[];

    internal VentureCreditBook Copy()=>new()
    {
        Budgets=new(Budgets),
        History=History.ToDictionary(x=>x.Key,x=>new List<VentureCreditDay>(x.Value))
    };

    // Only the post-delivery receipt path can call this. A dropped item,
    // officer price, selected row or unconfirmed hand-in never books income.
    internal void Record(string company,string cid,long now,SupplyPiece sent,int credits,List<QuickReturn>? returns)
    {
        if(string.IsNullOrWhiteSpace(company) || company=="0" || string.IsNullOrWhiteSpace(cid) || now<=0)return;
        long day=now/86400;
        credits=Math.Max(0,credits);
        if(!History.TryGetValue(company,out var days))History[company]=days=[];
        days.RemoveAll(d=>d.Day<day-29);
        int index=days.FindLastIndex(d=>d.Day==day && d.Character==cid);
        if(index<0)days.Add(new(day,cid,1,credits,credits==0?1:0));
        else
        {
            var old=days[index];
            days[index]=old with{Gear=old.Gear+1,Credits=old.Credits+credits,Unknown=old.Unknown+(credits==0?1:0)};
        }
        if(Budgets.GetValueOrDefault(company) is {Balance:>=0} budget && now>=budget.SavedAt)
            Budgets[company]=budget with{Since=budget.Since+credits};

        // Attribute delayed turn-ins to the original Quick return. Posted,
        // stored and non-gear returns still count as zero in the denominator.
        if(credits==0 || returns==null || !sent.Verified || sent.Receipt is not {Quick:true} receipt)return;
        int which=returns.FindLastIndex(r=>r.Company==company && r.Retainer==receipt.Retainer &&
            r.Gear==sent.Id && r.At>=receipt.At-1 && r.At<=receipt.At+1);
        if(which>=0 && returns[which].Credits==0)returns[which]=returns[which] with{Credits=credits};
    }

    internal (int Gear,long Credits,int Unknown) Totals(string company,string? cid,long now,int days)
    {
        if(!History.TryGetValue(company,out var rows))return default;
        long end=now/86400;
        int gear=0,unknown=0;
        long credits=0;
        foreach(var row in rows)
        {
            if(row.Day>end || row.Day<=end-days || cid!=null && row.Character!=cid)continue;
            gear+=row.Gear;credits+=row.Credits;unknown+=row.Unknown;
        }
        return (gear,credits,unknown);
    }
}

internal readonly record struct VentureCreditSample(int Returns,int Retainers,int Delivered,long Credits,
    double Runs,bool Offers,bool Early)
{
    internal double PerReturn=>Returns>0?Credits/(double)Returns:0;
}

internal static class VentureCreditPolicy
{
    // Community measurements of Expert Delivery round half the item's
    // level before applying the multiplier. GC seals are a separate currency.
    internal static int Credits(uint itemLevel,bool hq=false)=>itemLevel is 0 or >65535?0:
        ((int)itemLevel+1)/2*(hq?6:3);
    internal static long Tanks(long credits,int price)=>price<=0 || credits<=0?0:credits/price;
    internal static long Demand(double daily,int days)=>daily>0 && double.IsFinite(daily) && days>0?
        (long)Math.Ceiling(daily*days):0;
    internal static long? RequiredQuick(double dailyTanks,int price,double perRetainerDailyCredits)=>
        dailyTanks<=0?0L:price<=0 || perRetainerDailyCredits<=0 || !double.IsFinite(perRetainerDailyCredits)?
            null:(long)Math.Ceiling(dailyTanks*price/perRetainerDailyCredits);
    internal static double PerQuick(VentureCreditBudget budget,VentureCreditSample sample)
    {
        if(budget.DailyOverride)return Math.Max(0,budget.DailyIncome)/(double)Math.Max(1,budget.IncomeTeam);
        double runs=budget.Runs>0?budget.Runs:sample.Runs;
        double perReturn=budget.Manual?Credits((uint)budget.ItemLevel)*budget.Percent/100d:sample.PerReturn;
        return runs*perReturn;
    }

    // Use the continuous replacement rate here. Project rounds purchases up once
    // for each time window, so a small fraction of one tank can shift the last day.
    internal static double? ReserveDays(long funds,double dailyCredits,double dailyTanks,int price)
    {
        double gap=dailyTanks*price-dailyCredits;
        return funds>=0 && gap>0 && double.IsFinite(gap)?funds/gap:null;
    }
    internal static (long Earned,long Tanks,long Net,long? Balance) Project(int days,double dailyCredits,
        double dailyTanks,int price,long funds)
    {
        long earned=(long)Math.Floor(dailyCredits*days);
        long tanks=Demand(dailyTanks,days);
        long net=earned-tanks*price;
        return (earned,tanks,net,funds<0?null:funds+net);
    }

    internal static VentureCreditSample Sample(IEnumerable<QuickReturn> returns,string company,long now,Func<uint,int> estimate)
    {
        var recent=returns.Where(r=>r.At>=now-7*86400 && r.At<=now).ToArray();
        var actual=recent.Where(r=>r.Company==company && !string.IsNullOrEmpty(company)).ToArray();
        // Before FC tracking was installed, only GC offers were recorded.
        // Show these solely as an explicitly conditional scenario, never
        // mixed into actual receipts, the balance, or a coverage guarantee.
        bool offers=actual.Length<24 && !actual.Any(r=>r.Credits>0) &&
            recent.Any(r=>r.Company==null && r.Gear is >0 && r.Offer>0);
        var sample=offers?recent.Where(r=>r.Company==null).ToArray():actual;
        if(sample.Length==0)return default;
        int retainers=sample.Select(r=>r.Retainer).Distinct().Count();
        long elapsed=now-sample.Min(r=>r.At)+3600;
        // Include downtime. A partial first day never predicts 24/7 activity.
        double days=Math.Clamp(elapsed/86400d,1,7);
        double runs=Math.Min(24,sample.Length/(days*retainers));
        var values=sample.Select(r=>offers?(r.Gear is >0 && r.Offer>0?estimate(r.Gear.Value):0):r.Credits).ToArray();
        return new(sample.Length,retainers,values.Count(v=>v>0),values.Sum(v=>(long)v),runs,
            offers,elapsed<86400 || sample.Length<24);
    }
}
