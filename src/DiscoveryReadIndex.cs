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
    private readonly Dictionary<(string House,int? Patch,int? Bed),DateTimeOffset> empty=[];
    public long Revision {get;private set;}
    public long IndexedRecords {get;private set;}
    public void Refresh(IReadOnlyList<SyncEvent> rows)
    {
        if(!ReferenceEquals(source,rows)||rows.Count<count||(count>0&&!ReferenceEquals(rows[count-1],tail)))
        {source=rows;count=0;tail=null;kinds.Clear();latest.Clear();empty.Clear();garden.Clear();supplies.Clear();DeliveryRevision++;storage.Clear();storageRevisions.Clear();storageEpoch=Revision+1;housing.Clear();HousingRevision++;GatherStorageRevision++;GardenRevision++;Revision++;}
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
            if(e.Kind=="garden.empty"&&e.Address is {} address){var key=(address.HouseId,e.Patch,e.Bed);if(e.At>empty.GetValueOrDefault(key))empty[key]=e.At;}
        }
        tail=count>0?rows[count-1]:null;
    }
    public IReadOnlyList<SyncEvent> Kind(string kind)=>kinds.TryGetValue(kind,out var rows)?rows:Array.Empty<SyncEvent>();
    public SyncEvent? Last(string kind,string actor,string house="",string storage="")=>latest.GetValueOrDefault((kind,actor,house,storage));
    public DateTimeOffset EmptyAt(string house,int patch,int bed)=>empty.GetValueOrDefault((house,patch,bed),DateTimeOffset.MinValue);
}
