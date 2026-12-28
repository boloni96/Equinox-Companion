using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace EquinoxCompanion;

// Journal accepts only numeric stops for plan/ and compact preset values for
// order/. Like @refit, @loot lives outside the numeric FC namespace. Each
// route has its own record, so a late edit cannot target a different voyage.
internal static class VoyageTargetSync
{
    private const string Prefix="order/@loot/";
    private const string Format="Preset · Loot1 ";
    private sealed record CatalogRow(uint Sector,uint[] Items);
    private static readonly Lazy<Dictionary<uint,uint[]>> Catalog=new(()=>{
        using var data=typeof(VoyageTargetSync).Assembly.GetManifestResourceStream("Equinox.submarine-loot.json")!;
        return JsonSerializer.Deserialize<CatalogRow[]>(data)!.ToDictionary(r=>r.Sector,r=>r.Items.Order().ToArray());
    });

    internal sealed record Change(string Id,string? Previous,string Value);
    internal sealed record Batch(string Scope,Dictionary<string,string> Sent,Change[] Changes,HashSet<string> Deferred)
    {
        internal bool More=>Deferred.Count>0;
    }
    internal readonly record struct Result(bool Changed,bool Conflict);

    private static string Key(Configuration c,string name)=>c.VoyageSyncScope+"/"+name;
    private static string Meta(string name,uint[] points)=>Prefix+string.Join(",",points.Order())+"/"+name;

    private static uint[] Route(string value)
    {
        var fields=value.Split(',');
        if(fields.Length is <1 or >5)throw new InvalidDataException("Check the shared voyage length.");
        var ids=new uint[fields.Length];
        for(int i=0;i<ids.Length;i++)
            if(!uint.TryParse(fields[i],NumberStyles.None,CultureInfo.InvariantCulture,out ids[i]) ||
                ids[i] is 0 or >255 || Array.IndexOf(ids,ids[i])!=i)
                throw new InvalidDataException("Check the shared voyage sectors.");
        return ids;
    }

    // The current catalogue has at most 16 items per sector. One mask per
    // sorted stop keeps even five full selections inside the preset limit.
    // Bind the compact encoding to the actual item IDs across data updates.
    private static string Tag(Dictionary<uint,uint> targets)
    {
        string pairs=string.Join(",",targets.OrderBy(t=>t.Key).Select(t=>$"{t.Key}:{t.Value}"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(pairs)).AsSpan(0,8));
    }
    private static InvalidDataException Invalid()=>new("Cannot match paired loot targets. Update both clients and check the saved plan.");

    private static string Encode(uint[] points,Dictionary<uint,uint> targets)
    {
        if(targets.Count==0)return "Off";
        var masks=new List<uint>();
        int found=0;
        foreach(uint sector in points.Order()){
            uint mask=0;
            foreach(var (item,stop) in targets){
                if(stop!=sector)continue;
                int index=Array.IndexOf(Catalog.Value.GetValueOrDefault(sector)??[],item);
                if(index is <0 or >=32)throw Invalid();
                mask|=1u<<index;
                found++;
            }
            masks.Add(mask);
        }
        if(found!=targets.Count)throw Invalid();
        return Format+Tag(targets)+" "+string.Join(",",masks);
    }

    private static Dictionary<uint,uint> Decode(uint[] points,string value)
    {
        var targets=new Dictionary<uint,uint>();
        if(value=="Off")return targets;
        if(!value.StartsWith(Format,StringComparison.Ordinal))throw Invalid();
        var fields=value[Format.Length..].Split(' ');
        if(fields.Length!=2)throw Invalid();
        var masks=fields[1].Split(',');
        if(masks.Length!=points.Length)throw Invalid();
        int i=0;
        foreach(uint sector in points.Order()){
            if(!uint.TryParse(masks[i++],NumberStyles.None,CultureInfo.InvariantCulture,out uint mask))throw Invalid();
            var items=Catalog.Value.GetValueOrDefault(sector)??[];
            for(int bit=0;mask!=0;bit++,mask>>=1)
                if((mask&1)!=0 && (bit>=items.Length || !targets.TryAdd(items[bit],sector)))throw Invalid();
        }
        if(targets.Count==0 || Tag(targets)!=fields[0])throw Invalid();
        return targets;
    }

    // Older clients harmlessly cached @loot as an unknown order. A client
    // upgrading with such a row must pull its value before attempting a clear.
    internal static bool Scope(Configuration c,string scope)
    {
        bool switched=c.VoyageSyncScope!=scope;
        if(switched){
            if(c.VoyageSyncScope.Length==0){
                foreach(var name in c.VoyagePlans.Keys)
                    if(c.VoyagePlanLootTargets.Remove("/"+name,out var initial))
                        c.VoyagePlanLootTargets.TryAdd(scope+"/"+name,initial);
            }else{
                c.VoyageScopeCopies[c.VoyageSyncScope]=Settings(c,false);
                c.VoyagePlans.Clear();
                c.VoyageOrders.Clear();
                if(c.VoyageScopeCopies.TryGetValue(scope,out var copy))
                    foreach(var (id,value) in copy){
                        if(id.StartsWith("plan/",StringComparison.Ordinal))c.VoyagePlans[id[5..]]=Route(value);
                        else if(id.StartsWith("order/",StringComparison.Ordinal))c.VoyageOrders[id[6..]]=value;
                    }
            }
            c.VoyageSyncBase=[];
            c.VoyageSyncScope=scope;
        }
        foreach(var key in c.VoyageOrders.Keys.Where(k=>k.StartsWith("@loot/",StringComparison.Ordinal)).ToArray()){
            c.VoyageOrders.Remove(key);
            c.VoyageSyncBase.Remove("order/"+key);
            switched=true;
        }
        // A pre-sync client could change sectors without updating the local
        // target map. Keep the choices still on the route during migration.
        foreach(var (name,points) in c.VoyagePlans){
            if(!c.VoyagePlanLootTargets.TryGetValue(Key(c,name),out var targets))continue;
            foreach(var pair in targets.Where(p=>!points.Contains(p.Value)).ToArray()){
                targets.Remove(pair.Key);
                switched=true;
            }
        }
        return switched;
    }

