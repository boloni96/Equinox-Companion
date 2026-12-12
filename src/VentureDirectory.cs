namespace EquinoxCompanion;

internal enum VentureState { Unrecorded, Away, Complete, Idle }

// A profile can be used for planning. Only CaptureVentures supplies the runner's observations.
internal sealed record VentureProfile(VentureRetainer Row, string Source = "")
{
    public bool Recorded => Source.Length == 0;
    public bool CanConfigure => Row.Job > 0 && (Recorded || Row.Level > 0);
    public VentureState State(long now) => !Recorded ? VentureState.Unrecorded :
        Row.Task == 0 ? VentureState.Idle : Row.Return <= 0 ? VentureState.Unrecorded :
        Row.Return <= now ? VentureState.Complete : VentureState.Away;
}

internal sealed class VentureDirectory
{
    private readonly Dictionary<string,List<VentureProfile>> entries = [];
    public IReadOnlyList<VentureProfile> For(string character) =>
        entries.TryGetValue(character,out var rows) ? rows : Array.Empty<VentureProfile>();

    public VentureDirectory(SharedRoster roster, Func<string,VentureRoster?> snapshot,
        IEnumerable<MarketRetainer> market, Dictionary<ulong,Dictionary<ulong,string>> organizer,
        DiscoveryReadIndex discoveries)
    {
        var characters = roster.People.SelectMany(p=>p.Characters).GroupBy(c=>c.Id)
            .Where(g=>g.Count()==1).Select(g=>g.First()).ToArray();
        var owners = characters.Where(c=>ulong.TryParse(c.ContentId,out var id) && id>0)
            .GroupBy(c=>ulong.Parse(c.ContentId)).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.First());
        foreach(var c in characters)
            entries[c.Id] = (snapshot(c.Id)?.Rows??[]).DistinctBy(r=>r.Id).Select(r=>new VentureProfile(r)).ToList();

        void Add(string cid,ulong id,string name,string source,int job=0,int level=0)
        {
            if(id==0 || !entries.TryGetValue(cid,out var rows) || rows.Count>=10 || string.IsNullOrWhiteSpace(name))return;
            name=name.Trim();
            string key=id.ToString();
            if(name==key || name=="Retainer "+key || name.Contains("##") ||
                rows.Any(x=>x.Row.Id==key || x.Row.Name.Equals(name,StringComparison.OrdinalIgnoreCase)))return;
            rows.Add(new(new(key,name,job,level,0,0),source));
        }
        // Never identify a character by display name, or a retainer by a public listing.
        foreach(var r in market)
        {
            if(!owners.TryGetValue(r.CharacterId,out var c) ||
                !string.Equals(r.World,c.World,StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(r.SharedCharacterId) && r.SharedCharacterId!=c.Id))continue;
            Add(c.Id,r.Id,r.Name,"Equinox Market",(int)(r.JobId??0),r.Level??0);
        }

        void Storage(string cid,string key,string name)
        {
            if(string.IsNullOrWhiteSpace(name) || !key.StartsWith("retainer:",StringComparison.Ordinal))return;
            var parts=key.Split(':');
            if(parts.Length!=3 || !ulong.TryParse(parts[1],out var id) ||
                !ulong.TryParse(parts[2],out var type) ||
                !(RetainerRetrieval.IsRetainerStorage(type) || type is 11000 or 12002))return;
            var label=name.Split(" · ",2)[0];
            if(label.StartsWith("Retainer ",StringComparison.Ordinal))label=label[9..];
            if(!label.Contains(' '))Add(cid,id,label,"Retainer inventory");
        }
        foreach(var (owner,c) in owners)
        {
            if(organizer.TryGetValue(owner,out var known))
                foreach(var (id,name) in known)Add(c.Id,id,name,"Organizer");
            if(entries[c.Id].Count>=10)continue;
            foreach(var e in discoveries.StorageFor(c.ContentId).OrderByDescending(x=>x.At))
                if(e.Storage is {} s)Storage(c.Id,s.Key,s.Name);
        }
        foreach(var s in (roster.ItemLocations??[]).Where(s=>s.Key.StartsWith("retainer:",StringComparison.Ordinal))
                    .OrderByDescending(s=>s.At))
            if(entries.TryGetValue(s.OwnerId,out var rows) && rows.Count<10)Storage(s.OwnerId,s.Key,s.Name);
    }

    public static IGrouping<string,SharedCharacter>[] Accounts(IEnumerable<SharedCharacter> ordered,string current) =>
        ordered.OrderByDescending(c=>c.Id==current).GroupBy(SharedCharacterGrouping.AccountKey).ToArray();

    public static IGrouping<string,SharedCharacter>[] Groups(IEnumerable<SharedCharacter> account,string current) =>
        account.OrderByDescending(c=>c.Id==current).GroupBy(SharedCharacterGrouping.Group)
            .OrderByDescending(g=>g.First().Id==current)
            .ThenBy(g=>g.Key switch{"Regulars"=>0,"Floaters"=>1,"Empty"=>2,_=>3}).ToArray();
}

internal readonly record struct VentureSelection(int Enabled,int Eligible)
{
    public bool All => Eligible>0 && Enabled==Eligible;
    public bool Partial => Enabled>0 && !All;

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
