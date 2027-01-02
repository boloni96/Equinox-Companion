using System.Globalization;

namespace EquinoxCompanion;

internal sealed record VoyageReturnRequest(int Version,long Cursor,VoyageHaul[] Hauls);
internal sealed record VoyageReturnPage(int Version,long Cursor,bool More,VoyageHaul[] Hauls);
internal sealed record VoyageReturnCache(string Scope,long Cursor,VoyageHaul[] Hauls);
internal sealed record VoyageReturnResult(VoyageReturnCache Cache,bool More,string Error="");

// Only the ledger is exchanged. Raw open reports, stock credits, bag contents
// and permission flags have no place in this contract.
internal static class VoyageReturnSharing
{
    private readonly record struct Identity(string Company,uint Registration,long Returned);

    private static bool Id(string? value) => value is {Length:>0 and <=20} && value[0]!='0' &&
        ulong.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out var id) && id>0;

    private static bool TryIdentity(VoyageHaul? h,DateTimeOffset now,out Identity key)
    {
        key=default;
        if(h?.Receipt is not {Length:>0 and <=256} receipt || receipt.Any(char.IsControl) ||
           h.At==default || h.At>now.AddDays(1) || !(h.Historical && h.Owner=="") && !Id(h.Owner) ||
           h.Items is not {Count:>0 and <=20} ||
           h.Items.Any(p=>p.Key is 0 or >=1_000_000 || p.Value is <1 or >1_000_000))return false;
        // The name may contain '/' and can change. Keep it for display only.
        int a=receipt.IndexOf('/'), b=receipt.IndexOf('/',a+1), c=receipt.LastIndexOf('/');
        if(a<=0 || b<=a+1 || c<=b+1 || c==receipt.Length-1 || receipt[a+1]=='0' || receipt[c+1]=='0' ||
           receipt.AsSpan(b+1,c-b-1).IsWhiteSpace() || !Id(receipt[..a]) ||
           !uint.TryParse(receipt.AsSpan(a+1,b-a-1),NumberStyles.None,CultureInfo.InvariantCulture,out var registration) ||
           !long.TryParse(receipt.AsSpan(c+1),NumberStyles.None,CultureInfo.InvariantCulture,out var returned) ||
           returned>now.AddDays(1).ToUnixTimeSeconds())return false;
        key=new(receipt[..a],registration,returned);
        return true;
    }

    private static Dictionary<Identity,VoyageHaul> Index(IEnumerable<VoyageHaul> rows,DateTimeOffset now)
    {
        var oldest=now.AddDays(-180);
        var result=new Dictionary<Identity,VoyageHaul>();
        foreach(var row in rows)
        {
            if(row==null || row.At<oldest || !TryIdentity(row,now,out var key))continue;
            if(!result.TryGetValue(key,out var existing) || existing.Historical && !row.Historical)
                result[key]=row;
        }
        return result;
    }

    internal static VoyageHaul[] Merge(IEnumerable<VoyageHaul> shared,IEnumerable<VoyageHaul> local,DateTimeOffset now) =>
        Index(shared.Concat(local),now).Values.ToArray();

    internal static VoyageHaul[] Pending(IEnumerable<VoyageHaul> shared,IEnumerable<VoyageHaul> local,
        HashSet<string> companies,DateTimeOffset now)
    {
        if(companies.Count==0)return [];
        var known=Index(shared,now);
        return Index(local,now).Where(p=>companies.Contains(p.Key.Company) &&
                (!known.TryGetValue(p.Key,out var saved) || saved.Historical && !p.Value.Historical))
            .Select(p=>p.Value).OrderByDescending(h=>h.At).ToArray();
    }

    internal static HashSet<string> Companies(SharedRoster? roster)
    {
        var companies=new HashSet<string>(StringComparer.Ordinal);
        if(roster==null)return companies;
        foreach(var v in roster.Voyages??[])companies.Add(v.FcId);
        foreach(var v in roster.CachedVoyages??[])companies.Add(v.Data.FcId);
        foreach(var person in roster.People)
            foreach(var character in person.Characters)
            {
                if(character.FcMember!=false)companies.Add(character.FcId);
                foreach(var house in character.Houses)
                    if(house.Type=="Free Company house")companies.Add(house.FcId);
            }
        companies.RemoveWhere(id=>!Id(id));
        return companies;
    }

    private const long MaxCursor=9_007_199_254_740_991;
    internal static bool ValidPage(long cursor,VoyageReturnPage? page,DateTimeOffset now) =>
        cursor>=0 && page is {Version:1,Cursor:>=0 and <=MaxCursor,Hauls.Length:<=200} &&
        (page.Hauls.Length==0 ? !page.More && page.Cursor==cursor :
            page.Cursor>cursor && page.Hauls.All(h=>TryIdentity(h,now,out _)));

    internal static bool ValidCache(VoyageReturnCache? cache,string scope,DateTimeOffset now) =>
        cache is {Cursor:>=0 and <=MaxCursor,Hauls:not null} && cache.Scope==scope &&
        cache.Hauls.LongLength<=cache.Cursor && cache.Hauls.All(h=>TryIdentity(h,now,out _));

    // Read first, then publish only this installation's missing ledger entries.
    // Each reply includes new writes. Follow its cursor even for upload pages,
    // as another client may have committed before us. Checkpoint long backfills.
    internal static async Task<VoyageReturnResult> Exchange(VoyageReturnCache cache,VoyageHaul[] local,
        HashSet<string> companies,DateTimeOffset now,Func<VoyageReturnRequest,Task<VoyageReturnPage>> send,
        CancellationToken token)
    {
        long cursor=cache.Cursor;
        var changes=new List<VoyageHaul>();
        VoyageHaul[]? pending=null;
        int offset=0;
        bool more=true;
        for(int i=0;i<16;i++)
        {
            token.ThrowIfCancellationRequested();
            VoyageHaul[] upload=[];
            if(!more)
            {
                pending??=Pending(cache.Hauls.Concat(changes),local,companies,now);
                if(offset>=pending.Length)break;
                upload=pending[offset..Math.Min(offset+100,pending.Length)];
                offset+=upload.Length;
            }
            var page=await send(new(1,cursor,upload)).ConfigureAwait(false);
            if(!ValidPage(cursor,page,now))throw new InvalidDataException("Invalid Journal return history.");
            changes.AddRange(page.Hauls);
            cursor=page.Cursor;
            more=page.More;
        }
        var next=cursor==cache.Cursor && !cache.Hauls.Any(h=>h.At<now.AddDays(-180)) ? cache :
            new VoyageReturnCache(cache.Scope,cursor,Merge(cache.Hauls,changes,now));
        return new(next,more || pending==null || offset<pending.Length);
    }
}
