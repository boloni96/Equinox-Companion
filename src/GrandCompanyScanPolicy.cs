namespace EquinoxCompanion;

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