    private static Dictionary<string,string> Settings(Configuration c,bool includeLoot=true)
    {
        var result=new Dictionary<string,string>();
        foreach(var (name,points) in c.VoyagePlans){
            result["plan/"+name]=string.Join(",",points);
            if(!includeLoot || !c.VoyagePlanLootTargets.TryGetValue(Key(c,name),out var targets))continue;
            string meta=Meta(name,points);
            // Never let a fresh client's empty map win the first insert.
            if(targets.Count!=0 || c.VoyageSyncBase.ContainsKey(meta))result[meta]=Encode(points,targets);
        }
        foreach(var (vessel,mode) in c.VoyageOrders)
            if(!vessel.StartsWith("@loot/",StringComparison.Ordinal))result["order/"+vessel]=mode;
        return result;
    }

    internal static Batch Begin(Configuration c)
    {
        var sent=Settings(c);
        var deferred=new HashSet<string>();
        var edits=new List<Change>();
        int bytes=2;
        void Group(string id,string? meta=null){
            var next=new List<Change>(2);
            void Add(string key){
                if(sent.TryGetValue(key,out var value) && c.VoyageSyncBase.GetValueOrDefault(key)!=value)
                    next.Add(new(key,c.VoyageSyncBase.GetValueOrDefault(key),value));
            }
            Add(id);
            if(meta!=null)Add(meta);
            if(next.Count==0)return;
            int cost=next.Sum(e=>1+JsonSerializer.SerializeToUtf8Bytes(e,JsonSerializerOptions.Web).Length);
            if(deferred.Count!=0 || edits.Count+next.Count>200 || bytes+cost>131072){
                deferred.Add(id);
                if(meta!=null)deferred.Add(meta);
                return;
            }
            bytes+=cost;
            edits.AddRange(next);
        }
        foreach(var (name,points) in c.VoyagePlans)Group("plan/"+name,Meta(name,points));
        foreach(var key in c.VoyageOrders.Keys)
            if(!key.StartsWith("@loot/",StringComparison.Ordinal))Group("order/"+key);
        return new(c.VoyageSyncScope,sent,edits.ToArray(),deferred);
    }

    internal static Result Apply(Configuration c,Batch sent,Dictionary<string,string> remote)
    {
        if(sent.Scope!=c.VoyageSyncScope)return default;
        var local=Settings(c);
        var next=new Dictionary<string,string>(remote);
        // Unsent rows keep their old optimistic comparison base until posted.
        foreach(var id in sent.Deferred){
            if(c.VoyageSyncBase.TryGetValue(id,out var old))next[id]=old;
            else next.Remove(id);
        }
        bool Edited(string id)=>sent.Sent.GetValueOrDefault(id)!=local.GetValueOrDefault(id);
        bool conflict=sent.Changes.Any(change=>remote.GetValueOrDefault(change.Id)!=change.Value);
        var plans=new List<(string Name,uint[] Points,Dictionary<uint,uint> Targets)>();
        var orders=new Dictionary<string,string>();
        foreach(var (id,value) in remote){
            if(sent.Deferred.Contains(id) || Edited(id) || id.StartsWith(Prefix,StringComparison.Ordinal))continue;
            if(id.StartsWith("plan/",StringComparison.Ordinal)){
                var name=id[5..];
                if(c.VoyagePlans.TryGetValue(name,out var before) && Edited(Meta(name,before)))continue;
                var points=Route(value);
                var meta=Meta(name,points);
                if(local.GetValueOrDefault(id)==value && local.GetValueOrDefault(meta)==remote.GetValueOrDefault(meta))continue;
                var targets=remote.TryGetValue(meta,out var payload)?Decode(points,payload):new Dictionary<uint,uint>();
                plans.Add((name,points,targets));
            }else if(id.StartsWith("order/",StringComparison.Ordinal) && local.GetValueOrDefault(id)!=value)
                orders[id[6..]]=value;
        }
        // Validate the entire response before changing any route or assignment.
        foreach(var (name,points,targets) in plans){
            c.VoyagePlans[name]=points;
            c.VoyagePlanLootTargets[Key(c,name)]=targets;
        }
        foreach(var (key,mode) in orders)c.VoyageOrders[key]=mode;
        bool changed=plans.Count!=0 || orders.Count!=0 || next.Count!=c.VoyageSyncBase.Count ||
            next.Any(p=>c.VoyageSyncBase.GetValueOrDefault(p.Key)!=p.Value);
        c.VoyageSyncBase=next;
        return new(changed,conflict);
    }
}
