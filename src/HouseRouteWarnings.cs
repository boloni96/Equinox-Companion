namespace EquinoxCompanion;

// These notes belong to the local paired book. Journal exchanges only the
// recorded steps, so another client cannot overwrite a local diagnosis.
public sealed record HouseRouteWarning(long At,int Count,string Reason,bool Fallback,bool Historical);

public sealed partial class HouseRouteBook
{
    public Dictionary<string,HouseRouteWarning> Warnings {get;set;}=new();
    public bool ImportedWarnings {get;set;}
    // Prevent a dismissal or a clean visit racing the first background scan.
    public HashSet<string> ClearedBeforeImport {get;set;}=[];

    internal bool ClearWarning(string key)
    {
        bool changed=Warnings.Remove(key);
        if(!ImportedWarnings && ClearedBeforeImport.Add(key))changed=true;
        return changed;
    }

    internal void Warn(string key,string reason,long at,bool fallback=false,bool historical=false)
    {
        var old=Warnings.GetValueOrDefault(key);
        if(old!=null && old.At>at)return;
        Warnings[key]=new(at,Math.Min(old?.Count??0,9998)+1,reason,fallback,historical);
    }

    // Restrict this list to failures where changing the walking path can help.
    // In particular a missing bell, denied workshop, manual stop or rejected
    // teleport says nothing about the entrance or any saved trail.
    internal static string? PathProblem(string reason)
    {
        bool Starts(string prefix)=>reason.StartsWith(prefix,StringComparison.Ordinal);
        if(Starts("Entrance forward step stopped: OutsideCorridor"))return "Walked off the entrance path";
        if(Starts("Entrance forward step stopped:") || Starts("The short plot-entry step became blocked") ||
            Starts("Walked 12 yalms forward") || Starts("Plot entry did not reach") ||
            Starts("Reached the yard destination without confirming") || Starts("Forward approach reached a different plot") ||
            Starts("The forward approach left the requested plot") || Starts("The entrance approach reached a different plot"))
            return "Could not walk into the correct plot";
        if(Starts("No walkable ground beneath") || Starts("Ground support remained unavailable"))
            return "No walkable ground on the approach";
        if(Starts("Saved door route starts away"))return "Recording starts too far from the teleport landing";
        if(Starts("Saved house route blocked") || Starts("Too far from the saved house route"))
            return "Could not follow the saved route";
        if(Starts("No house entrance became available") || Starts("Multiple entrances are equally close"))
            return "Could not find a clear approach to the door";
        if(Starts("Nearby approach blocked") || Starts("Blocked-route recovery") || Starts("No walkable connection") ||
            Starts("No clear standing point") || Starts("No connected walkable route") || Starts("Route remained blocked") ||
            Starts("Could not back away from the obstruction") || Starts("The checked backtrack became blocked") ||
            Starts("Route calculation timed out") || Starts("Repeated the same stretch") || Starts("Route ended without confirmed arrival"))
            return "Could not find a clear walking path";
        return null;
    }

