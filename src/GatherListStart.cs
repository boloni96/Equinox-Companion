using System.Collections;
using System.Reflection;

namespace EquinoxCompanion;

// Import through GBR's normal list manager. An IPC temporary run disappears on
// pause, so it cannot survive a storage trip or a venture/submarine handoff.
internal static partial class GatherListStart
{
    internal const string GeneratedDescription="Gather missing materials · Equinox Companion";

    private static string GeneratedRoot(string title)
    {
        string root=new string(title.Where(c=>!char.IsControl(c) && c!='/' && c!='\\').Take(54).ToArray()).Trim();
        return root.Length==0?"Equinox materials":root;
    }

    internal static bool MatchesGeneratedName(string actual,string title)
    {
        var root=GeneratedRoot(title);
        if(actual==root)return true;
        if(actual.Length<=root.Length+3 || !actual.StartsWith(root+" (",StringComparison.Ordinal) ||
            actual[^1]!=')' || actual[root.Length+2]=='0')return false;
        var suffix=actual.AsSpan(root.Length+2,actual.Length-root.Length-3);
        return int.TryParse(suffix,System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture,out var copy) && copy>=2 &&
            suffix.Length==copy.ToString(System.Globalization.CultureInfo.InvariantCulture).Length;
    }

    private static bool WorkshopTitle(string title)=>title.StartsWith("Workshop · ",StringComparison.Ordinal) ||
        title.StartsWith("FC workshop · ",StringComparison.Ordinal);

    // Fresh imports have enabled items in request order and no custom locations.
    // The manager assigns each copy its own display position. Do not compare that
    // position, modify a list's contents, or infer ownership from its title alone.
    private static (uint Id,uint Goal)[]? WorkshopCopy(object entry,string title,bool enabled)
    {
        try
        {
            object? Get(string field)=>GatherEstimateReader.Member(entry,field);
            if(Get("Name") is not string name || !MatchesGeneratedName(name,title) ||
                !Equals(Get("Description"),GeneratedDescription) || !Equals(Get("Enabled"),enabled) ||
                Get("Fallback") is not false || Get("RemoveCompletedItems") is not false ||
                Get("FolderPath") is not "" || Get("CreatedByCraftingIpc") is true ||
                Get("UsesRetainerInventory") is false || Get("PreferredLocations") is not IDictionary {Count:0} ||
                Get("Items") is not IList {Count:>0} items || Get("EnabledItems") is not IDictionary flags ||
                flags.Count!=items.Count || GatherEstimateReader.Targets(entry,"Quantities") is not {} rows ||
                rows.Length!=items.Count)return null;
            var targets=rows.ToDictionary(r=>r.Item);
            var result=new (uint Id,uint Goal)[items.Count];
            var seen=new HashSet<uint>();
            for(int i=0;i<items.Count;i++)
            {
                if(items[i] is not {} item || flags[item] is not true || !targets.TryGetValue(item,out var row) ||
                    !seen.Add(row.Id) || row.Goal>999999)return null;
                result[i]=(row.Id,row.Goal);
            }
            return result;
        }
        catch(Exception){return null;} // A different GBR layout leaves old lists untouched.
    }

    private static InvalidOperationException Unsupported()=>new(
        "Cannot verify GatherBuddy Reborn's list controls. Update GBR or use Copy GatherBuddy.");

    private static Dictionary<uint,uint> Read(object source,string property)
    {
        var rows=GatherEstimateReader.Targets(source,property)??throw Unsupported();
        var result=new Dictionary<uint,uint>();
        foreach(var r in rows)
            if(!result.TryAdd(r.Id,r.Goal))throw Unsupported();
        return result;
    }

    private static bool Same(Dictionary<uint,uint> actual,Dictionary<uint,uint> expected)=>
        actual.Count==expected.Count && expected.All(p=>actual.GetValueOrDefault(p.Key)==p.Value);

