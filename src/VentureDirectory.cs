namespace EquinoxCompanion;

internal enum VentureState { Unrecorded, Away, Complete, Idle }

// A profile can be used for planning. Only CaptureVentures supplies the runner's observations.
internal sealed record VentureProfile(VentureRetainer Row, string Source = "")
{
    public VentureEvidence Saved {get;}=new();
    public bool Recorded => Source.Length == 0;
    public bool CanConfigure => Row.Job > 0 && (Recorded || Row.Level > 0);
    public bool NeedsBell => CanConfigure && (!Recorded || Row.Task>0 && Row.Return<=0);
    public VentureState State(long now) => !Recorded ? VentureState.Unrecorded :
        Row.Task == 0 ? VentureState.Idle : Row.Return <= 0 ? VentureState.Unrecorded :
        Row.Return <= now ? VentureState.Complete : VentureState.Away;
}

internal sealed record VentureSpaceReading(int Free,DateTimeOffset At,string Source);
internal sealed record VentureMarketReading(uint Gil,int Listings,DateTimeOffset At,string Job,DateTimeOffset? ProfileAt);

// Supplementary saved observations. Never published as new measurements or consumed by the runner.
internal sealed class VentureEvidence
{
    public VentureMarketReading? Market;
    public MarketIncome? Sale;
    public VentureProgress? Dispatch;
    public string MainHand="";
    public DateTimeOffset EquipmentAt;
    private readonly Dictionary<int,(DateTimeOffset At,int? Used)> pages=[];
    private (DateTimeOffset At,int Used)? organizer;
    public int Pages=>pages.Count;
    public (DateTimeOffset At,int Used)? Inventory
    {
        get
        {
            if(pages.Count!=7 || pages.Values.Any(x=>x.Used==null))return organizer;
            var at=pages.Values.Min(x=>x.At);
            if(organizer is {} known && known.At>=at)return known;
            return (at,pages.Values.Sum(x=>x.Used!.Value));
        }
    }

    public void Storage(int type,DateTimeOffset at,StorageStack[]? stacks)
    {
        if(type==11000 && at>EquipmentAt)
        {
            EquipmentAt=at;
            MainHand=stacks?.FirstOrDefault(x=>x.Positions?.Any(y=>y.Slot==1)==true)?.Name??"";
        }
        if(type is <10000 or >10006 || (pages.TryGetValue(type,out var old) && old.At>=at))return;
        pages[type]=(at,null);
        if(stacks==null || stacks.Any(s=>s.Positions is not {Length:>0}))return;
        var used=new HashSet<int>();
        foreach(var s in stacks)
            foreach(var p in s.Positions!)
                if(p.Slot is <1 or >25 || !used.Add(p.Slot))return;
        pages[type]=(at,used.Count);
    }

    public void Organizer(RetainerInventoryRecord record)
    {
        if(organizer is {} saved && saved.At>=record.At)return;
        var slots=record.Slots.Where(x=>x.Container is >=10000 and <=10006).ToArray();
        if(slots.Length==175 && slots.All(x=>x.Slot is >=0 and <25) && slots.DistinctBy(x=>(x.Container,x.Slot)).Count()==175)
            organizer=(record.At,slots.Count(x=>x.Item>0 && x.Quantity>0));
    }
}

internal sealed class VentureDirectory
{
    private readonly Dictionary<string,List<VentureProfile>> entries = [];
    public IReadOnlyList<VentureProfile> For(string character) =>
        entries.TryGetValue(character,out var rows) ? rows : Array.Empty<VentureProfile>();

    private readonly Dictionary<string,VentureSpaceReading> space = [];
    public VentureSpaceReading? FreeSpace(string id)=>space.GetValueOrDefault(id);

