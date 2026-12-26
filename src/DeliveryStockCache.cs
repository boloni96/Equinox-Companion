namespace EquinoxCompanion;

// A delivery refresh still reads the carrier's live bags. Only the stored
// evidence for other characters may be reused between refreshes.
internal sealed class DeliveryStockCache
{
    internal sealed record View(DeliveryBagIndex Bags,Dictionary<string,SharedSubmarineSupplies> Supplies);
    private DiscoveryReadIndex? index;
    private long revision;
    private WeakReference<SharedRoster>? source;
    private View? saved;

    internal View Read(SharedRoster? roster,DiscoveryReadIndex reads,bool force)
    {
        if(!force&&saved!=null&&ReferenceEquals(index,reads)&&revision==reads.DeliveryRevision&&
            source!=null&&source.TryGetTarget(out var current)&&ReferenceEquals(current,roster))return saved;
        var next=new View(BagRecords(roster,reads),SupplyRecords(roster,reads));
        index=reads;revision=reads.DeliveryRevision;
        source=roster==null?null:new WeakReference<SharedRoster>(roster);
        return saved=next;
    }

    internal static DeliveryBagIndex BagRecords(SharedRoster? roster,DiscoveryReadIndex reads)
    {
        var result=new DeliveryBagIndex();
        if(roster==null)return result;
        foreach(var location in roster.ItemLocations??[])
            result.Observe(location.OwnerId,location.Key,location.At,location.Items,location.Stacks);
        foreach(var person in roster.People)
        foreach(var character in person.Characters){
            if(!ulong.TryParse(character.ContentId,out var contentId)||contentId==0)continue;
            foreach(var entry in reads.StorageFor(character.ContentId))
                if(entry.Storage is {} page)result.Observe(character.Id,page.Key,entry.At,page.Items,page.Stacks);
        }
        return result;
    }

    internal static Dictionary<string,SharedSubmarineSupplies> SupplyRecords(SharedRoster? roster,DiscoveryReadIndex reads)
    {
        var records=new Dictionary<string,SharedSubmarineSupplies>();
        if(roster==null)return records;
        var chars=roster.People.SelectMany(p=>p.Characters).ToArray();
        var byName=chars.ToLookup(c=>c.Name,StringComparer.OrdinalIgnoreCase);
        var memberships=chars.Where(c=>c.FcMember!=false).Select(c=>(c.Id,c.FcId)).ToHashSet();
        void Add(SharedSubmarineSupplies value){
            if(!memberships.Contains((value.CharacterId,value.Data.FcId)))return;
            // A tie keeps the first observation, including a paired reading at the same time.
            if(!records.TryGetValue(value.CharacterId,out var found)||found.ObservedAt<value.ObservedAt)
                records[value.CharacterId]=value;
        }
        foreach(var direct in roster.SubmarineSupplies??[])Add(direct);
        foreach(var e in reads.SupplySamples){
            if(e.Supplies is not {} supply)continue;
            SharedCharacter? match=null;
            foreach(var c in byName[e.Actor.Name]){
                if(!string.Equals(c.World,e.Actor.HomeWorldName,StringComparison.OrdinalIgnoreCase))continue;
                if(match!=null){match=null;break;}
                match=c;
            }
            if(match!=null&&match.FcMember!=false&&match.FcId==supply.FcId)
                Add(new(match.Id,e.At,supply));
        }
        return records;
    }
}
