namespace EquinoxCompanion;

public sealed record SubmarineDisplayIndex(Dictionary<string,SharedVoyage> Direct,
    Dictionary<string,SharedCachedVoyage> Caches,Dictionary<string,SharedSubmarineSupplies> Supplies)
{
    public Dictionary<(string Fc,string World),string> OwnerLabels { get; } = new();
    // Display only. The shared roster does not confer launch, registration or chest rights.
    public Dictionary<string,string> SharedHelpers { get; } = new();
    public bool ShowInFleets(SharedCharacter c,bool canLaunch)
    {
        if(SharedHelpers.ContainsKey(c.Id))return true;
        if(SharedCharacterGrouping.Group(c)=="Floaters"&&!canLaunch)return false;
        return c.FcMember!=false&&(Direct.ContainsKey(c.FcId)||CompanyCaches.ContainsKey(c.FcId))||
            Caches.ContainsKey(c.Id)||Supplies.ContainsKey(c.Id);
    }
    public Dictionary<string,FleetChestPage> ChestPages { get; private init; } = new();
    public Dictionary<string,SharedCachedVoyage> CompanyCaches {get;}=Caches.Values
        .Where(c=>!string.IsNullOrWhiteSpace(c.Data.FcId)&&c.Data.FcId!="0"&&c.Data.Submarines.Length>0)
        .GroupBy(c=>c.Data.FcId).ToDictionary(g=>g.Key,g=>g.MaxBy(c=>c.ImportedAt)!);
    // Cache import time is not an observation time. An expired imported timer
    // must not override a measured departure whose return is still in the future.
    public long? NextEnabledReturn(string fc, Func<string, bool> enabled, long now)
    {
        Direct.TryGetValue(fc, out var observed);
        CompanyCaches.TryGetValue(fc, out var cached);
        var times = new Dictionary<string, long>(StringComparer.Ordinal);
        if (cached != null && (observed == null || cached.ImportedAt > observed.At))
            foreach (var vessel in cached.Data.Submarines)
                if (enabled(vessel.Name) && vessel.ReturnTime >= 0) times[vessel.Name] = vessel.ReturnTime;
        if (observed != null)
        {
            foreach (var vessel in observed.Submarines)
            {
                if (!enabled(vessel.Name) || vessel.RegisterTime == 0 || vessel.ReturnTime < 0) continue;
                if (cached != null && cached.ImportedAt > observed.At && times.TryGetValue(vessel.Name, out var imported)
                    && imported > now && imported > vessel.ReturnTime) continue;
                times[vessel.Name] = vessel.ReturnTime;
            }
        }
        return times.Count == 0 ? null : times.Values.Min();
    }
    public int? NextRegistrationCost(string fc)
    {
        Direct.TryGetValue(fc, out var direct);
        CompanyCaches.TryGetValue(fc, out var cache);
        var count = direct?.Submarines.Length ?? cache?.Data.Submarines.Length;
        var slots = direct?.Slots ?? cache?.Data.Slots;
        return count is >= 0 and < 4 && slots > count ? 2 * count + 1 : null;
    }

    public SharedCachedVoyage? FleetCache(SharedCharacter c){
        if(c.FcMember==false)return null;
        return CompanyCaches.GetValueOrDefault(c.FcId)??Caches.GetValueOrDefault(c.Id);
    }
    // Single history pass and indexed character matching; no history scan per event.
    public static SubmarineDisplayIndex Build(SharedRoster? roster,IEnumerable<SyncEvent> history)
    {
        var chars=(roster?.People??[]).SelectMany(p=>p.Characters).ToArray();
        static (string,string) Key(string name,string world)=>(name.ToUpperInvariant(),world.ToUpperInvariant());
        var actors=chars.GroupBy(c=>Key(c.Name,c.World)).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.First());
        var members=chars.Where(c=>c.FcMember!=false).Select(c=>(c.Id,c.FcId)).ToHashSet();
        var direct=new Dictionary<string,SharedVoyage>();var caches=new Dictionary<string,SharedCachedVoyage>();var supplies=new Dictionary<string,SharedSubmarineSupplies>();
        void Voyage(SharedVoyage v){if(!direct.TryGetValue(v.FcId,out var old)||v.At>old.At)direct[v.FcId]=v;}
        void Cache(SharedCachedVoyage v){if(members.Contains((v.CharacterId,v.Data.FcId))&&(!caches.TryGetValue(v.CharacterId,out var old)||v.ImportedAt>old.ImportedAt))caches[v.CharacterId]=v;}
        void Supply(SharedSubmarineSupplies v){if(members.Contains((v.CharacterId,v.Data.FcId))&&(!supplies.TryGetValue(v.CharacterId,out var old)||v.ObservedAt>old.ObservedAt))supplies[v.CharacterId]=v;}
        foreach(var v in roster?.Voyages??[])Voyage(v);
        foreach(var v in roster?.CachedVoyages??[])Cache(v);
        foreach(var v in roster?.SubmarineSupplies??[])Supply(v);
        var names=new Dictionary<string,string>();
        var chest = new Dictionary<string,FleetChestPage>();
        // All observers share the same FC tab. Empty snapshots clear a tab,
        // while legacy item-only records cannot establish quantities.
        void ObservePage(string key,DateTimeOffset at,uint[] items,StorageStack[]? stacks)
        {
            if(!key.StartsWith("fc:",StringComparison.Ordinal) ||
                (stacks is null && items.Length!=0) ||
                (chest.TryGetValue(key,out var previous) && previous.At>=at))return;
            chest[key]=FleetChestPage.From(at,stacks??[]);
        }
        if(roster?.FleetStock is {} stock)
            foreach(var (key,page) in stock)
                if(page is { Tanks:>=0, Kits:>=0 } && key.StartsWith("fc:",StringComparison.Ordinal))chest[key]=page;
        foreach(var e in roster?.ItemLocations??[])
            ObservePage(e.Key,e.At,e.Items,e.Stacks);
        foreach(var e in history){
            if(e.Storage is {} storage)ObservePage(storage.Key,e.At,storage.Items,storage.Stacks);
            if(e.Character?.FreeCompany is {} fc)names[fc.Id]=fc.Name;
            if(e.Voyage is {} v)Voyage(new(v.FcId,"Free Company",e.At,v.Submarines,v.Slots));
            if(e.CachedVoyage is null&&e.Supplies is null)continue;
            if(!actors.TryGetValue(Key(e.Actor.Name,e.Actor.HomeWorldName??""),out var c)||c.FcMember==false)continue;
            if(e.CachedVoyage is {} cv&&cv.FcId==c.FcId)Cache(new(c.Id,c.Name,c.World,c.FcId,e.At,cv));
            if(e.Supplies is {} sv&&sv.FcId==c.FcId)Supply(new(c.Id,e.At,sv));
        }
        foreach(var (id,v) in direct.ToArray())if(v.FcName=="Free Company"&&names.TryGetValue(id,out var name))direct[id]=v with {FcName=name};
        foreach(var (id,v) in caches.ToArray())if(v.FcName==v.Data.FcId&&names.TryGetValue(v.Data.FcId,out var name))caches[id]=v with {FcName=name};
        var result=new SubmarineDisplayIndex(direct,caches,supplies) { ChestPages = chest };
        // Resolve once per company in the background projection, never in the draw loop.
        if(roster!=null)
            foreach(var c in chars.Where(c=>c.FcMember!=false && !string.IsNullOrWhiteSpace(c.FcId))
                .DistinctBy(c=>(c.FcId,c.World)))
            {
                var company=direct.GetValueOrDefault(c.FcId)?.FcName ?? result.CompanyCaches.GetValueOrDefault(c.FcId)?.FcName ?? "";
                result.OwnerLabels[(c.FcId,c.World)]=SharedHousePresentation.FleetOwnerLabel(roster,c.FcId,c.World,company);
            }
        if(roster!=null)
        {
            var groups=roster.People.SelectMany(p=>p.Characters.Select(c=>(Person:p,Character:c)))
                .Where(x=>x.Character.FcMember==true&&!x.Character.FcMaster&&x.Character.FcId!="0"&&
                    !string.IsNullOrWhiteSpace(x.Character.FcId)&&!string.IsNullOrWhiteSpace(x.Character.World))
                .GroupBy(x=>(x.Character.FcId,x.Character.World));
            foreach(var group in groups)
            {
                var (id,world)=group.Key;
                if(!group.Select(x=>x.Person.Id).Distinct().Skip(1).Any()||
                   chars.Any(c=>c.FcMaster&&c.FcMember!=false&&c.FcId==id&&c.World==world))continue;
                var name=direct.GetValueOrDefault(id)?.FcName??result.CompanyCaches.GetValueOrDefault(id)?.FcName??"";
                if(SharedHousePresentation.CompanyMaster(roster,id,world,name)!=null)continue;
                foreach(var helper in group)
                {
                    var others=group.Where(x=>x.Person.Id!=helper.Person.Id&&x.Character.Id!=helper.Character.Id)
                        .Select(x=>$"{x.Character.Name} · {x.Person.Name} / {x.Character.Account}").Distinct().ToArray();
                    if(others.Length>0)result.SharedHelpers[helper.Character.Id]="Also helping this FC: "+string.Join(", ",others);
                }
            }
        }
        return result;
    }
}
