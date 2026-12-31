namespace EquinoxCompanion;

public sealed record GcRequest(int Job,uint Item,int Quantity,bool Done,bool Bonus,int Exp,int Seals,int Owned=0,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? HqOwned=null);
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
            Owned:>=0 and <=1000000,Exp:>=0,Seals:>=0} &&
            (r.HqOwned is not int high || high>=0 && high<=r.Owned)) &&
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

    internal static string Sections(IEnumerable<GcRequest> rows)
    {
        int supply=0,provisioning=0;
        foreach(var row in rows)if(row.Job<16)supply++;else provisioning++;
        return $"Supply {supply} · Provisioning {provisioning}";
    }

    internal static bool ManualRead((ulong Owner,long Day,uint Id) panel,ulong current,long day,
        bool busy,uint copied)=>!busy && current!=0 && panel.Owner==current && day>0 && panel.Day==day &&
        panel.Id!=0 && panel.Id!=copied;

    internal static bool CoversJobs(int expected,GcRequest[] rows)
    {
        if(expected==0 || !Valid(rows))return false;
        foreach(var row in rows)expected&=~(1<<row.Job);
        return expected==0;
    }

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
            .Select(g=>(Item:g.Key,Count:useOwned?Missing(g):g.Sum(r=>r.Quantity)))
            .Where(x=>x.Count>0).ToDictionary(x=>x.Item,x=>x.Count);

    private static int Missing(IEnumerable<GcRequest> jobs)
    {
        var first=jobs.First();
        if(first.HqOwned is not int hq)return jobs.Sum(r=>r.Quantity)-jobs.Max(r=>r.Owned);
        int nq=first.Owned-hq;
        if(!jobs.Skip(1).Any())return first.Quantity-Math.Max(nq,hq);
        var target=DeliveryTarget(jobs,nq,hq,0,0,false);
        return Math.Max(0,target.Nq-nq)+Math.Max(0,target.Hq-hq);
    }

    // Prefer the quality counts from the request scan. Legacy scans may
    // know an aggregate even when recorded bag pages are still incomplete.
    internal static (int Nq,int Hq) DeliveryHeld(GcRequest[] jobs,int? nq,int? hq,bool relay=false)
    {
        if(jobs[0].HqOwned is int ownedHq)return (jobs[0].Owned-ownedHq,ownedHq);
        int captured=relay?0:jobs.Max(r=>r.Owned);
        int normal=nq??0,high=hq??0;
        if(normal+high>=captured)return (normal,high);
        return normal==0 && high>0?(0,captured):(captured-high,high);
    }

    // Each hand-in needs a complete stack of one quality. Multiple jobs
    // asking for the same item can use different stacks. Prefer complete
    // coverage, then the smallest top-up, then the preferred quality.
    internal static (int Nq,int Hq) DeliveryTarget(IEnumerable<GcRequest> jobs,
        int nq,int hq,int availableNq,int availableHq,bool preferHq)
    {
        (int Missing,int Transfer,int Preference) Cost(int normal,int high)
        {
            int lo=Math.Max(0,normal-nq),hi=Math.Max(0,high-hq);
            return (Math.Max(0,lo-availableNq)+Math.Max(0,hi-availableHq),lo+hi,preferHq?-high:high);
        }
        // Route previews redraw each frame. Most items belong to one job.
        if(jobs.TryGetNonEnumeratedCount(out int count) && count==1)
        {
            var row=jobs.First();
            int amount=row.Done?0:row.Quantity;
            return Cost(amount,0).CompareTo(Cost(0,amount))<=0?(amount,0):(0,amount);
        }
        int total=0;
        var splits=new HashSet<int>{0};
        foreach(var row in jobs.Where(r=>!r.Done).DistinctBy(r=>r.Job))
        {
            total+=row.Quantity;
            foreach(int amount in splits.ToArray())splits.Add(amount+row.Quantity);
        }
        int chosen=splits.MinBy(x=>Cost(total-x,x));
        return (total-chosen,chosen);
    }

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
                    latest[i]=(!officer && old.Officer?prior with{Owned=latest[i].Owned,HqOwned=latest[i].HqOwned}:latest[i]) with
                        {Done=prior.Done || latest[i].Done};
            officer|=old.Officer;
            if(old.Officer==officer && old.Rows.SequenceEqual(latest))return old;
        }
        return new(now,NextReset(now),officer,latest);
    }
}