    private static object Import(Type type,WorkshopGatherList list,string name)
    {
        var cfg=type.GetNestedType("Config",BindingFlags.Public|BindingFlags.NonPublic)??throw Unsupported();
        var read=cfg.GetMethod("FromBase64",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static,
            null,[typeof(string),cfg.MakeByRefType()],null)??throw Unsupported();
        var create=type.GetMethod("FromConfig",[cfg,type.MakeByRefType()])??throw Unsupported();
        object?[] args=[list.ClipboardText(name,GeneratedDescription),null];
        if(read.Invoke(null,args) is not true || args[1]==null)throw Unsupported();
        object?[] build=[args[1],null];
        // FromConfig returns whether migration changed anything, not success.
        create.Invoke(null,build);
        var created=build[1]??throw Unsupported();
        var targets=list.Materials.ToDictionary(m=>m.Source.ItemId,m=>(uint)m.Target);
        if(!Equals(GatherEstimateReader.Member(created,"Name"),name) ||
            GatherEstimateReader.Member(created,"Fallback") is not false ||
            GatherEstimateReader.Member(created,"Enabled") is not false ||
            !Same(Read(created,"Quantities"),targets))
            throw new InvalidOperationException("GBR could not import every item and quantity. Check the list before gathering.");
        return created;
    }

    // Resolve the exact item objects in memory before changing a single list.
    // GBR's counter knows which bag qualities and retainer pages it will use.
    internal static WorkshopGatherList WithLiveCounts(object manager,WorkshopGatherList shortages,
        Func<GatherEstimateReader.Target,long> count)
    {
        if(shortages.Materials.Length==0)return shortages;
        var type=AddMethod(manager.GetType()).GetParameters()[0].ParameterType;
        var probe=Import(type,shortages,"Equinox");
        var items=(GatherEstimateReader.Targets(probe,"Quantities")??throw Unsupported()).ToDictionary(t=>t.Id);
        WorkshopGatherList.Have Have(uint id){
            var item=items[id];
            long bags=count(item with{Count=false}),total=count(item with{Count=true});
            if(bags<0 || total<bags || total>int.MaxValue)
                throw new InvalidOperationException("GatherBuddy inventory changed. Refresh materials and retry.");
            return new((int)bags,(uint)(total-bags));
        }
        return WorkshopGatherList.Build(shortages.Materials.Select(m=>m.Source),true,_=>true,Have)
            with{Skipped=shortages.Skipped};
    }

    private static MethodInfo AddMethod(Type api)=>api.GetMethods()
        .SingleOrDefault(m=>m.Name=="AddList" && m.GetParameters().Length is 1 or 2)??throw Unsupported();

    internal static Dictionary<uint,uint> PrimaryOrders(object manager)=>Read(manager,"ActiveItems");

    // A previous list may have been stopped on another character. An
    // unverified list is never switched off by name after a plugin reload.
    internal static bool PreviousOrdersRestored(object manager,string name,Dictionary<uint,uint> expected)=>
        Same(PrimaryOrders(manager),expected) &&
        !(GatherEstimateReader.Member(manager,"Lists") as IEnumerable??throw Unsupported()).Cast<object>()
            .Any(x=>GatherEstimateReader.Member(x,"Enabled") is true &&
                Equals(GatherEstimateReader.Member(x,"Name"),name));

    // A split can run for hours. A name alone never authorizes pausing GBR
    // or changing a list after a reload, a replacement, or a user edit.
    internal sealed class OwnedRun
    {
        private readonly object manager;
        private readonly object? created;
        private readonly string name;
        private readonly HashSet<object> enabled;
        private readonly Dictionary<uint,uint> primary,otherOrders,fallback,own;
        private readonly Dictionary<uint,bool> retainerSettings;
        internal bool Combined=>otherOrders.Count!=0;
        internal string GeneratedName=>created==null?"":name;
        internal object? GeneratedList=>created;
        internal Dictionary<uint,uint> PreviousOrders=>new(otherOrders);

