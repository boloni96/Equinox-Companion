using System.Collections;

namespace EquinoxCompanion;

internal static partial class GatherListStart
{
    // Store only values across a reload. On Resume we must recover the current
    // manager, list and target objects from GBR itself before taking ownership.
    internal static void SaveWorkshopTargets(OwnedRun run,object manager,WorkshopSplitPause saved)
    {
        var targets=run.Verify(manager);
        saved.PendingList=run.GeneratedName;
        saved.OtherOrders=run.PreviousOrders;
        saved.LiveGoals=targets.ToDictionary(t=>t.Id,t=>t.Goal);
        saved.RetainerFlags=targets.ToDictionary(t=>t.Id,t=>t.Count);
        saved.FallbackGoals=Read(manager,"FallbackItems");
    }

    internal static string SplitTitle(string group,string queue,int load,bool ahead,bool deferred)=>
        ahead?$"Workshop · gather ahead {load} · {queue}":
        deferred?$"Workshop · {group} · saved load":$"Workshop · {group} · load {load}";

    // Old plugin versions didn't persist an active load. Match a complete,
    // generated group title and all its raw materials, never a partial name,
    // the selected row, a disabled copy or a lone overlapping ingredient.
    internal static (OwnedRun Run,string Title,int Load) AttachWorkshop(object manager,
        WorkshopSplitPause? saved,string group,string queue,IReadOnlySet<uint>? allowed)
    {
        var primary=PrimaryOrders(manager);
        var fallback=Read(manager,"FallbackItems");
        var enabled=(GatherEstimateReader.Member(manager,"Lists") as IEnumerable??throw Unsupported())
            .Cast<object>().Where(x=>GatherEstimateReader.Member(x,"Enabled") is true).ToArray();
        var targets=GatherEstimateReader.Targets(manager,"ActiveItems")??throw Unsupported();
        var exact=saved is {LiveGoals.Count:>0};
        var other=saved?.OtherOrders??new Dictionary<uint,uint>();
        var error=new InvalidOperationException("Running GBR targets do not match this workshop load. Gathering left running.");
        if(primary.Count==0 || string.IsNullOrEmpty(group))throw error;
        if(exact && (!Same(primary,saved!.LiveGoals) || !Same(fallback,saved.FallbackGoals) ||
            saved.RetainerFlags.Count!=targets.Length || targets.Any(t=>
                !saved.RetainerFlags.TryGetValue(t.Id,out bool count) || t.Count!=count)))throw error;
        var owns=primary.Where(p=>p.Value>other.GetValueOrDefault(p.Key))
            .ToDictionary(p=>p.Key,p=>p.Value-other.GetValueOrDefault(p.Key));
        if(other.Any(p=>p.Value==0 || p.Value>primary.GetValueOrDefault(p.Key)))throw error;
        int load=saved?.Load??1;
        string title=SplitTitle(group,queue,load,saved?.Ahead==true,saved?.Deferred==true);
        if(exact && owns.Count==0 && saved!.PendingList.Length==0)
        {
            var existing=new OwnedRun(manager,null,"",primary,new(other),fallback);
            existing.Verify(manager);
            return (existing,title,load);
        }
        if(!exact && (enabled.Length!=1 || fallback.Count!=0 || other.Count!=0))throw error;
        var candidates=enabled.Where(x=>GatherEstimateReader.Member(x,"Fallback") is false &&
            Equals(GatherEstimateReader.Member(x,"Description"),GeneratedDescription) &&
            GatherEstimateReader.Member(x,"RemoveCompletedItems") is not true &&
            (saved is not {PendingList.Length:>0} || Equals(GatherEstimateReader.Member(x,"Name"),saved.PendingList)) &&
            Same(Read(x,"Quantities"),owns)).ToArray();
        if(candidates.Length!=1 || GatherEstimateReader.Member(candidates[0],"Name") is not string name)throw error;
        if(saved==null)
        {
            string prefix=$"Workshop · {group} · load ";
            if(!name.StartsWith(prefix,StringComparison.Ordinal) ||
                !int.TryParse(name[prefix.Length..].Split(' ')[0],out load) || load<1 || load==int.MaxValue)throw error;
            title=SplitTitle(group,queue,load,false,false);
        }
        if(!MatchesGeneratedName(name,title) || owns.Count==0 ||
            !exact && (allowed==null || owns.Keys.Any(id=>!allowed.Contains(id))))throw error;
        var run=new OwnedRun(manager,candidates[0],name,primary,new(other),fallback);
        run.Verify(manager);
        return (run,title,load);
    }
}
