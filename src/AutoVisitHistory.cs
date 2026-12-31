namespace EquinoxCompanion;

// Lives for one trip away from the starting character, including changes
// between Ventures and Submarines. Never persist these as timer observations.
internal sealed class AutoVisitHistory
{
    private readonly Dictionary<string,long> checkedThrough=[];

    internal static bool CanYieldToFleet(Plugin.SupplyAction action,bool atBell,bool joint)=>
        !atBell && !joint && action is not (Plugin.SupplyAction.Normal or Plugin.SupplyAction.Cleanup or Plugin.SupplyAction.StoreOther);

    internal void LeftBell(string character,long through,bool interrupted)
    {
        // An unfinished bell (e.g. a dispatch waiting on a restock)
        // must still be eligible even if its timers have not changed.
        if(!interrupted)checkedThrough[character]=through;
    }

    internal bool CanVisit(string character,VentureRoster? snapshot,long now,Func<VentureRetainer,bool> enabled)
    {
        if(!checkedThrough.TryGetValue(character,out var checkedAt))return true;
        // A skipped order, stale roster or persistent supply warning must not
        // reopen a finished stop. A different timer can mature on this trip.
        return snapshot!=null && snapshot.Rows.Any(row=>row.Job>0 && row.Task>0 &&
            row.Return>checkedAt && row.Return<=now && enabled(row));
    }

    internal static bool SameLogin(SharedCharacter saved,SharedCharacter live)=>
        live.Id==saved.Id && live.AccountId==saved.AccountId && live.World==saved.World &&
        live.Name==saved.Name && (saved.ContentId.Length==0 || live.ContentId==saved.ContentId);

    internal static bool CanContinue(SharedPerson person,SharedCharacter home,SharedCharacter current,ulong owner)=>
        owner!=0 && current.ContentId==owner.ToString() &&
        person.Characters.Any(c=>SameLogin(home,c)) && person.Characters.Any(c=>SameLogin(current,c));

    internal static bool CanHandOffRound(SharedPerson person,SharedCharacter home,SharedCharacter current,
        ulong owner,string expectedId,string watcher,bool returning,int remaining,string[]? manualSelection=null)=>
        returning && remaining==0 && watcher.Length>0 && watcher==person.Id && current.Id==expectedId &&
        (manualSelection==null || person.Characters.All(c=>manualSelection.Contains(c.Id))) &&
        CanContinue(person,home,current,owner);

    internal static bool CanShareBell(SharedCharacter visited,SharedCharacter current,ulong owner)=>
        owner!=0 && current.ContentId==owner.ToString() && SameLogin(visited,current) &&
        current.FcMember!=false && current.FcId.Length>0 && current.FcId!="0" && current.FcId==visited.FcId;

    internal static bool CanReturnAfterFailedStart(SharedPerson person,SharedCharacter home,
        SharedCharacter current,ulong owner,string expectedId,bool active,bool failed)=>
        failed && !active && current.Id==expectedId && CanContinue(person,home,current,owner);

    internal static SharedCharacter[] OrderStops(IEnumerable<SharedCharacter> stops,string current,string home)=>
        stops.DistinctBy(c=>c.Id).OrderByDescending(c=>c.Id==current)
            .ThenBy(c=>c.Id==home).ThenBy(c=>c.AccountId).ToArray();

    internal static HashSet<string> NewCompanies(IEnumerable<(string Fc,string Vessel,long Return)> due,
        HashSet<(string Fc,string Vessel,long Return)> attempted) =>
        due.Where(attempted.Add).Select(key=>key.Fc).ToHashSet();
}