        internal OwnedRun(object manager,object? created,string name,Dictionary<uint,uint> primary,
            Dictionary<uint,uint> otherOrders,Dictionary<uint,uint> fallback)
        {
            this.manager=manager;this.created=created;this.name=name;
            this.primary=primary;this.otherOrders=otherOrders;this.fallback=fallback;
            enabled=EnabledLists();
            own=created==null?[]:Read(created,"Quantities");
            retainerSettings=(GatherEstimateReader.Targets(manager,"ActiveItems")??throw Unsupported())
                .ToDictionary(t=>t.Id,t=>t.Count);
        }

        private HashSet<object> EnabledLists()=>
            (GatherEstimateReader.Member(manager,"Lists") as IEnumerable??throw Unsupported()).Cast<object>()
            .Where(x=>GatherEstimateReader.Member(x,"Enabled") is true).ToHashSet(ReferenceEqualityComparer.Instance);

        internal GatherEstimateReader.Target[] Verify(object current)
        {
            var rows=ReferenceEquals(current,manager)?GatherEstimateReader.Targets(manager,"ActiveItems"):null;
            if(rows==null || rows.Length!=primary.Count || rows.Any(t=>primary.GetValueOrDefault(t.Id)!=t.Goal ||
                retainerSettings.GetValueOrDefault(t.Id)!=t.Count) || !enabled.SetEquals(EnabledLists()) ||
                !Same(Read(manager,"FallbackItems"),fallback) || created!=null &&
                (!enabled.Contains(created) || !Equals(GatherEstimateReader.Member(created,"Name"),name) ||
                 GatherEstimateReader.Member(created,"Fallback") is not false || !Same(Read(created,"Quantities"),own)))
                throw new InvalidOperationException("The active GatherBuddy lists changed. Review materials before resuming.");
            return rows;
        }

        // Called only with Auto-Gather stopped. Leave all user lists exactly
        // as the normal start operation left them. Never delete a list.
        internal void DisableGenerated(object current)
        {
            Verify(current);
            if(created==null)return;
            var api=manager.GetType();
            var refresh=api.GetMethod("SetActiveItems",[typeof(bool)])??api.GetMethod("SetActiveItems",Type.EmptyTypes)??throw Unsupported();
            var save=api.GetMethod("Save",Type.EmptyTypes)??throw Unsupported();
            var flag=created.GetType().GetProperty("Enabled")??throw Unsupported();
            flag.SetValue(created,false);
            refresh.Invoke(manager,refresh.GetParameters().Length==0?null:[false]);
            save.Invoke(manager,null);
            if(!EnabledLists().SetEquals(enabled.Where(x=>!ReferenceEquals(x,created))) ||
                !Same(PrimaryOrders(manager),otherOrders) || !Same(Read(manager,"FallbackItems"),fallback))
                throw new InvalidOperationException("Verify the enabled GatherBuddy lists before continuing.");
        }
    }

    // Cleanup is independent of starting or reattaching. Only request deletion
    // by object reference after validating the active list and each disabled twin.
    internal static int PruneWorkshopCopies(object manager,OwnedRun active,string title)=>
        PruneWorkshopCopies(manager,active,title,null);

