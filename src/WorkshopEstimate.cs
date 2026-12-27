namespace EquinoxCompanion;

// Sample remaining units rather than counting animation ticks. A pause is
// measured separately, so a long character switch is never a slow craft.
internal sealed class WorkshopEstimate
{
    internal readonly string Key,Kind;
    internal readonly ulong Owner;
    private DateTimeOffset last;
    private long progress;
    private long? previousBags;
    private int completedPauses;
    internal long Left {get;private set;}
    internal double Active {get;private set;}
    internal double Breaks {get;private set;}
    internal string Pause {get;private set;}="";
    internal int Samples {get;private set;}
    internal WorkshopEstimate(ulong owner,string kind,string key,long units,DateTimeOffset now)
    {
        Owner=owner;Kind=kind;Key=key;last=now;Left=units;
    }
    internal void Sample(DateTimeOffset now,long units,string pause="",long? bags=null)
    {
        if(now<last)return;
        double dt=(now-last).TotalSeconds;
        last=now;
        bool resuming=Pause.Length>0 && pause.Length==0;
        if(pause.Length>0 || resuming)Breaks+=dt;
        else Active+=dt;
        Pause=pause;
        if(Pause.Length>0)return;
        if(resuming)completedPauses++;
        long gained=Left-units;
        if(Kind=="GBR"){
            // Storage can change the remaining total without gathering a
            // single item. Reconcile it, but credit only active bag gains.
            if(resuming)gained=0;
            else if(bags is {} current && previousBags is {} prior)gained=Math.Min(gained,current-prior);
            previousBags=bags;
        }
        if(units>Left){
            // Material consumption or a changed queue invalidates the old rate.
            Active=Breaks=0;progress=0;Samples=completedPauses=0;
        }else if(gained>0){progress+=gained;Samples++;}
        Left=units;
    }
    internal string Warmup=>Samples<2?$"Pace {Samples}/2":$"Pace {Math.Min(20,(int)Active)}/20s";
    internal double? RemainingSeconds(bool includeBreaks)
    {
        if(Left==0)return 0;
        if(progress<=0 || Samples<2 || Active<20)return null;
        return (Active+(includeBreaks?Breaks:0))*Left/progress;
    }

    internal double? PerHour=>Active>=20 && Samples>=2?progress*3600d/Active:null;
    // Large gather lists can turn one early node into a days-long prediction.
    // Give the primary pace two active minutes, independent of interruptions.
    internal double? ActiveEta=>Kind=="GBR" && Left>0 && (Active<120 || Samples<3)?null:RemainingSeconds(false);
    internal string Learning=>Kind!="GBR"?Warmup:Samples<3?$"Pace {Samples}/3":$"Pace {Math.Min(120,(int)Active)}/120s";
    internal double? WithPausesEta=>Pause=="" && completedPauses>=2 && Active>=3600?RemainingSeconds(true):null;
    internal static string Duration(double seconds,bool compact=false)
    {
        if(double.IsNaN(seconds) || seconds<=0)return "0s";
        if(seconds>86400*365)return ">1 year";
        var t=TimeSpan.FromSeconds(Math.Ceiling(seconds));
        if(t.TotalMinutes<1)return $"{t.Seconds}s";
        string days=t.Days==0?"":compact?$"{t.Days}d ":$"{t.Days} {(t.Days==1?"day":"days")} ";
        string hours=t.TotalHours>=1?$"{t.Hours}h":"";
        string minutes=hours==""?$"{t.Minutes}m":
            t.Days>0 && t.Minutes==0 && t.Seconds==0?"":$" {t.Minutes:00}m";
        return days+hours+minutes+(t.Seconds==0?"":$" {t.Seconds:00}s");
    }
}

// GatherBuddy's list manager and quantity helper live in the optional plugin.
// Read the current instance each time so a plugin reload cannot retain old targets.
internal static class GatherEstimateReader
{
    private const System.Reflection.BindingFlags Members=System.Reflection.BindingFlags.Instance |
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;

    internal sealed record Target(object Item,uint Id,uint Goal,bool Count);
    internal static object? Member(object source,string name)
    {
        var type=source.GetType();
        return type.GetProperty(name,Members)?.GetValue(source) ?? type.GetField(name,Members)?.GetValue(source);
    }
    private static uint Number(object? value)=>value switch{
        uint n=>n,int n when n>=0=>(uint)n,ushort n=>n,long n when n is >=0 and <=uint.MaxValue=>(uint)n,_=>0
    };

