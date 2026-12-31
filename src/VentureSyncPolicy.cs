using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EquinoxCompanion;

// Only c/ entries are replaceable observations. Plans, orders and progress
// must always complete their Journal exchange before a run can start.
internal sealed class VentureSyncPolicy
{
    private sealed record Edit(string Id,string? Previous,string Value);
    private Dictionary<string,string> sent=[];
    private DateTimeOffset retryRosters;
    private long nextGcSweep;
    private static bool RosterKey(string id)=>id.StartsWith("c/",StringComparison.Ordinal);

    // Keep every other roster field, even those written by a newer client. A
    // carrier's handoff and its own list can have different reset times.
    private static string WithoutExpiredGc(string raw,long utc)
    {
        if(utc<=0 || string.IsNullOrEmpty(raw) ||
            (!raw.Contains("\"GcRequests\"") && !raw.Contains("\"GcAfterDelivery\"")))return raw;
        try
        {
            if(JsonNode.Parse(raw) is not JsonObject roster)return raw;
            bool Expire(string key)=>roster[key] is JsonObject entry && entry["Reset"] is JsonValue reset &&
                reset.TryGetValue<long>(out var end) && end>0 && end<=utc && roster.Remove(key);
            bool changed=Expire(nameof(VentureRoster.GcRequests));
            changed|=Expire(nameof(VentureRoster.GcAfterDelivery));
            return changed?roster.ToJsonString():raw;
        }
        catch(JsonException){return raw;}
        catch(ArgumentException){return raw;} // Duplicate properties in an unreadable cache entry.
    }

    // Once per paired book on activation and at the daily boundary. Baseline
    // must keep Journal's exact value until the conditional edit is confirmed.
    public bool ExpireGcLists(VentureBook book,long utc)
    {
        if(utc<nextGcSweep)return false;
        nextGcSweep=GcRequestPolicy.NextReset(utc);
        bool changed=false;
        foreach(var (id,raw) in book.Local)
        {
            if(!RosterKey(id))continue;
            var clean=WithoutExpiredGc(raw,utc);
            if(clean==raw)continue;
            book.Local[id]=clean;
            changed=true;
        }
        return changed;
    }

    // Match Journal's bell snapshot validation. A missing gear reading is -1.
    public static VentureRetainer CleanGear(VentureRetainer row)
    {
        static int Stat(int n)=>n is >=-1 and <=65535?n:-1;
        return row with{Gear=Stat(row.Gear),Gathering=Stat(row.Gathering),Perception=Stat(row.Perception)};
    }
    public static bool ValidRoster(VentureRoster? data)
    {
        if(data is not {Tokens:>=0 and <=10000000,Free:>=0 and <=140,Seen:>0 and <=253402300799,Rows.Length:<=10})return false;
        var ids=new HashSet<string>();
        foreach(var row in data.Rows)
            if(row is not {Id.Length:>0 and <=20,Name.Length:>0 and <=64,Job:>=0 and <=255,Level:>=0 and <=255,
                    Task:<=65535,Return:>=0 and <=253402300799,Gear:>=-1 and <=65535,Gathering:>=-1 and <=65535,Perception:>=-1 and <=65535}
                || row.Id[0]=='0' || !row.Id.All(char.IsAsciiDigit) || !ids.Add(row.Id) || row.Name.Any(c=>c<' '))return false;
        return true;
    }

    // An earlier build could persist a partial bell read and retry it forever.
    // Recover optional stats first. Never guess which of two duplicate slots is real.
    public static int RepairRosters(VentureBook book,long utc=0)
    {
        static VentureRoster? Read(string raw)
        {
            if(string.IsNullOrWhiteSpace(raw))return null;
            try{return JsonSerializer.Deserialize<VentureRoster>(raw);}
            catch(JsonException){return null;}
        }
        int repaired=0;
        foreach(var (key,raw) in book.Local.Where(x=>RosterKey(x.Key)).ToArray())
        {
            var previous=book.Baseline.GetValueOrDefault(key);
            if(raw==previous)continue;
            var data=Read(raw);
            // Restarted between expiry and confirmation. Keep a cleanup-only
            // edit byte-for-byte, including fields this build doesn't know.
            if(previous!=null && ValidRoster(data) && raw==WithoutExpiredGc(previous,utc))continue;
            if(data?.Rows!=null && data.Rows.All(x=>x!=null))
                data=data with{Rows=data.Rows.Select(CleanGear).ToArray()};
            if(ValidRoster(data))
            {
                // Emit required fields even for older snapshots without gear stats.
                var normalized=JsonSerializer.Serialize(data);
                if(raw==normalized)continue;
                book.Local[key]=normalized;
            }
            else if(previous!=null && ValidRoster(Read(previous)))book.Local[key]=previous;
            else book.Local.Remove(key);
            repaired++;
        }
        return repaired;
    }