    // Cache this projection by immutable history array. Toggling a plan should never rescan the sale ledger.
    public static MarketIncome[] LatestSales(IEnumerable<MarketIncome> sales)
    {
        var latest=new Dictionary<(ulong,ulong,uint),MarketIncome>();
        foreach(var sale in sales)
        {
            if(sale.RetainerId==0 || sale.CharacterId==0 || string.IsNullOrWhiteSpace(sale.Retainer))continue;
            var key=(sale.CharacterId,sale.RetainerId,sale.WorldId);
            if(!latest.TryGetValue(key,out var old) || sale.At>old.At)latest[key]=sale;
        }
        return latest.Values.OrderByDescending(s=>s.At).ToArray();
    }

    public VentureDirectory(SharedRoster roster, Func<string,VentureRoster?> snapshot,
        IEnumerable<MarketRetainer> market, Dictionary<ulong,Dictionary<ulong,string>> organizer,
        DiscoveryReadIndex discoveries, IEnumerable<MarketIncome>? sales=null,
        IEnumerable<RetainerInventoryRecord>? inventories=null, IEnumerable<SyncEvent>? savedMarket=null,
        Func<string,VentureProgress?>? progress=null,Func<string,bool>? unavailable=null)
    {
        var characters = roster.People.SelectMany(p=>p.Characters).GroupBy(c=>c.Id)
            .Where(g=>g.Count()==1).Select(g=>g.First()).ToArray();
        var owners = characters.Where(c=>ulong.TryParse(c.ContentId,out var id) && id>0)
            .GroupBy(c=>ulong.Parse(c.ContentId)).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.First());
        var byId=characters.ToDictionary(c=>c.Id);
        foreach(var c in characters.Where(c=>unavailable?.Invoke(c.Id)!=true))
            entries[c.Id] = (snapshot(c.Id)?.Rows??[]).DistinctBy(r=>r.Id).Select(r=>new VentureProfile(r)).ToList();

        // Join on IDs only. A bell observation owns its identity, job, task and timer.
        // Historical evidence can decorate existing rows even if all ten slots are filled.
        VentureProfile? Add(string cid,ulong id,string name,string source,int job=0,int level=0)
        {
            if(id==0 || !entries.TryGetValue(cid,out var rows))return null;
            string key=id.ToString();
            var existing=rows.FirstOrDefault(x=>x.Row.Id==key);
            if(existing!=null)return existing;
            if(rows.Count>=10 || string.IsNullOrWhiteSpace(name))return null;
            name=name.Trim();
            if(name==key || name=="Retainer "+key || name.Contains("##") || name.Any(char.IsControl) ||
                rows.Any(x=>x.Row.Name.Equals(name,StringComparison.OrdinalIgnoreCase)))return null;
            var added=new VentureProfile(new(key,name,job,level,0,0),source);
            rows.Add(added);
            return added;
        }
        bool Match(ulong owner,string? world,out SharedCharacter character)
        {
            return owners.TryGetValue(owner,out character!) &&
                string.Equals(world,character.World,StringComparison.OrdinalIgnoreCase);
        }
        foreach(var r in market)
        {
            if(!Match(r.CharacterId,r.World,out var c) ||
                (!string.IsNullOrEmpty(r.SharedCharacterId) && r.SharedCharacterId!=c.Id))continue;
            if(Add(c.Id,r.Id,r.Name,"Equinox Market",(int)(r.JobId??0),r.Level??0) is {} profile)
                profile.Saved.Market=new(r.Gil,r.Stock.Length,r.At,r.Job,r.ProfileAt);
        }
        // An upload snapshot can retain a profile when the ledger no longer has its selling list.
        foreach(var e in savedMarket??[])
        {
            if(e.Market==null || !ulong.TryParse(e.Actor.ContentId,out var owner) ||
                !Match(owner,e.Actor.HomeWorldName,out var c))continue;
            foreach(var r in e.Market.Retainers)
            {
                if(!ulong.TryParse(r.Id,out var id) ||
                    Add(c.Id,id,r.Name,"Saved Market profile",(int)(r.JobId??0),r.Level??0) is not {} p)continue;
                p.Saved.Market??=new(r.Gil,r.Items.Length,r.ObservedAt,r.Job,r.ProfileAt);
                if(!p.Recorded && p.Row.Job==0 && r.JobId>0 && r.Level>0 &&
                    (p.Saved.Market.ProfileAt==null || r.ProfileAt>=p.Saved.Market.ProfileAt))
                {
                    var rows=entries[c.Id];
                    rows[rows.IndexOf(p)]=p with{Row=p.Row with{Job=(int)r.JobId.Value,Level=r.Level.Value}};
                }
            }
        }

