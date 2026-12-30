namespace EquinoxCompanion;

public sealed record GcRequest(int Job,uint Item,int Quantity,bool Done,bool Bonus,int Exp,int Seals,int Owned=0);
public sealed record GcDailyList(long Captured,long Reset,bool Officer,GcRequest[] Rows);

// Only the selected jobs travel with the carrier's paired observation. The
// second client must independently match them to its own copy of today's list.
public sealed record GcDeliveryOffer(string Session,string CarrierClient,long Reset,bool Hq,
    string Account,Dictionary<string,string> Requests)
{
    internal static string Key(GcRequest r)=>FormattableString.Invariant($"{r.Job}/{r.Item}/{r.Quantity}");
    internal static string Selection(IEnumerable<GcRequest> rows)=>
        string.Join(",",rows.OrderBy(r=>r.Job).Select(Key));

    internal GcRequest[]? Resolve(string content,GcDailyList? list,long now)
    {
        if(!GcRequestPolicy.Today(list,now) || list!.Reset!=Reset || Requests==null ||
            !Requests.TryGetValue(content,out var jobs) || string.IsNullOrEmpty(jobs))return null;
        var selected=jobs.Split(',');
        var matching=list.Rows.Where(r=>selected.Contains(Key(r))).ToArray();
        if(matching.Length==0 || Selection(matching)!=jobs)return null;
        return matching.Where(r=>!r.Done).ToArray();
    }

    internal bool Matches(string session,string carrier,string account,long now)=>
        Session==session && !string.IsNullOrEmpty(session) && CarrierClient==carrier && !string.IsNullOrEmpty(carrier) &&
        Account==account && !string.IsNullOrEmpty(account) && Reset==GcRequestPolicy.NextReset(now) &&
        Requests is {Count:>0} && Requests.All(x=>ulong.TryParse(x.Key,out var cid) && cid>0 &&
            x.Value is {Length:>0 and <=180});

    internal static bool Finished(string expected,string session,string status,int index,int legs,
        bool stopped,bool paused)=>!string.IsNullOrEmpty(expected) && expected==session &&
        status=="complete" && !stopped && !paused && legs>0 && index==legs;
}

internal static class GcRequestPolicy
{
    // Supply and provisioning roll at 20:00 UTC, independently of roulettes.
    internal static long NextReset(long unix)=>unix-unix%86400+(unix%86400<72000?72000:158400);

    internal static bool Valid(GcRequest[]? rows)=>rows is {Length:>0 and <=11} &&
        rows.All(r=>r is {Job:>=8 and <=18,Item:>0 and <500000,Quantity:>0 and <=9999,
            Owned:>=0 and <=1000000,Exp:>=0,Seals:>=0}) &&
        rows.Select(r=>r.Job).Distinct().Count()==rows.Length;

    internal static bool Today(GcDailyList? list,long now)=>list!=null && list.Reset==NextReset(now) &&
        list.Captured>=list.Reset-86400 && list.Captured<list.Reset && list.Captured<=now+60 && Valid(list.Rows);

    // A sync during a character change can replace a snapshot. Include only
    // freshly read lists that still agree with the jobs and items we saw.
    internal static bool ConfirmedScan(GcDailyList? scanned,GcDailyList? current,long now)=>
        Today(scanned,now) && Today(current,now) && current!.Captured>=scanned!.Captured && scanned.Rows.Length==current.Rows.Length &&
        scanned.Rows.All(row=>current.Rows.Any(live=>live.Job==row.Job && live.Item==row.Item &&
            live.Quantity==row.Quantity && (!row.Done || live.Done)));

    internal static bool CompleteTimers(int expected,int seen)=>expected!=0 && expected==seen;

    // A character can complete jobs between planning the route and reaching
    // the officer. A changed request invalidates the stop, even if others match.
    internal static GcRequest[]? Pending(GcRequest[] selected,GcRequest[] today,long reset,long now)
    {
        if(reset!=NextReset(now) || !Valid(selected) || !Valid(today))return null;
        var pending=new List<GcRequest>(selected.Length);
        foreach(var row in selected)
        {
            var live=today.FirstOrDefault(r=>r.Job==row.Job);
            if(live==null || live.Item!=row.Item || live.Quantity!=row.Quantity)return null;
            if(!row.Done && !live.Done)pending.Add(live);
        }
        return pending.ToArray();
    }

    // Counting the same bag snapshot once per job would understate a repeated request.
    internal static Dictionary<uint,int> Need(IEnumerable<GcRequest> rows,bool useOwned=true)=>
        rows.Where(r=>!r.Done).DistinctBy(r=>r.Job).GroupBy(r=>r.Item)
            .Select(g=>(Item:g.Key,Count:g.Sum(r=>r.Quantity)-(useOwned?g.Max(r=>r.Owned):0)))
            .Where(x=>x.Count>0).ToDictionary(x=>x.Item,x=>x.Count);

    // The main character's bags are allocated by CraftingPreparation, only once,
    // including when that character is one of today's recipients.
    internal static Dictionary<uint,int> Combine(string main,IEnumerable<(string Id,GcRequest[] Rows)> members)=>
        members.DistinctBy(m=>m.Id).SelectMany(m=>Need(m.Rows,m.Id!=main))
            .GroupBy(e=>e.Key).ToDictionary(g=>g.Key,g=>g.Sum(e=>e.Value));

    internal static GcDailyList Save(GcDailyList? old,long now,bool officer,GcRequest[] rows)
    {
        if(!Valid(rows))throw new ArgumentException("Waiting for a complete GC list.");
        var latest=rows.OrderBy(x=>x.Job).ToArray();
        if(Today(old,now))
        {
            // An earlier, completed hand-in cannot become outstanding again before reset.
            if(old!.Rows.Any(a=>!latest.Any(b=>a.Job==b.Job && a.Item==b.Item && a.Quantity==b.Quantity)))
                throw new InvalidOperationException("The requests changed. Reopen the GC list and check the daily reset.");
            for(int i=0;i<latest.Length;i++)
                if(old.Rows.FirstOrDefault(r=>r.Job==latest[i].Job) is {} prior)
                    latest[i]=(!officer && old.Officer?prior with{Owned=latest[i].Owned}:latest[i]) with
                        {Done=prior.Done || latest[i].Done};
            officer|=old.Officer;
            if(old.Officer==officer && old.Rows.SequenceEqual(latest))return old;
        }
        return new(now,NextReset(now),officer,latest);
    }
}