    public bool Pending(VentureBook book,DateTimeOffset now)=>book.Local.Any(x=>Due(book,x,now));
    private bool Due(VentureBook book,KeyValuePair<string,string> item,DateTimeOffset now)=>
        book.Baseline.GetValueOrDefault(item.Key)!=item.Value && (now>=retryRosters || !RosterKey(item.Key));
    public bool RostersWaiting(VentureBook book,DateTimeOffset now)=>now<retryRosters &&
        book.Local.Any(x=>RosterKey(x.Key) && book.Baseline.GetValueOrDefault(x.Key)!=x.Value);

    public byte[] Prepare(VentureBook book,DateTimeOffset now)
    {
        var edits=book.Local.Where(x=>Due(book,x,now))
            .OrderBy(x=>x.Key.StartsWith("p/",StringComparison.Ordinal) && x.Value!="null"?0:RosterKey(x.Key)?2:1)
            .Take(80).Select(x=>new Edit(x.Key,book.Baseline.GetValueOrDefault(x.Key),x.Value)).ToList();
        // Measure the exact web JSON we send, including escaped inner values.
        var bytes=JsonSerializer.SerializeToUtf8Bytes(edits,JsonSerializerOptions.Web);
        while(edits.Count>1 && bytes.Length>110000)
        {
            edits.RemoveRange(edits.Count/2,edits.Count-edits.Count/2);
            bytes=JsonSerializer.SerializeToUtf8Bytes(edits,JsonSerializerOptions.Web);
        }
        sent=edits.ToDictionary(x=>x.Id,x=>x.Value);
        return bytes;
    }
    public bool CompleteReply(Dictionary<string,string> remote)=>sent.Keys.All(remote.ContainsKey);
    public bool RetrySettingsOnly(HttpStatusCode? status,DateTimeOffset now)
    {
        if(status!=HttpStatusCode.BadRequest || !sent.Keys.Any(RosterKey))return false;
        sent.Clear();
        retryRosters=now.AddMinutes(1);
        return true;
    }

    public (bool Changed,bool Conflict) Merge(VentureBook book,Dictionary<string,string> remote,long utc=0)
    {
        bool changed=false,conflict=false;
        var next=new Dictionary<string,string>(remote);
        foreach(var (id,value) in remote)
        {
            var previous=book.Baseline.GetValueOrDefault(id);
            var submitted=sent.TryGetValue(id,out var edit)?edit:previous;
            if(submitted==value)continue;
            var local=book.Local.GetValueOrDefault(id);
            var incoming=value;
            if(RosterKey(id) && utc>0)
            {
                // A late reply or an offline client can still send yesterday's
                // data. Clean only the local copy so the next sync removes it.
                incoming=WithoutExpiredGc(value,utc);
                if(previous!=null)
                {
                    var cleanPrevious=WithoutExpiredGc(previous,utc);
                    // A cleanup racing a fresh scan or bell observation isn't
                    // a competing edit. Rebase real work on the cleaned value.
                    if(value!=previous && incoming==cleanPrevious && local!=null && local!=previous)continue;
                    if(local==cleanPrevious && (cleanPrevious!=previous ||
                        submitted!=null && submitted!=local && WithoutExpiredGc(submitted,utc)==local))
                    {
                        book.Local[id]=incoming;
                        changed=true;
                        continue;
                    }
                }
            }
            if(local!=submitted)
            {
                // A deferred or concurrent edit must still compare against its original
                // version. Otherwise a later batch could overwrite a newer paired edit.
                if(local!=value)
                {
                    if(previous==null)next.Remove(id);
                    else next[id]=previous;
                }
                continue;
            }
            if(submitted!=previous)conflict=true;
            book.Local[id]=incoming;
            changed=true;
        }
        changed|=book.Baseline.Count!=next.Count || next.Any(x=>book.Baseline.GetValueOrDefault(x.Key)!=x.Value);
        book.Baseline=next;
        return (changed,conflict);
    }
}