        void Storage(string cid,string key,string name,DateTimeOffset at,StorageStack[]? stacks)
        {
            if(string.IsNullOrWhiteSpace(name) || !key.StartsWith("retainer:",StringComparison.Ordinal))return;
            var parts=key.Split(':');
            if(parts.Length!=3 || !ulong.TryParse(parts[1],out var id) ||
                !ulong.TryParse(parts[2],out var type) ||
                !(RetainerRetrieval.IsRetainerStorage(type) || type is 11000 or 12002))return;
            var label=name.Split(" · ",2)[0];
            if(label.StartsWith("Retainer ",StringComparison.Ordinal))label=label[9..];
            if(!label.Contains(' ') && Add(cid,id,label,"Retainer inventory") is {} profile)
                profile.Saved.Storage((int)type,at,stacks);
        }
        foreach(var (owner,c) in owners)
        {
            if(organizer.TryGetValue(owner,out var known))
                foreach(var (id,name) in known)Add(c.Id,id,name,"Organizer");
            foreach(var e in discoveries.StorageFor(c.ContentId).Where(e=>e.Storage!.Key.StartsWith("retainer:",StringComparison.Ordinal)).OrderByDescending(x=>x.At))
                if(e.Storage is {} s)Storage(c.Id,s.Key,s.Name,e.At,s.Stacks);
        }
        foreach(var s in (roster.ItemLocations??[]).Where(s=>s.Key.StartsWith("retainer:",StringComparison.Ordinal))
                    .OrderByDescending(s=>s.At))
            if(entries.ContainsKey(s.OwnerId))Storage(s.OwnerId,s.Key,s.Name,s.At,s.Stacks);

        foreach(var sale in sales??[])
            if(sale.RetainerId!=0 && Match(sale.CharacterId,sale.World,out var owner) &&
                Add(owner.Id,sale.RetainerId,sale.Retainer,"Market history") is {} p)p.Saved.Sale??=sale;
        foreach(var inv in inventories??[])
            if(owners.TryGetValue(inv.Character,out var c) && Add(c.Id,inv.Retainer,"","") is {} p)
                p.Saved.Organizer(inv);

        foreach(var (cid,rows) in entries)
            foreach(var p in rows)
                if(progress?.Invoke(cid+"/"+p.Row.Id) is {Last:>0,Timer:>0 and <=253402300799} receipt)
                    p.Saved.Dispatch=receipt;

        // Submarines already records character bag space. Never substitute FC or retainer space.
        void Supply(string id,SubmarineSupplies data,DateTimeOffset at)
        {
            if(!byId.TryGetValue(id,out var c) || c.FcId!=data.FcId || !SubmarineSupplyStatus.Valid(data))return;
            if(!space.TryGetValue(id,out var old) || at>old.At)space[id]=new(data.InventorySpace,at,"Submarines");
        }
        foreach(var record in roster.SubmarineSupplies??[])Supply(record.CharacterId,record.Data,record.ObservedAt);
        foreach(var (owner,c) in owners)
            if(discoveries.Last("submarines.supplies",c.ContentId) is {Supplies:{} data} e &&
                Match(owner,e.Actor.HomeWorldName,out _))Supply(c.Id,data,e.At);
        foreach(var cached in (roster.CachedVoyages??[]).OrderByDescending(x=>x.ImportedAt))
            if(byId.TryGetValue(cached.CharacterId,out var c) && c.FcId==cached.Data.FcId && c.World==cached.World &&
                cached.Data.InventorySpace is >=0 and <=140)
                space.TryAdd(c.Id,new(cached.Data.InventorySpace.Value,cached.ImportedAt,"Submarine cache"));
    }

    public static IGrouping<string,SharedCharacter>[] Accounts(IEnumerable<SharedCharacter> ordered,string current) =>
        ordered.OrderByDescending(c=>c.Id==current).GroupBy(SharedCharacterGrouping.AccountKey).ToArray();

    public static IGrouping<string,SharedCharacter>[] Groups(IEnumerable<SharedCharacter> account,string current) =>
        account.OrderByDescending(c=>c.Id==current).GroupBy(SharedCharacterGrouping.Group)
            .OrderByDescending(g=>g.First().Id==current)
            .ThenBy(g=>g.Key switch{"Regulars"=>0,"Floaters"=>1,"Empty"=>2,_=>3}).ToArray();
}