    internal static Target[]? Targets(object manager,string property)
    {
        if(Member(manager,property) is not System.Collections.IEnumerable active)return null;
        var rows=new List<Target>();
        var use=manager.GetType().GetMethods(Members).FirstOrDefault(m=>m.Name=="UsesRetainerInventory" &&
            m.ReturnType==typeof(bool) && m.GetParameters().Length==1);
        foreach(var entry in active){
            if(entry==null)return null;
            object? item,quantity;
            if(entry is System.Runtime.CompilerServices.ITuple pair && pair.Length==2){
                item=pair[0];quantity=pair[1];
            }else{
                item=Member(entry,"Item")??Member(entry,"Key");
                quantity=Member(entry,"Quantity")??Member(entry,"Value");
            }
            if(item==null)return null;
            var id=Number(Member(item,"ItemId")??item.GetType().GetInterface("GatherBuddy.Interfaces.IGatherable")?.GetProperty("ItemId")?.GetValue(item));
            var goal=Number(quantity);
            if(id==0 || goal==0)return null;
            rows.Add(new(item,id,goal,use?.Invoke(manager,[item]) is not false));
        }
        return rows.ToArray();
    }

    // This is for the read-only timer. All game and IPC reads stay on the
    // framework thread, with a work limit even when the timer is coarse.
    internal sealed class CountBatch(Target[] targets)
    {
        internal readonly Target[] Rows=targets;
        private readonly long[] values=new long[targets.Length];
        private int next;
        internal bool Matches(Target[]? rows)
        {
            if(rows==null||rows.Length!=Rows.Length)return false;
            for(int i=0;i<rows.Length;i++)
                if(rows[i].Id!=Rows[i].Id||rows[i].Goal!=Rows[i].Goal||rows[i].Count!=Rows[i].Count)return false;
            return true;
        }
        internal bool Advance(Func<Target,long> read,double milliseconds=1.25)
        {
            long start=System.Diagnostics.Stopwatch.GetTimestamp();
            int end=Math.Min(next+12,Rows.Length);
            while(next<end){
                values[next]=read(Rows[next]);next++;
                if(System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds>=milliseconds)break;
            }
            return next==Rows.Length;
        }
        internal (string Key,long Left) Finish()
        {
            if(next!=Rows.Length)throw new InvalidOperationException("Gathering counts are incomplete.");
            int i=0;
            return Measure(Rows,_=>values[i++]);
        }
    }

    internal static (string Key,long Left) Measure(Target[] rows,Func<Target,long> count)
    {
        long left=0;
        foreach(var row in rows){
            long have=count(row);
            if(have<0)throw new InvalidOperationException("Inventory count unavailable");
            left+=Math.Max(0,(long)row.Goal-have);
        }
        return (string.Join(",",rows.OrderBy(r=>r.Id).ThenBy(r=>r.Goal).Select(r=>r.Id+"x"+r.Goal)),left);
    }

    // Never add two observations of the same retainer page. An empty new
    // page is evidence too. Ignore equipped items, sale stock and shared pages.
    internal static Dictionary<uint,long> SavedTotals(ulong owner,IEnumerable<RetainerInventoryRecord> inventories,
        IEnumerable<SyncEvent> events,DateTimeOffset now)
    {
        Dictionary<uint,long> totals=[];
        if(owner==0)return totals;
        bool Page(uint type)=>type is >=10000 and <=10006 or 12001;
        var pages=new Dictionary<(ulong Retainer,uint Container),SyncEvent>();
        string actor=owner.ToString();
        foreach(var e in events){
            if(e.Actor.ContentId!=actor || e.At>now || e.Storage is not {Stacks:not null} data ||
                !data.Key.StartsWith("retainer:",StringComparison.Ordinal))continue;
            var key=data.Key.Split(':');
            if(key.Length!=3 || !ulong.TryParse(key[1],out ulong retainer) || retainer==0 ||
                !uint.TryParse(key[2],out uint type) || !Page(type))continue;
            if(!pages.TryGetValue((retainer,type),out var old) || old.At<e.At)pages[(retainer,type)]=e;
        }
        void Add(uint item,int units)
        {
            if(item!=0 && units>0)totals[item]=totals.GetValueOrDefault(item)+units;
        }
        foreach(var group in inventories.Where(x=>x.Character==owner && x.Retainer!=0 && x.At<=now).GroupBy(x=>x.Retainer)){
            var record=group.MaxBy(x=>x.At)!;
            if(!StorageVisit.RecordedMatches(record.Slots,record.Slots.Count(x=>x.Container is >=10000 and <=10006 && x.Item>0)))continue;
            foreach(var slot in record.Slots){
                if(!Page(slot.Container))continue;
                var key=(record.Retainer,slot.Container);
                if(pages.TryGetValue(key,out var current)){
                    if(current.At>record.At)continue;
                    pages.Remove(key);
                }
                Add(slot.Item,slot.Quantity);
            }
        }
        foreach(var page in pages.Values)
            foreach(var row in page.Storage!.Stacks!)Add(row.ItemId,row.Quantity);
        return totals;
    }

