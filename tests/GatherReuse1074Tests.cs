using System.Collections.ObjectModel;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;

internal static class GatherReuse1074Tests
{
    private const string Title="Workshop · Kits 1–10 · load 1";
    private sealed record Item(uint ItemId);

    // Model the live list properties, including their read-only wrappers.
    private sealed class ListEntry(string name)
    {
        public string Name {get;}=name;
        public string Description {get;set;}=GatherListStart.GeneratedDescription;
        public string FolderPath {get;set;}="";
        public bool Enabled {get;set;}
        public bool Fallback {get;set;}
        public bool RemoveCompletedItems {get;set;}
        internal bool UsesRetainerInventory {get;set;}=true;
        internal bool CreatedByCraftingIpc {get;set;}
        internal readonly List<Item> Order=[];
        internal readonly Dictionary<Item,uint> Counts=[];
        internal readonly Dictionary<Item,bool> Flags=[];
        internal readonly Dictionary<Item,int> Locations=[];
        public ReadOnlyCollection<Item> Items=>Order.AsReadOnly();
        public ReadOnlyDictionary<Item,uint> Quantities=>new(Counts);
        public ReadOnlyDictionary<Item,bool> EnabledItems=>new(Flags);
        public ReadOnlyDictionary<Item,int> PreferredLocations=>new(Locations);

        public void Add(uint id,uint amount)
        {
            var item=new Item(id);
            Order.Add(item);Counts.Add(item,amount);Flags.Add(item,true);
        }

        public sealed class Config
        {
            public string Name {get;set;}="";
            public uint[] ItemIds {get;set;}=[];
            public Dictionary<uint,uint> Quantities {get;set;}=[];
            public static bool FromBase64(string data,out Config result)
            {
                using var memory=new MemoryStream(Convert.FromBase64String(data));
                using var gzip=new GZipStream(memory,CompressionMode.Decompress);
                if(gzip.ReadByte()!=6)throw new InvalidOperationException("GBR config version");
                result=JsonSerializer.Deserialize<Config>(gzip)!;
                return true;
            }
        }

        public static bool FromConfig(Config data,out ListEntry result)
        {
            result=new(data.Name);
            foreach(var id in data.ItemIds)result.Add(id,data.Quantities[id]);
            return false;
        }
    }

    private sealed class Manager(params ListEntry[] initial)
    {
        public List<ListEntry> Lists {get;}=[..initial];
        public Dictionary<Item,uint> ActiveItems {get;}=[];
        public Dictionary<Item,uint> FallbackItems {get;}=[];
        public List<ListEntry> Deleted {get;}=[];
        public int Added,Toggles;
        public bool Running,FailDelete,RejectToggle;
        public void Save(){}
        public void AddList(ListEntry entry){Added++;Lists.Add(entry);}
        public void DeleteList(ListEntry entry)
        {
            if(FailDelete)throw new InvalidOperationException("Manager busy");
            if(entry.Enabled && Running)throw new InvalidOperationException("Deleting active list");
            Lists.Remove(entry);Deleted.Add(entry);
        }
        public void ToggleList(ListEntry entry){Toggles++;if(!RejectToggle)entry.Enabled=!entry.Enabled;}
        public void SetActiveItems(bool removeCompleted=false)
        {
            ActiveItems.Clear();FallbackItems.Clear();
            foreach(var entry in Lists.Where(e=>e.Enabled))
            {
                var dest=entry.Fallback?FallbackItems:ActiveItems;
                foreach(var item in entry.Items)
                    if(entry.EnabledItems[item])dest[item]=dest.GetValueOrDefault(item)+entry.Quantities[item];
            }
        }
    }

    private static ListEntry Copy(string suffix="")
    {
        var list=new ListEntry(Title+suffix);
        list.Add(11,3820);list.Add(12,85);
        return list;
    }