    private static int PruneWorkshopCopies(object manager,OwnedRun active,string title,
        IReadOnlyDictionary<object,bool>? priorFlags)
    {
        int removed=0;
        try
        {
            if(!WorkshopTitle(title) || active.GeneratedList is not {} live ||
                WorkshopCopy(live,title,true) is not {} expected)return 0;
            active.Verify(manager);
            var api=manager.GetType();
            var delete=api.GetMethod("DeleteList",[live.GetType()])??throw Unsupported();
            var save=api.GetMethod("Save",Type.EmptyTypes)??throw Unsupported();
            object[] Lists()=>(GatherEstimateReader.Member(manager,"Lists") as IEnumerable??
                throw Unsupported()).Cast<object>().ToArray();
            var entries=Lists();
            foreach(var entry in entries)
            {
                if(ReferenceEquals(entry,live) || priorFlags!=null &&
                    (!priorFlags.TryGetValue(entry,out bool wasEnabled) || wasEnabled) ||
                    WorkshopCopy(entry,title,false) is not {} copy ||
                    !copy.SequenceEqual(expected))continue;
                if(!Lists().Any(x=>ReferenceEquals(x,entry)) ||
                    WorkshopCopy(live,title,true) is not {} current || !current.SequenceEqual(expected))break;
                active.Verify(manager);
                delete.Invoke(manager,[entry]);
                if(Lists().Any(x=>ReferenceEquals(x,entry)))break;
                removed++;
                active.Verify(manager);
            }
            if(removed>0)save.Invoke(manager,null);
        }
        catch(Exception){ /* A cleanup failure must never stop an active gather. */ }
        return removed;
    }

