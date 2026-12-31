namespace EquinoxCompanion;
public sealed class ItemSearchIndex
{
    public readonly (SharedItemLocation Location,StorageStack Stack,string Alias)[] Rows;
    public int LocationCount {get;}
    private ItemSearchIndex(int count,(SharedItemLocation,StorageStack,string)[] rows){LocationCount=count;Rows=rows;}
    private static Dictionary<string,string> ChestNames(SharedRoster? roster,SharedCharacter[] chars)
    {
        var names=new Dictionary<string,string>();
        void Remember(string id,string? name)
        {
            if(string.IsNullOrWhiteSpace(id) || id=="0" || string.IsNullOrWhiteSpace(name))return;
            name=name.Trim();
            if(name is "Free Company" or "Company Chest" or "FC chest" ||
                name==id || name=="fc:"+id || name=="FC "+id)return;
            names.TryAdd("fc:"+id,name);
        }
        // Resolve once per index, by FC ID only. A newer local tab scan can
        // replace the shared stacks without losing a recorded company name.
        foreach(var v in (roster?.Voyages??[]).OrderByDescending(v=>v.At))Remember(v.FcId,v.FcName);
        foreach(var h in chars.SelectMany(c=>c.Houses).Concat(roster?.GardenHouses??[]))
            if(h.Type=="Free Company house")Remember(h.FcId,h.FcName);
        foreach(var v in (roster?.CachedVoyages??[]).OrderByDescending(v=>v.ImportedAt))Remember(v.Data.FcId,v.FcName);
        foreach(var l in roster?.ItemLocations??[])
            if(l.OwnerId.StartsWith("fc:",StringComparison.Ordinal))Remember(l.OwnerId[3..],l.OwnerName);
        return names;
    }
    internal static Dictionary<string,SharedCharacter> ChestMembers(SharedCharacter[] visible,string? current)
    {
        // Prefer the logged-in character, then the master, within the active filters.
        var members=new Dictionary<string,SharedCharacter>();
        foreach(var c in visible)
        {
            if(c.FcMember==false || string.IsNullOrWhiteSpace(c.FcId) || c.FcId=="0")continue;
            var owner="fc:"+c.FcId;
            if(!members.TryGetValue(owner,out var first) || c.Id==current || first.Id!=current && c.FcMaster && !first.FcMaster)
                members[owner]=c;
        }
        return members;
    }
    internal static string ChestLabel(SharedItemLocation location,SharedCharacter member)
    {
        var world=string.IsNullOrWhiteSpace(member.World)?"World unknown":member.World;
        return $"{location.OwnerName} @ {world} · {member.Name}";
    }
    public static ItemSearchIndex Build(SharedRoster? roster,SyncEvent[] observations,IReadOnlyDictionary<uint,string> names)
    {
        var chars=roster?.People.SelectMany(p=>p.Characters).ToArray()??[];
        var companies=ChestNames(roster,chars);
        var byContent=chars.Where(c=>c.ContentId.Length>0).GroupBy(c=>c.ContentId).ToDictionary(g=>g.Key,g=>g.First());
        var houseCharacters=chars.SelectMany(c=>c.Houses.Select(h=>(h.GameHouseId,c.Id))).GroupBy(x=>x.GameHouseId).ToDictionary(g=>g.Key,g=>g.Select(x=>x.Id).Distinct().ToArray());
        var locations=(roster?.ItemLocations??[]).GroupBy(x=>(x.OwnerId,x.Key)).ToDictionary(g=>g.Key,g=>g.MaxBy(x=>x.At)!);
        // Reduce retained history before projecting names and shared membership.
        var latest=observations.Where(e=>e.Kind=="storage.observed"&&e.Storage!=null).GroupBy(e=>(e.Actor.ContentId,e.Storage!.Key)).Select(g=>g.MaxBy(e=>e.At)!);
        foreach(var e in latest){
            if(!byContent.TryGetValue(e.Actor.ContentId,out var c))continue;
            var s=e.Storage!;var parts=s.Key.Split(':');var fc=s.Key.StartsWith("fc:")&&parts.Length>1?parts[1]:null;
            if(fc!=null&&(c.FcMember==false||c.FcId!=fc))continue;
            var housing=s.Key.StartsWith("house:")&&parts.Length>1;
            var owner=housing?"house:"+parts[1]:fc==null?c.Id:"fc:"+fc;var key=(owner,s.Key);
            if(locations.TryGetValue(key,out var old)&&old.At>=e.At)continue;
            locations[key]=new(owner,housing?"Housing · shared observation":fc==null?c.Name+" @ "+c.World:"Free Company",s.Key,s.Name,e.At,s.Items,s.Stacks,housing?(old?.CharacterIds??[]).Append(c.Id).Concat(houseCharacters.GetValueOrDefault(parts[1])??[]).Distinct().ToArray():null);
        }
        var rows=locations.Values.Select(location=>location.OwnerId.StartsWith("fc:",StringComparison.Ordinal)
            ?location with{OwnerName=companies.GetValueOrDefault(location.OwnerId)??"FC "+location.OwnerId[3..]}:location)
            .SelectMany(location=>(location.Stacks??location.Items.Select(id=>new StorageStack(id,0,false,names.GetValueOrDefault(id)??$"Item {id}")).ToArray())
            .Select(stack=>(location,stack with{Name=names.GetValueOrDefault(stack.ItemId)??stack.Name},stack.Name))).ToArray();
        return new(locations.Count,rows);
    }
    public (SharedItemLocation Location,StorageStack Stack)[] Search(string query,uint? exact)
    {
        query=query.Trim();if(query.Length==0)return [];
        return Rows.Where(r=>exact is {} id?r.Stack.ItemId==id:r.Stack.ItemId.ToString()==query||r.Stack.Name.Contains(query,StringComparison.OrdinalIgnoreCase)||r.Alias.Contains(query,StringComparison.OrdinalIgnoreCase)).Select(r=>(r.Location,r.Stack)).ToArray();
    }
}