    private static string RunStart(Manager manager,Action<GatherListStart.OwnedRun>? capture=null,
        bool keep=false,string title=Title,Dictionary<uint,uint>? shared=null)
    {
        var request=new WorkshopGatherList(true,[
            new(new(11,"Cobalt Ore",1142),3820+(int)(shared?.GetValueOrDefault(11u)??0),false),
            new(new(12,"Other ore",85),85,false)],[]);
        manager.SetActiveItems();
        return GatherListStart.Start(manager,request,title,keep,()=>true,
            ()=>manager.Running,on=>manager.Running=on,shared,capture);
    }

    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("GBR list reuse · "+why);
            checks++;
        }
        foreach(var suffix in new[]{""," (2)"," (14)"," (1234)"})
            Check(GatherListStart.MatchesGeneratedName(Title+suffix,Title),"canonical suffix "+suffix);
        foreach(var suffix in new[]{" (1)"," (02)"," (0)"," (2) (3)","(2)"," (+3)"," (3) "," (2147483648)"," (3x)"})
            Check(!GatherListStart.MatchesGeneratedName(Title+suffix,Title),"foreign suffix "+suffix);
        Check(GatherListStart.MatchesGeneratedName("Workshop · "+new string('a',43)+" (2)",
            "Workshop · /"+new string('a',70)),"same sanitization and 54-character limit");

        var earlier=Copy();
        earlier.Add(13,7);
        var two=Copy(" (2)");var three=Copy(" (3)");var four=Copy(" (4)");
        four.Enabled=true;
        var live=new Manager(earlier,two,three,four){Running=true};
        live.SetActiveItems();
        bool Reject(Action action)
        {
            try{action();return false;}catch(InvalidOperationException){return true;}
        }
        const string group="Kits 1–10";
        var scope=new HashSet<uint>{11,12};
        var resumed=GatherListStart.AttachWorkshop(live,null,group,"Main",scope);
        Check(ReferenceEquals(resumed.Run.GeneratedList,four) && resumed.Title==Title && resumed.Load==1 &&
            live.Running && live.Toggles==0 && live.Added==0 && live.Deleted.Count==0,
            "running copy four wins over a selected disabled copy without edits");
        Check(Reject(()=>GatherListStart.AttachWorkshop(live,null,"Kits 11–20","Main",scope)),
            "do not attach another group");
        Check(Reject(()=>GatherListStart.AttachWorkshop(live,null,group,"Main",new HashSet<uint>{11})),
            "one shared ingredient is insufficient");
        two.Enabled=true;live.SetActiveItems();
        Check(Reject(()=>GatherListStart.AttachWorkshop(live,null,group,"Main",scope)),
            "ambiguous running copies are left untouched");
        two.Enabled=false;live.SetActiveItems();
        var bookmark=new WorkshopSplitPause{Group=group,Gathering=true,Tracking=true,Automatic=true,
            StopAfter=true,ExpectedStock=new(){[11]=3820}};
        GatherListStart.SaveWorkshopTargets(resumed.Run,live,bookmark);
        var saved=JsonSerializer.Deserialize<WorkshopSplitPause>(JsonSerializer.Serialize(bookmark))!;
        Check(saved.StopAfter && saved.ExpectedAfterResume(true)[11]==3820 &&
            saved.ExpectedAfterResume(false).Count==0,"keep pause and verify stock only for the rejoined load");
        saved.ExpectedAfterResume(true).Clear();
        Check(saved.ExpectedStock[11]==3820,"resumed deposit does not change the saved counts");
        var reloaded=Copy(" (4)");reloaded.Enabled=true;
        var back=new Manager(Copy(),reloaded){Running=true};
        back.SetActiveItems();
        var rebound=GatherListStart.AttachWorkshop(back,saved,group,"Main",null);
        Check(ReferenceEquals(rebound.Run.GeneratedList,reloaded) && rebound.Run.Verify(back).Length==2 &&
            back.Toggles==0 && back.Added==0 && back.Running,"recover new live objects from persisted targets");
        reloaded.Counts[new(11)]=3819;back.SetActiveItems();
        Check(Reject(()=>GatherListStart.AttachWorkshop(back,saved,group,"Main",null)),
            "edited target rejected even with a matching name");
        reloaded.Counts[new(11)]=3820;back.SetActiveItems();
        saved.RetainerFlags[11]=false;
        Check(Reject(()=>GatherListStart.AttachWorkshop(back,saved,group,"Main",null)),"changed Count flag");
        saved.RetainerFlags[11]=true;
        reloaded.Description="My own list";
        Check(Reject(()=>GatherListStart.AttachWorkshop(back,saved,group,"Main",null)),
            "reject a replacement without Companion provenance");
        reloaded.Description=GatherListStart.GeneratedDescription;
        var unrelated=new ListEntry("Other"){Enabled=true};unrelated.Add(11,50);
        var mixed=new Manager(unrelated,reloaded){Running=true};mixed.SetActiveItems();
        var combinedRun=new GatherListStart.OwnedRun(mixed,reloaded,reloaded.Name,
            GatherListStart.PrimaryOrders(mixed),new(){[11]=50},[]);
        GatherListStart.SaveWorkshopTargets(combinedRun,mixed,saved);
        var again=GatherListStart.AttachWorkshop(mixed,saved,group,"Main",null);
        Check(again.Run.PreviousOrders[11]==50 && again.Run.Verify(mixed).Single(t=>t.Id==11).Goal==3870,
            "combined list credits previous order exactly once");
        mixed.Running=false;
        again.Run.DisableGenerated(mixed);
        Check(unrelated.Enabled && !reloaded.Enabled && mixed.ActiveItems[new(11)]==50,
            "completed group leaves the user's original order active");
        var active=new GatherListStart.OwnedRun(live,four,four.Name,GatherListStart.PrimaryOrders(live),[],[]);
        Check(GatherListStart.PruneWorkshopCopies(live,active,Title)==2 &&
            live.Lists.SequenceEqual(new[]{earlier,four}) && four.Enabled && live.Running && live.Toggles==0,
            "reattach keeps the running list and three-item history");
        Check(GatherListStart.PruneWorkshopCopies(live,active,Title)==0,"cleanup is idempotent");
        active.Verify(live);
        live.Lists.Add(two);four.Counts[new(11)]=3900;
        Check(GatherListStart.PruneWorkshopCopies(live,active,Title)==0 && live.Lists.Contains(two),
            "edited running list invalidates ownership");

        var reuse=Copy(" (2)");
        var old=Copy(" (3)");
        var manager=new Manager(earlier,reuse,old);
        GatherListStart.OwnedRun? captured=null;
        Check(RunStart(manager,o=>captured=o)==reuse.Name && manager.Added==0 &&
            manager.Running && reuse.Enabled && manager.Deleted.SequenceEqual(new[]{old}),
            "fresh start reuses a disabled twin and prunes only the other twin");
        manager.Running=false;
        captured!.DisableGenerated(manager);
        Check(!reuse.Enabled && manager.Lists.Contains(reuse),"normal completion retains one reusable copy");
        Check(RunStart(manager)==reuse.Name && manager.Added==0 && manager.Lists.Count==2,
            "successive runs do not create more duplicates");

        var protectedCopies=Enumerable.Range(2,11).Select(n=>Copy($" ({n})")).ToArray();
        protectedCopies[0].Description="My own list";
        protectedCopies[1].Fallback=true;
        protectedCopies[2].RemoveCompletedItems=true;
        protectedCopies[3].Flags[new(12)]=false;
        protectedCopies[4].Locations[new(11)]=44;
        protectedCopies[5].Order.Reverse();
        protectedCopies[6].FolderPath="Personal";
        protectedCopies[7].CreatedByCraftingIpc=true;
        protectedCopies[8].UsesRetainerInventory=false;
        protectedCopies[9].Counts[new(11)]=3819;
        protectedCopies[10]=Copy(" (01)");
        var fresh=new Manager(protectedCopies);
        Check(RunStart(fresh)==Title && fresh.Added==1 && fresh.Deleted.Count==0 &&
            protectedCopies.All(p=>!p.Enabled && fresh.Lists.Contains(p)),"foreign and edited copies are preserved");

        var kept=Copy();kept.Enabled=true;
        var eligible=Copy(" (2)");
        var off=new Manager(kept,eligible);
        Check(RunStart(off)==eligible.Name && !kept.Enabled && off.Lists.Contains(kept),
            "a previously enabled list is protected during exclusive starts");
        var user=new ListEntry("Personal"){Enabled=true};user.Add(11,50);
        var combined=new Manager(user,Copy(" (9)"));
        Check(RunStart(combined,keep:true,shared:new(){[11]=50})==Title+" (9)" && combined.Added==0 &&
            user.Enabled && combined.ActiveItems[new(11)]==3870,"compare only generated additions on a combined start");
        var failed=new Manager(Copy(),Copy(" (2)")){FailDelete=true};
        Check(RunStart(failed)==Title && failed.Running && failed.Lists.Count==2 && failed.Lists[0].Enabled,
            "a failed cleanup cannot roll back the running list");

        foreach(bool reject in new[]{true,false})
        {
            var prior=new ListEntry("Earlier order"){Enabled=true};prior.Add(19,123);
            var twin=Copy();
            var rollback=new Manager(prior,twin,Copy(" (3)")){RejectToggle=reject};
            bool failedStart=false;
            try{RunStart(rollback,_=>throw new InvalidOperationException("Capture failed"));}
            catch(InvalidOperationException){failedStart=true;}
            Check(failedStart && !rollback.Running && prior.Enabled && !twin.Enabled &&
                rollback.Added==0 && rollback.Deleted.Count==0 && rollback.Lists.Count==3 &&
                rollback.ActiveItems.Single().Value==123,"rollback restores flags without pruning or deleting a reused list");
        }
        Console.WriteLine($"Workshop GBR reuse · {checks} checks passed");
    }
}