    // Old venture logs have a character name and destination, but no physical
    // plot ID. Only import evidence that identifies one person, plot and leg.
    internal bool ImportWarnings(SharedCharacter[] roster,IEnumerable<VentureLog> history,long now,
        Func<SharedHouse,string?> doorKey,IReadOnlyDictionary<(string Name,string Key),long>? entries=null,
        IEnumerable<(string Name,string Key,long At)>? recovered=null)
    {
        if(ImportedWarnings || roster.Length==0)return false;
        const string workshop="inside the FC workshop · ",home="inside the private house · ",fcHome="inside the FC house · ";
        bool Handled(string key)=>ClearedBeforeImport.Contains(key) || Read(key).Length>0 ||
            Warnings.GetValueOrDefault(key) is {Historical:false};
        // Recovered approaches are bound to the actual house entry in the
        // report. Count only the most recent visit if it still needed help.
        foreach(var entry in (recovered??[]).Distinct().OrderBy(x=>x.At))
        {
            if(entry.At<now-30*86400 || entry.At>now || Handled(entry.Key) ||
                entries?.GetValueOrDefault((entry.Name,entry.Key))>entry.At)continue;
            var matches=roster.Where(c=>string.Equals(c.Name,entry.Name,StringComparison.OrdinalIgnoreCase))
                .SelectMany(c=>c.Houses.Where(h=>HouseEntryPolicy.Eligible(c,h,roster) && doorKey(h)==entry.Key))
                .Take(2).ToArray();
            if(matches.Length!=1 || matches[0].LastEntry?.ToUnixTimeSeconds()>entry.At+5)continue;
            Warn(entry.Key,"Entered after a blocked approach",entry.At,fallback:true,historical:true);
        }
        foreach(var log in history.Where(l=>l.At>=now-30*86400 && l.At<=now && !string.IsNullOrWhiteSpace(l.Character) &&
            !string.IsNullOrWhiteSpace(l.Message)).DistinctBy(l=>(l.At,l.Character,l.Message)).OrderBy(l=>l.At))
        {
            bool toWorkshop=log.Message.StartsWith(workshop,StringComparison.Ordinal);
            bool fc=toWorkshop || log.Message.StartsWith(fcHome,StringComparison.Ordinal);
            if(!fc && !log.Message.StartsWith(home,StringComparison.Ordinal))continue;
            var failure=log.Message[(toWorkshop?workshop:fc?fcHome:home).Length..];
            // "Inside the FC workshop" describes the destination. A generic
            // navigation error there could be on either side of the house door.
            if(toWorkshop && !failure.StartsWith("Entrance forward step stopped:",StringComparison.Ordinal) &&
                !failure.StartsWith("Walked 12 yalms forward",StringComparison.Ordinal) &&
                !failure.StartsWith("The short plot-entry step became blocked",StringComparison.Ordinal))continue;
            if(PathProblem(failure) is not {} reason)continue;
            var owners=roster.Where(c=>string.Equals(c.Name.Trim(),log.Character.Trim(),StringComparison.OrdinalIgnoreCase))
                .Take(2).ToArray();
            if(owners.Length!=1)continue;
            var owner=owners[0];
            var candidates=owner.Houses.Where(h=>h.Type==(fc?"Free Company house":"Private house") &&
                HouseEntryPolicy.Eligible(owner,h,roster)).Take(2).ToArray();
            if(candidates.Length!=1 || candidates[0].LastEntry?.ToUnixTimeSeconds()>=log.At ||
                doorKey(candidates[0]) is not {Length:>0} key || Handled(key) ||
                entries?.GetValueOrDefault((owner.Name,key))>=log.At)continue;
            Warn(key,reason,log.At,historical:true);
        }
        ClearedBeforeImport.Clear();
        ImportedWarnings=true;
        return true;
    }
}

// Keep each approach tied to the actual route in use. A fallback followed
// by an error is one visit. A successful fallback still deserves a warning.
internal sealed class HouseRouteAttempt(HouseRouteBook book,string key,bool indoor)
{
    private readonly HouseStep[] steps=book.Read(key);
    private HouseRouteWarning? recorded;
    internal bool Indoor=>indoor;
    internal bool Current(HouseRouteBook? active)=>ReferenceEquals(active,book) && book.Read(key).SequenceEqual(steps);
    internal bool Report(HouseRouteBook? active,string reason,long at,bool fallback)
    {
        if(!Current(active))return false;
        if(recorded!=null)
        {
            if(fallback || !recorded.Fallback || book.Warnings.GetValueOrDefault(key)!=recorded)return false;
            book.Warnings[key]=recorded=recorded with{Reason=reason,At=at,Fallback=false};
        }
        else
        {
            book.Warn(key,reason,at,fallback);
            recorded=book.Warnings.GetValueOrDefault(key);
        }
        return true;
    }
    internal bool Confirm(HouseRouteBook? active)=>recorded==null && Current(active) && book.ClearWarning(key);
}