    internal static string Start(object manager,WorkshopGatherList list,string title,bool keep,
        Func<bool> ready,Func<bool> running,Action<bool> setEnabled,Dictionary<uint,uint>? includedOrders=null,
        Action<OwnedRun>? capture=null)
    {
        void Idle(){
            if(!ready() || running())throw new InvalidOperationException("Gathering or another operation is already active.");
        }
        Idle();
        if(!list.MissingOnly || list.Materials.Length==0 ||
            list.Materials.Any(m=>m.Source.ItemId==0 || m.Target is <1 or >999999))
            throw new InvalidOperationException("No valid gatherable shortage to start.");

        var api=manager.GetType();
        var add=AddMethod(api);
        var type=add.GetParameters()[0].ParameterType;
        var toggle=api.GetMethod("ToggleList",[type])??throw Unsupported();
        var delete=api.GetMethod("DeleteList",[type])??throw Unsupported();
        var refresh=api.GetMethod("SetActiveItems",[typeof(bool)])??api.GetMethod("SetActiveItems",Type.EmptyTypes)??throw Unsupported();
        var save=api.GetMethod("Save",Type.EmptyTypes)??throw Unsupported();
        var enabled=type.GetProperty("Enabled");
        if(enabled is not {CanRead:true,CanWrite:true} || enabled.PropertyType!=typeof(bool))throw Unsupported();
        bool On(object entry)=>(bool)(enabled.GetValue(entry)??throw Unsupported());
        object[] Lists()=>(GatherEstimateReader.Member(manager,"Lists") as IEnumerable)?.Cast<object>().ToArray()??throw Unsupported();
        void Update(){
            refresh.Invoke(manager,refresh.GetParameters().Length==0?null:[false]);
            save.Invoke(manager,null);
        }
        var existing=Lists();
        var flags=existing.ToDictionary(x=>x,On,ReferenceEqualityComparer.Instance);
        var active=PrimaryOrders(manager);
        if(includedOrders!=null && (!keep || !Same(active,includedOrders)))
            throw new InvalidOperationException("Enabled GBR lists changed. Refresh materials and retry.");
        var fallback=Read(manager,"FallbackItems");
        var expected=keep?new Dictionary<uint,uint>(active):new Dictionary<uint,uint>();
        var additions=new List<WorkshopGatherList.Material>();
        foreach(var material in list.Materials){
            uint id=material.Source.ItemId;
            // A combined plan already included the other orders before
            // allocating stock. Leave that part of the total on those lists.
            // Independent lists always add their full target, even on overlap.
            long included=includedOrders?.GetValueOrDefault(id)??0;
            long addGoal=material.Target-included;
            if(addGoal<=0)continue;
            additions.Add(material with{Target=(int)addGoal});
            expected[id]=checked(expected.GetValueOrDefault(id)+(uint)addGoal);
        }
        var names=existing.Select(x=>GatherEstimateReader.Member(x,"Name") as string??throw Unsupported())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        string root=GeneratedRoot(title);
        var name=root;
        var request=additions.Select(m=>(m.Source.ItemId,(uint)m.Target)).ToArray();
        var reused=additions.Count>0 && WorkshopTitle(title)?existing.FirstOrDefault(x=>
            !flags[x] && WorkshopCopy(x,title,false) is {} copy && copy.SequenceEqual(request)):null;
        if(reused!=null)name=(string)(GatherEstimateReader.Member(reused,"Name")??throw Unsupported());
        else for(int i=2;names.Contains(name);i++)name=$"{root} ({i})";
        var created=additions.Count==0?null:reused??Import(type,list with{Materials=additions.ToArray()},name);
        if(created!=null && reused==null && flags.ContainsKey(created))throw Unsupported();
        void Verify(){
            var current=Lists();
            if(current.Length!=existing.Length+(created!=null && reused==null?1:0) ||
                current.Any(x=>ReferenceEquals(x,created)?!On(x):!flags.TryGetValue(x,out bool prior) || On(x)!=(keep && prior)) ||
                reused!=null && (WorkshopCopy(reused,title,true) is not {} check || !check.SequenceEqual(request)) ||
                !Same(Read(manager,"ActiveItems"),expected) ||
                !Same(Read(manager,"FallbackItems"),keep?fallback:[]))
                throw new InvalidOperationException("GBR did not confirm the requested active lists and quantities.");
        }
        Idle();
        bool attempted=false;
        OwnedRun? owned=null;
        try{
            if(created!=null){
                if(reused==null)add.Invoke(manager,add.GetParameters().Length==1?[created]:[created,null]);
                else if(WorkshopCopy(reused,title,false) is not {} check || !check.SequenceEqual(request))throw Unsupported();
                if(!Lists().Any(x=>ReferenceEquals(x,created)))throw Unsupported();
                if(!keep)foreach(var entry in existing.Where(On))enabled.SetValue(entry,false);
                // Toggle uses GBR's own validation for fishing bait and perception.
                toggle.Invoke(manager,[created]);
                if(!On(created))throw new InvalidOperationException("GBR declined the list. Check perception and fishing bait in GBR.");
                Update();
            }
            Verify();
            Idle();
            attempted=true;
            setEnabled(true);
            if(!running())throw new InvalidOperationException("GBR did not start Auto-Gather. Check its status.");
            Verify();
            if(capture!=null || created!=null && WorkshopTitle(title))
            {
                owned=new OwnedRun(manager,created,name,expected,keep?active:[],keep?fallback:[]);
                capture?.Invoke(owned);
            }
        }
        catch(Exception failure){
            // Never delete by name. Only undo changes to the captured list
            // instances and the exact new object from this start attempt.
            try{
                if(attempted && running()){
                    setEnabled(false);
                    if(running())throw Unsupported();
                }
                if(created!=null){
                    var current=Lists();
                    foreach(var entry in current)
                        if(flags.TryGetValue(entry,out var prior) && prior!=On(entry))enabled.SetValue(entry,prior);
                    if(reused==null && current.Any(x=>ReferenceEquals(x,created)))delete.Invoke(manager,[created]);
                    Update();
                    if(!Same(Read(manager,"ActiveItems"),active) || !Same(Read(manager,"FallbackItems"),fallback) ||
                        Lists().Length!=existing.Length || flags.Any(p=>On(p.Key)!=p.Value))throw Unsupported();
                }
            }catch(Exception){
                throw new InvalidOperationException("Could not verify restoration of GBR lists. Check enabled lists before restarting.",failure);
            }
            throw new InvalidOperationException(failure.GetBaseException().Message,failure);
        }
        if(owned!=null)PruneWorkshopCopies(manager,owned,title,flags);
        return created==null?"":name;
    }
}
