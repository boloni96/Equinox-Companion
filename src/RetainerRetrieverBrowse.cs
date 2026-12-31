using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private Dictionary<uint,int> retrievalBrowseBags=[];
    private Dictionary<ulong,HashSet<ulong[]>> retrievalRawInventory=[];
    private RetrieverStock[] retrievalStock=[];private bool retrievalStockComplete;private string retrievalStockNotice="Refresh at a summoning bell to identify this character's retainers.";
    private string retrievalBrowseSearch="";private bool retrievalBrowseGroups=true;
    private bool retrievalRefreshPending=true;
    private readonly Dictionary<ulong,Dictionary<ulong,string>> retrievalKnownRetainers=[];
    private static bool RetainerNameKnown(ulong id,string? name)=>!string.IsNullOrWhiteSpace(name)&&name!=id.ToString()&&name!="Retainer "+id;
    private static void RememberRetainerName(Dictionary<ulong,string> names,ulong id,string? name,bool authoritative=false)
    {
        if(RetainerNameKnown(id,name)&&(authoritative||!names.TryGetValue(id,out var current)||!RetainerNameKnown(id,current)))names[id]=name!;
        else names.TryAdd(id,"Retainer "+id);
    }
    private static string RetainerDestinationLabel(ulong id,string name)=>RetainerNameKnown(id,name)?name:"Name unavailable · …"+(id>9999?id.ToString()[^4..]:id.ToString());
    // Read-only refreshes spread optional IPC calls over UI updates. Publish
    // only a complete pass for the same owner. An action cancels the display
    // pass and always collects a fresh, synchronous snapshot on the game thread.
    private IEnumerator<int>? retrievalDisplayPass;
    private ulong retrievalDisplayOwner,retrievalStockOwner;
    private long retrievalDisplayTick,retrievalStockAt;
    private void CancelRetrievalDisplay()
    {
        retrievalDisplayPass?.Dispose();retrievalDisplayPass=null;
    }
    private void RefreshRetrievalStock()
    {
        CancelRetrievalDisplay();
        using var timing=TimeStage("Organizer: stock refresh");
        foreach(var _ in ReadRetrievalStock(false)){}
    }
    private void StepRetrievalDisplay()
    {
        using var timing=TimeStage("Organizer: stock refresh");
        var now=Environment.TickCount64;
        if(retrievalRefreshPending || retrievalDisplayPass==null || !Player.IsLoaded ||
            retrievalDisplayOwner!=Player.ContentId || now-retrievalDisplayTick>5000){
            CancelRetrievalDisplay();
            retrievalRefreshPending=false;
            if(!Player.IsLoaded)return;
            retrievalDisplayOwner=Player.ContentId;
            retrievalDisplayPass=ReadRetrievalStock(true).GetEnumerator();
        }
        retrievalDisplayTick=now;
        try{if(!retrievalDisplayPass.MoveNext())CancelRetrievalDisplay();}
        catch{CancelRetrievalDisplay();throw;}
    }
    private bool RecentRetrievalDisplay=>Player.IsLoaded && retrievalStockAt!=0 &&
        retrievalStockOwner==Player.ContentId && Environment.TickCount64-retrievalStockAt<=2000 &&
        retrievalDisplayPass==null && !retrievalRefreshPending;
    private IEnumerable<int> ReadRetrievalStock(bool incremental)
    {
        if(!Player.IsLoaded)yield break;
        var owner=Player.ContentId;var ownerText=owner.ToString();var live=ReadSellerRetainers();
        if(!retrievalKnownRetainers.TryGetValue(owner,out var names))retrievalKnownRetainers[owner]=names=[];
        foreach(var r in marketLedger.Retainers.Where(r=>r.CharacterId==owner))RememberRetainerName(names,r.Id,r.Name);
        foreach(var r in live)names[r.Id]=r.Name;
        var pages=new Dictionary<ulong,List<SyncEvent>>();
        foreach(var row in DiscoveryReads().StorageFor(ownerText).OrderByDescending(e=>e.At)){
            var page=row.Storage!;
            if(!page.Key.StartsWith("retainer:",StringComparison.Ordinal))continue;
            var parts=page.Key.Split(':');
            if(parts.Length!=3||!ulong.TryParse(parts[1],out var id)||!uint.TryParse(parts[2],out var type)||!RetainerRetrieval.IsRetainerStorage(type))continue;
            if(page.Key!=$"retainer:{id}:{type}")continue;
            if(!pages.TryGetValue(id,out var list))pages[id]=list=[];
            list.Add(row);
            var label=page.Name.Split(" · ")[0];
            RememberRetainerName(names,id,label.StartsWith("Retainer ")?label[9..]:label);
        }
        // An already complete dated snapshot wins over undated IPC. Avoid pulling
        // every slot a second time for retainers whose snapshot we will use.
        var records=config.OrganizerInventories.Where(x=>x.Character==owner).GroupBy(x=>x.Retainer)
            .Select(g=>g.MaxBy(r=>r.At)!)
            .Where(r=>(!pages.TryGetValue(r.Retainer,out var rows)||rows[0].At<=r.At)
                &&StorageVisit.RecordedMatches(r.Slots,r.Slots.Count(x=>x.Container is >=10000 and <=10006&&x.Item>0)))
            .ToDictionary(r=>r.Retainer);
        var allagan=false;var notice="";var rawById=new Dictionary<ulong,HashSet<ulong[]>>();
        ulong[] ids=[];
        try
        {
            allagan=Pi.InstalledPlugins.Any(x=>x.IsLoaded&&x.InternalName=="InventoryTools")&&Pi.GetIpcSubscriber<bool>("AllaganTools.IsInitialized").InvokeFunc()&&Pi.GetIpcSubscriber<ulong>("AllaganTools.CurrentCharacter").InvokeFunc()==owner;
            if(allagan)
            {
                using var timing=TimeStage("Organizer: Allagan inventory");
                var known=Pi.GetIpcSubscriber<bool,HashSet<ulong>>("AllaganTools.GetCharactersOwnedByActive").InvokeFunc(false);
                ids=known.Union(names.Keys).Where(id=>!records.ContainsKey(id)||!names.ContainsKey(id)).ToArray();
            }
        }
        catch{allagan=false;notice=" · Allagan unavailable; using saved data";}
        foreach(var id in ids)
        {
            if(incremental)yield return 0;
            using var timing=TimeStage("Organizer: Allagan inventory");
            try{
                var raw=Pi.GetIpcSubscriber<ulong,HashSet<ulong[]>>("AllaganTools.GetCharacterItems").InvokeFunc(id);
                if(raw.Any(x=>x.Length>3&&RetainerRetrieval.IsRetainerStorage(x[0]))){rawById[id]=raw;names.TryAdd(id,"Retainer "+id);}
            }
            catch{notice=" · some Allagan records unavailable; using saved data";}
        }
        if(incremental)yield return 0;
        var stocks=new List<RetrieverStock>();var complete=live.Length>0;
        foreach(var (id,name) in names)
        {
            var rows=pages.TryGetValue(id,out var list)?list.ToArray():Array.Empty<SyncEvent>();
            if(records.TryGetValue(id,out var record)){
                foreach(var g in record.Slots.Where(x=>x.Item>0&&x.Quantity>0).GroupBy(x=>(x.Item,x.Hq)))
                    stocks.Add(new(id,name,g.Key.Item,retrievalCatalog?.Names.GetValueOrDefault(g.Key.Item)??g.Key.Item.ToString(),g.Sum(x=>x.Quantity),record.At,g.Key.Hq));
                continue;
            }
            // Dated, complete Companion observations take precedence over undated IPC stock.
            if(rows.Length==8&&rows.All(e=>e.Storage!.Stacks!=null)){
                foreach(var g in rows.SelectMany(e=>e.Storage!.Stacks!.Select(s=>(s,e.At))).GroupBy(x=>(x.s.ItemId,x.s.Hq)))
                    stocks.Add(new(id,name,g.Key.ItemId,g.First().s.Name,g.Sum(x=>x.s.Quantity),g.Min(x=>x.At),g.Key.Hq));
                continue;
            }
            if(rawById.TryGetValue(id,out var raw))
            {
                var good=raw.Where(x=>x.Length>3&&RetainerRetrieval.IsRetainerStorage(x[0])&&x[2] is >0 and <=uint.MaxValue&&x[3] is >0 and <=RetainerRetrieval.MaxQuantity);
                foreach(var g in good.GroupBy(x=>(Item:(uint)x[2],Hq:x.Length>6&&(x[6]&1)!=0)))stocks.Add(new(id,name,g.Key.Item,retrievalCatalog?.Names.GetValueOrDefault(g.Key.Item)??g.Key.Item.ToString(),checked((int)g.Sum(x=>(long)x[3])),null,g.Key.Hq));
            }
            else
            {
                if(rows.Length!=8)complete=false;
                var saved=rows.SelectMany(e=>(e.Storage!.Stacks??[]).Select(s=>(s,e.At))).ToArray();
                foreach(var g in saved.GroupBy(x=>(x.s.ItemId,x.s.Hq)))stocks.Add(new(id,name,g.Key.ItemId,g.First().s.Name,g.Sum(x=>x.s.Quantity),g.Min(x=>x.At),g.Key.Hq));
                if(rows.Length==0)stocks.AddRange(retrievalStock.Where(s=>s.Retainer==id&&retrievalPreviewOwner==owner));
            }
        }
        var bags=RetrievalBagTotals();
        if(!Player.IsLoaded || Player.ContentId!=owner)yield break;
        retrievalRawInventory=rawById;
        if(owner!=retrievalStockOwner || complete!=retrievalStockComplete || !retrievalStock.SequenceEqual(stocks))
            retrievalStock=stocks.ToArray();
        retrievalStockOwner=owner;retrievalStockAt=Environment.TickCount64;
        retrievalBrowseBags=bags;retrievalStockComplete=complete;
        retrievalStockNotice=(allagan?"Allagan Tools + saved inventory":"Companion saved inventory")+" · "+names.Count+" known retainers · "+(complete?"recorded stock":"partial recorded stock")+notice;
        retrievalRefreshPending=false;retrievalPreviewDirty=true;
    }
}
