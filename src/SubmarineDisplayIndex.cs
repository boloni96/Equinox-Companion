namespace EquinoxCompanion;

public sealed record SubmarineDisplayIndex(Dictionary<string,SharedVoyage> Direct,
    Dictionary<string,SharedCachedVoyage> Caches,Dictionary<string,SharedSubmarineSupplies> Supplies)
{
    public Dictionary<(string Fc,string World),string> OwnerLabels { get; } = new();
    public Dictionary<string,FleetChestPage> ChestPages { get; private init; } = new();
    // A character who hasn't visited the workshop may report 0/0 for an active FC.
    // Preserve an explicit unlock for an empty FC, but never replace a populated fleet with it.
    private static bool HasFleetInfo(SharedCachedVoyage c) =>
        c.Data.Submarines.Length>0 || c.Data.Slots is >=1 and <=4;
    public Dictionary<string,SharedCachedVoyage> CompanyCaches {get;}=Caches.Values
        .Where(c=>!string.IsNullOrWhiteSpace(c.Data.FcId)&&c.Data.FcId!="0"&&HasFleetInfo(c))
        .GroupBy(c=>c.Data.FcId).ToDictionary(g=>g.Key,g=>g.MaxBy(c=>(c.Data.Submarines.Length>0,c.ImportedAt))!);
    internal sealed record FirstKitOption(string Company,string Character,string World);
    internal Dictionary<string,FirstKitOption> UnverifiedFirst {get;}=new();
    // Cache import time is not an observation time. An expired imported timer
    // must not override a measured departure whose return is still in the future.
    public long? NextEnabledReturn(string fc, Func<string, bool> enabled, long now)
    {
        var times = RecordedTimers(fc, enabled, now);
        return times.Count == 0 ? null : times.Values.Min();
    }

    internal Dictionary<string,long> RecordedTimers(string fc, Func<string,bool> enabled, long now)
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
        return times;
    }
    public sealed record Totals(int Companies,int Subs,int Returned,int Away,int Idle,int Repairs,int OpenSlots,long? Next);
    public Totals Summary(IEnumerable<string> companies,long now)
    {
        int count=0,returned=0,away=0,idle=0,repairs=0,open=0;
        long? next=null;
        void Vessel(long time)
        {
            if(time<=0)idle++;
            else if(time<=now)returned++;
            else {away++;if(next==null||time<next.Value)next=time;}
        }
        foreach(var id in companies.Distinct())
        {
            if(string.IsNullOrWhiteSpace(id)||id=="0")continue;
            Direct.TryGetValue(id,out var fleet);
            CompanyCaches.TryGetValue(id,out var cache);
            if(fleet==null&&cache==null)continue;
            count++;
            var registered=fleet?.Submarines.Length??cache!.Data.Submarines.Length;
            if((fleet?.Slots??cache?.Data.Slots) is int slots)open+=Math.Max(0,slots-registered);
            if(fleet!=null)
                foreach(var sub in fleet.Submarines){Vessel(sub.ReturnTime);if(sub.NeedsRepair==true)repairs++;}
            else foreach(var sub in cache!.Data.Submarines)Vessel(sub.ReturnTime);
        }
        return new(count,returned+away+idle,returned,away,idle,repairs,open,next);
    }

    public int? NextRegistrationCost(string fc)
    {
        var (count,slots)=RegistrationSlots(fc);
        return count is >=0 and <4 && slots>count ? 2*count+1 : null;
    }

    internal (int Registered,int Slots) RegistrationSlots(string fc,bool includeFirst=false)
    {
        Direct.TryGetValue(fc,out var direct);
        CompanyCaches.TryGetValue(fc,out var cache);
        var count=direct?.Submarines.Length??cache?.Data.Submarines.Length??0;
        var slots=direct?.Slots??cache?.Data.Slots;
        if(count==0 && includeFirst && UnverifiedFirst.ContainsKey(fc))return (0,1);
        return (count,slots is >=1 and <=4?slots.Value:0);
    }

    internal bool KitStillOpen(string fc,int[] requested,bool includeFirst)
    {
        var (registered,slots)=RegistrationSlots(fc,includeFirst);
        return requested.Length>0 && requested.All(n=>n>registered && n<=slots);
    }
    public SharedCachedVoyage? FleetCache(SharedCharacter c){
        if(c.FcMember==false)return null;
        return CompanyCaches.GetValueOrDefault(c.FcId)??Caches.GetValueOrDefault(c.Id);
    }

    // A second FC member can import a two-week-old trip seconds after a fresh one.
    // Never combine its rank or build with another departure. RecordedTimers already
    // chose the trip. The workshop wins ties, including idle and re-registered boats.
    internal (CachedSubmarine? Saved,bool CachedFirst,int Rank) VesselForReturn(
        string fc,string name,long returns,SubmarineDetails? workshop)
    {
        bool observed=workshop!=null && workshop.ReturnTime==returns;
        CachedSubmarine? Match(SharedCachedVoyage? record)=>record?.Data.Submarines
            .FirstOrDefault(s=>s.Name==name && s.ReturnTime==returns);
        var saved=Match(CompanyCaches.GetValueOrDefault(fc));
        if(saved==null && returns>0)
            saved=Caches.Values.Where(c=>c.Data.FcId==fc).OrderByDescending(c=>c.ImportedAt)
                .Select(Match).FirstOrDefault(s=>s!=null);
        bool useCache=saved!=null && (!observed || workshop!.Rank<=0 && saved.Rank>0);
        return (saved,useCache,useCache?saved!.Rank:observed?workshop!.Rank:0);
    }
    // Single history pass and indexed character matching; no history scan per event.
    public static SubmarineDisplayIndex Build(SharedRoster? roster,IEnumerable<SyncEvent> history,
        IReadOnlyDictionary<string,DateTimeOffset>? firstOffers=null)
    {
        var chars=(roster?.People??[]).SelectMany(p=>p.Characters).ToArray();
        static (string,string) Key(string name,string world)=>(name.ToUpperInvariant(),world.ToUpperInvariant());
        var actors=chars.GroupBy(c=>Key(c.Name,c.World)).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.First());
        var members=chars.Where(c=>c.FcMember!=false).Select(c=>(c.Id,c.FcId)).ToHashSet();
        var direct=new Dictionary<string,SharedVoyage>();var caches=new Dictionary<string,SharedCachedVoyage>();var supplies=new Dictionary<string,SharedSubmarineSupplies>();
        // A fleet snapshot replaces timers and fittings. Sector discoveries
        // persist across visits, including partial and legacy observations.
        var discoveries=new Dictionary<string,HashSet<int>>();
        void Voyage(SharedVoyage v){
            if(!direct.TryGetValue(v.FcId,out var old)||v.At>old.At)direct[v.FcId]=v;
            if(v.UnlockedSectors==null)return;
            if(!discoveries.TryGetValue(v.FcId,out var found))discoveries[v.FcId]=found=[];
            foreach(var id in v.UnlockedSectors)if(id is >0 and <=255)found.Add(id);
        }
        var recorded=new Dictionary<string,SharedCachedVoyage>();
        void Cache(SharedCachedVoyage v){
            if(!members.Contains((v.CharacterId,v.Data.FcId)))return;
            if(!caches.TryGetValue(v.CharacterId,out var old)||v.ImportedAt>old.ImportedAt)caches[v.CharacterId]=v;
            // Keep the latest bag/supply snapshot independently of the last usable fleet.
            if(HasFleetInfo(v) && (!recorded.TryGetValue(v.Data.FcId,out var best) ||
                (v.Data.Submarines.Length>0,v.ImportedAt).CompareTo((best.Data.Submarines.Length>0,best.ImportedAt))>0))
                recorded[v.Data.FcId]=v;
        }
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
            if(e.Voyage is {} v)Voyage(new(v.FcId,"Free Company",e.At,v.Submarines,v.Slots,v.UnlockedSectors));
            if(e.CachedVoyage is null&&e.Supplies is null)continue;
            if(!actors.TryGetValue(Key(e.Actor.Name,e.Actor.HomeWorldName??""),out var c)||c.FcMember==false)continue;
            if(e.CachedVoyage is {} cv&&cv.FcId==c.FcId)Cache(new(c.Id,c.Name,c.World,c.FcId,e.At,cv));
            if(e.Supplies is {} sv&&sv.FcId==c.FcId)Supply(new(c.Id,e.At,sv));
        }
        foreach(var (id,sectors) in discoveries)direct[id]=direct[id] with{UnlockedSectors=sectors.Order().ToArray()};
        foreach(var (id,v) in direct.ToArray())if(v.FcName=="Free Company"&&names.TryGetValue(id,out var name))direct[id]=v with {FcName=name};
        foreach(var (id,v) in caches.ToArray())if(v.FcName==v.Data.FcId&&names.TryGetValue(v.Data.FcId,out var name))caches[id]=v with {FcName=name};
        var result=new SubmarineDisplayIndex(direct,caches,supplies) { ChestPages = chest };
        foreach(var (id,v) in recorded){
            if(string.IsNullOrWhiteSpace(id)||id=="0")continue;
            result.CompanyCaches[id]=v.FcName==id && names.TryGetValue(id,out var label)?v with{FcName=label}:v;
            if(direct.TryGetValue(id,out var observation) && observation.Submarines.Length==0 &&
                (v.Data.Submarines.Length>0 || observation.Slots is not (>=1 and <=4)))direct.Remove(id);
        }
        var houses=chars.SelectMany(c=>c.Houses).Concat(roster?.GardenHouses??[])
            .Where(h=>h.Type=="Free Company house" && !string.IsNullOrWhiteSpace(h.FcId)).ToLookup(h=>h.FcId);
        foreach(var group in chars.Where(c=>c.FcMember!=false && !string.IsNullOrWhiteSpace(c.FcId) && c.FcId!="0")
            .GroupBy(c=>c.FcId)){
            var id=group.Key;
            if(result.CompanyCaches.ContainsKey(id) || direct.TryGetValue(id,out var live) &&
                (live.Submarines.Length>0 || live.Slots is >=1 and <=4))continue;
            var member=group.OrderByDescending(c=>c.FcMaster).First();
            var label=new[]{houses[id].FirstOrDefault()?.FcName,names.GetValueOrDefault(id),
                caches.GetValueOrDefault(member.Id)?.FcName,live?.FcName}
                .FirstOrDefault(n=>!string.IsNullOrWhiteSpace(n) && n!="Free Company" && n!=id)??"FC "+id;
            if(firstOffers!=null && firstOffers.TryGetValue(id,out var at))
                direct[id]=new(id,label,at,[],1);
            else result.UnverifiedFirst[id]=new(label,member.Name,member.World);
        }
        // Resolve once per company in the background projection, never in the draw loop.
        if(roster!=null)
            foreach(var c in chars.Where(c=>c.FcMember!=false && !string.IsNullOrWhiteSpace(c.FcId))
                .DistinctBy(c=>(c.FcId,c.World)))
            {
                var company=direct.GetValueOrDefault(c.FcId)?.FcName ?? result.CompanyCaches.GetValueOrDefault(c.FcId)?.FcName ?? "";
                result.OwnerLabels[(c.FcId,c.World)]=SharedHousePresentation.FleetOwnerLabel(roster,c.FcId,c.World,company);
            }
        return result;
    }
}