    internal sealed record Stock(Dictionary<uint,long> Retainers,Dictionary<uint,long> Saddles,Dictionary<uint,long> Company);
    internal sealed record Coverage(long Bags,long Retainers,long Saddles,long Company,long Need);

    internal static Stock Storage(ulong owner,ulong fc,uint world,IEnumerable<RetainerInventoryRecord> inventories,
        IEnumerable<SyncEvent> personal,IEnumerable<SyncEvent> shared,DateTimeOffset now)
    {
        var result=new Stock(SavedTotals(owner,inventories,personal,now),[],[]);
        if(owner==0)return result;
        var pages=new Dictionary<string,SyncEvent>();
        void Observe(SyncEvent e){
            if(e.At>now || e.Storage is not {Stacks:not null} store)return;
            if(!pages.TryGetValue(store.Key,out var old) || e.At>old.At)pages[store.Key]=e;
        }
        string actor=owner.ToString();
        foreach(var e in personal)
            if(e.Actor.ContentId==actor && e.Storage?.Key is "bag:4000" or "bag:4001" or "bag:4100" or "bag:4101")
                Observe(e);
        if(fc!=0 && world!=0){
            var prefix="fc:"+fc+":";
            foreach(var e in shared)
                if(e.Actor.HomeWorldId==world && e.Storage is {} store && store.Key.StartsWith(prefix,StringComparison.Ordinal) &&
                    store.Key[prefix.Length..] is "20000" or "20001" or "20002" or "20003" or "20004" or "22001")
                    Observe(e);
        }
        foreach(var (key,e) in pages){
            var destination=key.StartsWith("fc:",StringComparison.Ordinal)?result.Company:result.Saddles;
            foreach(var row in e.Storage!.Stacks!)
                if(row.ItemId!=0 && row.Quantity>0)destination[row.ItemId]=destination.GetValueOrDefault(row.ItemId)+row.Quantity;
        }
        return result;
    }

    // Per-item deficits prevent overstock of one material from covering another.
    // Live counts already containing retainers replace the corresponding saved total.
    internal static Coverage Cover(Target[] targets,Stock stock,Dictionary<uint,long> bags,Dictionary<uint,long> liveRetainers)
    {
        long carried=0,retained=0,saddles=0,chest=0,need=0;
        foreach(var group in targets.GroupBy(r=>r.Id)){
            uint id=group.Key;
            long held=bags.GetValueOrDefault(id);
            long retainers=liveRetainers.GetValueOrDefault(id,stock.Retainers.GetValueOrDefault(id));
            long saddle=stock.Saddles.GetValueOrDefault(id),fc=stock.Company.GetValueOrDefault(id);
            carried+=held;retained+=retainers;saddles+=saddle;chest+=fc;
            need+=Math.Max(0,group.Sum(r=>(long)r.Goal)-held-retainers-saddle-fc);
        }
        return new(carried,retained,saddles,chest,need);
    }

    internal static Func<Target,long>? LiveCounter(Type? extensions)
    {
        var method=extensions?.GetMethods(System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.Static)
            .FirstOrDefault(m=>m.Name=="GetTotalCount" && m.ReturnType==typeof(int) &&
                m.GetParameters() is [_,var option] && option.ParameterType==typeof(bool));
        return method==null?null:row=>(int)method.Invoke(null,[row.Item,row.Count])!;
    }
}
