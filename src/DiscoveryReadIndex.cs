namespace EquinoxCompanion;

// Append-only reads are incremental; replacement/pruning rebuilds from durable records.
// Only used on the framework/draw thread. Background workers receive copied arrays.
public sealed class DiscoveryReadIndex
{
    private IReadOnlyList<SyncEvent>? source;
    private int count;
    private readonly List<SyncEvent> garden=[];
    private readonly List<SyncEvent> supplies=[];
    internal IReadOnlyList<SyncEvent> SupplySamples=>supplies;
    internal long DeliveryRevision {get;private set;}
    private readonly Dictionary<string,Dictionary<string,SyncEvent>> storage=[];
    // Only one latest record per actor and housing page, including empty pages.
    private readonly Dictionary<(string Actor,string Key),SyncEvent> housing=[];
    private readonly Dictionary<string,long> storageRevisions=[];
    private long storageEpoch;
    public long StorageRevision(string actor)=>storageRevisions.GetValueOrDefault(actor,storageEpoch);
    public long HousingRevision {get;private set;}
    public long GatherStorageRevision {get;private set;}
    public IEnumerable<SyncEvent> HousingStorage()=>housing.Values;
    public long GardenRevision {get;private set;}
    public IReadOnlyList<SyncEvent> GardenEvents=>garden;
    public IEnumerable<SyncEvent> AllStorage()=>storage.Values.SelectMany(rows=>rows.Values);
    public IEnumerable<SyncEvent> StorageFor(string actor)=>storage.TryGetValue(actor,out var rows)?rows.Values:Array.Empty<SyncEvent>();
    private SyncEvent? tail;
    private readonly Dictionary<string,List<SyncEvent>> kinds=[];
    private readonly Dictionary<(string Kind,string Actor,string House,string Storage),SyncEvent> latest=[];
    private readonly Dictionary<(string Actor,string House),DateTimeOffset> placards=[];
    private readonly Dictionary<string,Dictionary<(string Cycle,string District,int Ward,int Plot,int Entry),SyncEvent>> bids=[];
    internal bool SawPlacard(string actor,string house,DateTimeOffset since)=>
        placards.TryGetValue((actor,house),out var seen) && seen>=since;
    // Resolving a bid may record another observation, so give the caller a snapshot.
    internal SyncEvent[] LatestBids(string actor)=>bids.TryGetValue(actor,out var entries)?entries.Values.ToArray():[];
    private readonly Dictionary<(string House,int? Patch,int? Bed),DateTimeOffset> empty=[];
    public long Revision {get;private set;}
    public long IndexedRecords {get;private set;}
    public void Refresh(IReadOnlyList<SyncEvent> rows)
    {
        if(!ReferenceEquals(source,rows)||rows.Count<count||(count>0&&!ReferenceEquals(rows[count-1],tail)))
        {source=rows;count=0;tail=null;kinds.Clear();latest.Clear();placards.Clear();bids.Clear();empty.Clear();garden.Clear();supplies.Clear();DeliveryRevision++;storage.Clear();storageRevisions.Clear();storageEpoch=Revision+1;housing.Clear();HousingRevision++;GatherStorageRevision++;GardenRevision++;Revision++;}
        for(;count<rows.Count;count++)
        {
            var e=rows[count];IndexedRecords++;Revision++;
            if(e.Kind.StartsWith("garden.",StringComparison.Ordinal)){garden.Add(e);GardenRevision++;}
            if(e.Supplies!=null){supplies.Add(e);DeliveryRevision++;}
            if(e.Storage is {} box){
                if(!storage.TryGetValue(e.Actor.ContentId,out var boxes))storage[e.Actor.ContentId]=boxes=[];
                if(!boxes.TryGetValue(box.Key,out var previous)||e.At>previous.At){
                    boxes[box.Key]=e;
                    storageRevisions[e.Actor.ContentId]=Revision;
                    if(box.Key is "bag:0" or "bag:1" or "bag:2" or "bag:3" or "bag:2001")DeliveryRevision++;
                    if(box.Key.StartsWith("fc:",StringComparison.Ordinal) || box.Key.StartsWith("retainer:",StringComparison.Ordinal) ||
                        box.Key is "bag:4000" or "bag:4001" or "bag:4100" or "bag:4101")GatherStorageRevision++;
                    if(box.Key.StartsWith("house:",StringComparison.Ordinal)){
                        housing[(e.Actor.ContentId,box.Key)]=e;
                        HousingRevision++;
                    }
                }
            }
            if(!kinds.TryGetValue(e.Kind,out var group))kinds[e.Kind]=group=[];
            group.Add(e);
            latest[(e.Kind,e.Actor.ContentId,e.Address?.HouseId??"",e.Storage?.Key??"")]=e;
            // Placard freshness uses the newest timestamp. Owned estate names and
            // sizes use Last() above, which intentionally preserves append order.
            if(e.Kind=="house.placard" && e.Address is {} sign)
            {
                var key=(e.Actor.ContentId,sign.HouseId);
                if(!placards.TryGetValue(key,out var seen) || e.At>seen)placards[key]=e.At;
            }
            if(e.Kind=="housing.lottery" && e.Lottery is {} bid && !string.IsNullOrEmpty(e.Actor.ContentId))
            {
                if(!bids.TryGetValue(e.Actor.ContentId,out var entries))bids[e.Actor.ContentId]=entries=[];
                var key=(bid.CycleStart,bid.District,bid.Ward,bid.Plot,bid.Entry);
                // Match GroupBy + MaxBy, including the first entry on ties.
                if(!entries.TryGetValue(key,out var previous) || e.At>previous.At)entries[key]=e;
            }
            if(e.Kind=="garden.empty"&&e.Address is {} address){var key=(address.HouseId,e.Patch,e.Bed);if(e.At>empty.GetValueOrDefault(key))empty[key]=e.At;}
        }
        tail=count>0?rows[count-1]:null;
    }
    public IReadOnlyList<SyncEvent> Kind(string kind)=>kinds.TryGetValue(kind,out var rows)?rows:Array.Empty<SyncEvent>();
    public SyncEvent? Last(string kind,string actor,string house="",string storage="")=>latest.GetValueOrDefault((kind,actor,house,storage));
    public DateTimeOffset EmptyAt(string house,int patch,int bed)=>empty.GetValueOrDefault((house,patch,bed),DateTimeOffset.MinValue);

    // The profile scan creates new job and shared-house arrays each time.
    // Reuse the previous arrays for record equality only after comparing every
    // element in order. Anything ambiguous still gets the original JSON check.
    internal static bool SameProfile(SyncEvent previous,SyncEvent current)
    {
        if(current.Kind is not ("character.updated" or "house.discovered" or "house.placard" or "company.observed" or "house.shared-estates")
            || previous.Kind!=current.Kind)return false;
        var character=current.Character;
        if(character!=null)
        {
            if(previous.Character is not {} old || old.Jobs==null || character.Jobs==null ||
                !ReferenceEquals(old.FcAccess,character.FcAccess) || !old.Jobs.AsSpan().SequenceEqual(character.Jobs))return false;
            character=character with{Jobs=old.Jobs};
        }
        var shared=current.SharedEstates;
        if(shared!=null)
        {
            if(previous.SharedEstates is not {} old || old.Houses==null || shared.Houses==null ||
                !old.Houses.AsSpan().SequenceEqual(shared.Houses))return false;
            shared=shared with{Houses=old.Houses};
        }
        return (current with{Id=previous.Id,At=previous.At,Character=character,SharedEstates=shared})==previous;
    }
}
