namespace EquinoxCompanion;

// The character directory and the daily lists use different Journal endpoints.
// Refresh both on entry, including a quick tab switch or reopening Organizer.
internal sealed class GcJournalRefresh
{
    private int lastFrame=-1;
    private DateTimeOffset nextListRead,visibleUntil;

    internal bool Visible(DateTimeOffset now)=>now<visibleUntil;

    internal (bool Directory,bool Lists) Visit(int frame,DateTimeOffset now)
    {
        bool opened=lastFrame<0 || frame<lastFrame || frame>lastFrame+1;
        lastFrame=frame;
        visibleUntil=now.AddSeconds(1);
        if(!opened && now<nextListRead)return (false,false);
        nextListRead=now.AddSeconds(15);
        // The existing directory reader handles its own periodic refresh.
        return (opened,true);
    }

    // Baseline is the acknowledgement from Journal. A local save or a
    // previously successful request cannot confirm a newer observation.
    internal static bool Confirmed(VentureBook book,string characterId)
    {
        var key="c/"+characterId;
        return book.Local.TryGetValue(key,out var raw) && raw==book.Baseline.GetValueOrDefault(key);
    }
}

internal sealed record GcListFilter(string Person="",string Account="",string Search="")
{
    internal bool Matches(SharedPerson person,SharedCharacter c)=>
        (Person.Length==0 || Person==person.Id) &&
        (Account.Length==0 || Person==person.Id && Account==c.AccountId) &&
        (Search.Length==0 || c.Name.Contains(Search,StringComparison.OrdinalIgnoreCase) ||
            c.World.Contains(Search,StringComparison.OrdinalIgnoreCase));

    internal static void SelectVisible(IEnumerable<string> visible,HashSet<string> excluded,
        HashSet<(string Id,int Job)> skipped,bool select)
    {
        var ids=visible.ToHashSet();
        if(!select){excluded.UnionWith(ids);return;}
        excluded.ExceptWith(ids);
        skipped.RemoveWhere(key=>ids.Contains(key.Id));
    }
}

// Job levels can populate across several updates immediately after a login.
// Never accept a smaller set from Timers or after travel to the officer.
internal sealed class GcScanJobs
{
    private ulong owner;
    private DateTimeOffset since;
    internal int Expected {get;private set;}

    internal bool Ready(ulong cid,int live,int[]? recorded,DateTimeOffset now)
    {
        if(owner!=cid)
        {
            owner=cid;
            since=now;
            Expected=0;
            if(recorded!=null)
                for(int job=8;job<=18 && job<recorded.Length;job++)
                    if(recorded[job]>0)Expected|=1<<job;
        }
        if(live!=Expected){Expected|=live;since=now;return false;}
        return owner!=0 && now-since>=TimeSpan.FromMilliseconds(live==0?3000:750);
    }
}

// A queued scan is a snapshot of the approved logins, never a live "all" filter.
internal sealed record GcScanPlan(string Pairing,long Reset,string Person,SharedCharacter Origin,
    SharedCharacter[] Targets,bool OfficerFallback,bool ParkAtFc)
{
    internal bool Current(string pairing,long now)=>Pairing==pairing && Reset==GcRequestPolicy.NextReset(now);

    internal static bool Matches(SharedCharacter saved,SharedCharacter live)=>
        AutoVisitHistory.SameLogin(saved,live) && saved.GameAccountKey==live.GameAccountKey &&
        !string.IsNullOrEmpty(live.AccountId) && ulong.TryParse(live.ContentId,out var id) && id>0;

    internal bool CanStart(SharedPerson person,SharedCharacter current,ulong owner)
    {
        if(Person!=person.Id || current.ContentId!=owner.ToString() || !Matches(Origin,current) ||
            !person.Characters.Any(c=>Matches(Origin,c)) || Targets.Length==0)return false;
        var ids=new HashSet<string>();
        var contents=new HashSet<ulong>();
        foreach(var saved in Targets)
        {
            if(!ids.Add(saved.Id) || !ulong.TryParse(saved.ContentId,out var content) || !contents.Add(content) ||
                !person.Characters.Any(c=>Matches(saved,c)) ||
                (content==owner)!=(saved.Id==Origin.Id))return false;
        }
        return true;
    }
}

internal static class GcListSelection
{
    // A single-list review can include the sender's selected personal reserve.
    // Never carry unrelated recipients over from the multiple-selection view.
    internal static (SharedCharacter Character,GcRequest[] Rows)[] ForDelivery(
        (SharedCharacter Character,GcRequest[] Rows)[] selected,string sender,string? only=null)=>
        selected.Where(m=>only==null || m.Character.Id==sender || m.Character.Id==only)
            .Select(m=>(m.Character,Rows:m.Rows.Where(x=>!x.Done).ToArray()))
            .Where(m=>m.Rows.Length>0).ToArray();
}