internal enum PreparationScope { Selected, Visible, All }

// A one-time edit. Null keeps the character's existing value, including a nonzero gil cap.
internal readonly record struct PreparationEdit(bool? Include=null,bool? Auto=null,bool? Withdraw=null,
    bool? Yield=null,int? Daily=null,int? Keep=null,bool Recommend=false)
{
    public bool Valid => (Daily is null or >=0 and <=999999999) && (Keep is null or >=0 and <=999999999);
    public VentureGearRules Apply(VentureGearRules current)
    {
        if(!Valid)throw new ArgumentOutOfRangeException(nameof(PreparationEdit));
        return current with{Auto=Auto??current.Auto,Withdraw=Withdraw??current.Withdraw,
            Yield=Yield??current.Yield,Daily=Daily??current.Daily,Keep=Keep??current.Keep};
    }

    public static SharedCharacter[] Targets(SharedPerson person,SharedCharacter[] visible,
        IReadOnlySet<string> selected,PreparationScope scope)
    {
        var allowed=person.Characters.Select(c=>c.Id).Where(id=>!string.IsNullOrWhiteSpace(id)).ToHashSet();
        IEnumerable<SharedCharacter> source=scope switch{
            PreparationScope.Selected=>visible.Where(c=>selected.Contains(c.Id)),
            PreparationScope.Visible=>visible,
            PreparationScope.All=>person.Characters,
            _=>Array.Empty<SharedCharacter>()};
        return source.Where(c=>allowed.Contains(c.Id)).DistinctBy(c=>c.Id).ToArray();
    }
}

internal readonly record struct VentureSelection(int Enabled,int Eligible)
{
    public bool All => Eligible>0 && Enabled==Eligible;
    public bool Partial => Enabled>0 && !All;

    // These rows may request a visit. Only a live bell reading can authorize work.
    public static VentureRetainer[] VerifyAtBell(IEnumerable<VentureProfile> profiles,
        Func<VentureRetainer,VentureOrder> order, Func<VentureRetainer,bool> deferred) =>
        profiles.Where(p=>p.NeedsBell && order(p.Row).Enabled && !deferred(p.Row)).Select(p=>p.Row).ToArray();

    public static VentureSelection Count(IEnumerable<VentureProfile> rows,Func<VentureRetainer,VentureOrder> order)
    {
        int enabled=0,eligible=0;
        foreach(var profile in rows.Where(p=>p.CanConfigure))
        {
            eligible++;
            if(order(profile.Row).Enabled)enabled++;
        }
        return new(enabled,eligible);
    }

    public static IEnumerable<(VentureRetainer Row,VentureOrder Order)> Toggle(
        IEnumerable<VentureProfile> rows, Func<VentureRetainer,VentureOrder> order, bool enabled)
    {
        foreach(var profile in rows.Where(p=>p.CanConfigure))
        {
            var previous=order(profile.Row);
            if(previous.Enabled!=enabled)yield return (profile.Row,previous with{Enabled=enabled});
        }
    }
}
