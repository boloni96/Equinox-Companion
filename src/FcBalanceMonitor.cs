namespace EquinoxCompanion;

// Zero preserves the meaning of balances saved before automatic capture.
public enum FcBalanceSource { Manual, Company, Shop }

internal readonly record struct FcBalanceReading(ulong Owner,ulong Company,uint World,uint Territory,
    nint Window,FcBalanceSource Source,long Amount);

internal sealed class FcBalanceMonitor
{
    private VentureCreditBook? active;
    private FcBalanceReading? last;
    private DateTimeOffset started,seen;
    private bool accepted;

    // The FC header stores rank and rank progress alongside the balance.
    // Reject uninitialized headers and profiles for a different company.
    internal static long? Header(ReadOnlySpan<int> fields,int rank,string company,string? name)=>
        fields.Length>=10 && fields[3]==0 && rank>0 && fields[4]==rank && fields[9]>=0 &&
        !string.IsNullOrWhiteSpace(company) && string.Equals(company.Trim(),name?.Trim(),StringComparison.Ordinal)
            ?fields[9]:null;

    internal bool Observe(VentureCreditBook book,FcBalanceReading? reading,DateTimeOffset now)
    {
        if(reading is not {Owner:>0,Company:>0,World:>0,Territory:>0,Window:not 0,
            Source:FcBalanceSource.Company or FcBalanceSource.Shop,Amount:>=0 and <=uint.MaxValue} current)
        {
            last=null;
            return false;
        }
        bool restart=active!=book || last!=current || now<seen || now-seen>TimeSpan.FromSeconds(2);
        seen=now;
        if(restart)
        {
            active=book;
            last=current;
            started=now;
            accepted=false;
            return false;
        }
        // Empty panels can show a transient zero. An unchanged open panel
        // cannot continually move the baseline forward over newer receipts.
        if(accepted || (now-started).TotalMilliseconds<(current.Amount==0?1000:300))return false;
        accepted=true;
        string id=current.Company.ToString();
        var budget=book.Budgets.GetValueOrDefault(id)??new();
        var at=now.ToUnixTimeSeconds();
        if(at<budget.SavedAt)return false;
        var next=budget with{Balance=current.Amount,SavedAt=at,Source=current.Source,Since=0};
        if(next==budget)return false;
        book.Budgets[id]=next;
        return true;
    }
}
