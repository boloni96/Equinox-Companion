using System.Net.Http;
using System.Text.Json;
namespace EquinoxCompanion;

internal sealed record MarketListing(string Region, uint WorldId, string World, bool Hq, long Price, int Quantity, string Retainer, long Reviewed)
{
    public long Total => Price * Quantity;
}
internal sealed record MarketResult(MarketListing[] Listings, string[] FailedRegions, DateTimeOffset FetchedAt)
{
    // Only populated for responses parsed with strict item and listing checks.
    internal uint PlainItem { get; init; }
    internal IEnumerable<MarketListing> RecentSingles(bool? hq,DateTimeOffset now)=>
        Listings.Where(x=>x.WorldId!=0 && (!hq.HasValue || x.Hq==hq.Value) && x.Quantity==1 &&
            x.Price is >0 and <=SellerPricing.MaxPrice && x.Reviewed>=now.AddHours(-1).ToUnixTimeSeconds() &&
            x.Reviewed<=now.ToUnixTimeSeconds());
}

internal sealed class MarketSearch : IDisposable
{
    internal static readonly string[] Regions = ["North-America", "Europe", "Japan", "Oceania"];
    private readonly HttpClient http;
    private readonly Dictionary<string, MarketResult> cache = new();
    internal MarketSearch(HttpMessageHandler? handler = null)
    {
        http = handler is null ? new HttpClient() : new HttpClient(handler);
        http.Timeout = TimeSpan.FromSeconds(20);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("EquinoxCompanion/0.5.1.131");
    }
    internal Task<MarketResult> Search(uint item, int region, int quality, CancellationToken token, bool force = false, uint world = 0, string worldName = "") =>
        SearchCore(item,region,quality,token,force,world,worldName,false);

    internal async Task<MarketResult> VentureListings(uint item,CancellationToken token)
    {
        // A mixed page can hide either quality behind the 100-listing cap.
        // Keep the older timestamp so the HQ lookup cannot refresh NQ evidence.
        var normal=await VentureNqListings(item,token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if(normal.FailedRegions.Length!=0)return normal;
        var high=await SearchCore(item,0,2,token,true,0,"",true,requireComplete:true).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return normal with{
            Listings=normal.Listings.Concat(high.Listings).OrderBy(x=>x.Price).ThenBy(x=>x.Total).ThenBy(x=>x.World).ToArray(),
            FailedRegions=high.FailedRegions};
    }

    internal Task<MarketResult> VentureNqListings(uint item,CancellationToken token) =>
        item==0 ? throw new ArgumentOutOfRangeException(nameof(item)) : SearchCore(item,0,1,token,true,0,"",true,requireComplete:true);

    internal Task<MarketResult> SellerListings(uint item,bool hq,CancellationToken token) =>
        item==0 ? throw new ArgumentOutOfRangeException(nameof(item)) : SearchCore(item,0,hq?2:1,token,true,0,"",true);

    // The caller supplies the home world's DC and its world table. Request all
    // current asks so an inexpensive DC page cannot hide a higher home offer.
    // These results never populate the ordinary regional or home-history caches.
    internal async Task<Dictionary<uint,MarketResult>> GearListings(string dc,IReadOnlyDictionary<uint,string> worlds,
        uint[] ids,bool hq,CancellationToken token,bool includeHqReference=false)
    {
        token.ThrowIfCancellationRequested();
        if(string.IsNullOrWhiteSpace(dc) || worlds.Count==0 || ids.Length is <1 or >20 || ids.Contains(0u))return [];
        var wanted=ids.Distinct().ToArray();
        bool? quality=includeHqReference && !hq ? null : hq;
        var path=$"{Uri.EscapeDataString(dc)}/{string.Join(",",wanted)}?entries=0"+
            (quality.HasValue ? quality.Value ? "&hq=true" : "&hq=false" : "");
        try
        {
            using var response=await http.GetAsync("https://universalis.app/api/v2/"+path,token).ConfigureAwait(false);
            if(!response.IsSuccessStatusCode)return [];
            using var data=JsonDocument.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
            var root=data.RootElement;
            if(!GearScope(root,dc))return [];
            bool multi=root.TryGetProperty("items",out var items);
            if(multi?items.ValueKind!=JsonValueKind.Object:wanted.Length!=1)return [];
            var unavailable=new HashSet<uint>();
            if(root.TryGetProperty("unresolvedItems",out var missing))
                foreach(var value in missing.EnumerateArray())unavailable.Add(value.GetUInt32());
            var now=DateTimeOffset.UtcNow;
            var results=new Dictionary<uint,MarketResult>();
            foreach(var id in wanted)
            {
                token.ThrowIfCancellationRequested();
                var entry=root;
                if(unavailable.Contains(id) ||
                   multi && !items.TryGetProperty(id.ToString(System.Globalization.CultureInfo.InvariantCulture),out entry))continue;
                try
                {
                    if(GearResult(entry,id,quality,dc,worlds,now) is {} valid)results.Add(id,valid);
                }
                catch(Exception e) when(e is InvalidOperationException or FormatException or KeyNotFoundException)
                {
                    // Isolate a malformed item. A partial list can hide the true minimum.
                }
            }
            return results;
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
        catch(Exception e) when(e is HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException or FormatException)
        {return [];}
    }

    private static bool GearScope(JsonElement entry,string dc)=>
        entry.ValueKind==JsonValueKind.Object &&
        (!entry.TryGetProperty("dcName",out var name) || string.Equals(name.GetString(),dc,StringComparison.OrdinalIgnoreCase)) &&
        (!entry.TryGetProperty("worldID",out var world) || world.ValueKind==JsonValueKind.Null) &&
        (!entry.TryGetProperty("regionName",out var region) || region.ValueKind==JsonValueKind.Null);

    private static MarketResult? GearResult(JsonElement entry,uint item,bool? quality,string dc,
        IReadOnlyDictionary<uint,string> worlds,DateTimeOffset now)
    {
        if(!GearScope(entry,dc) || entry.GetProperty("itemID").GetUInt32()!=item ||
           entry.TryGetProperty("hasData",out var data) && !data.GetBoolean())return null;
        var listings=entry.GetProperty("listings");
        if(listings.ValueKind!=JsonValueKind.Array ||
           entry.TryGetProperty("listingsCount",out var count) && count.GetInt32()!=listings.GetArrayLength())return null;
        var rows=new List<MarketListing>();
        foreach(var row in listings.EnumerateArray())
        {
            var world=row.GetProperty("worldID").GetUInt32();
            if(world==0 || !worlds.TryGetValue(world,out var name) || string.IsNullOrWhiteSpace(name) ||
               row.TryGetProperty("worldName",out var supplied) && !string.Equals(supplied.GetString(),name,StringComparison.OrdinalIgnoreCase) ||
               row.TryGetProperty("itemID",out var suppliedItem) && suppliedItem.GetUInt32()!=item)return null;
            var hq=row.GetProperty("hq").GetBoolean();
            if(quality.HasValue && hq!=quality.Value || row.GetProperty("onMannequin").GetBoolean() ||
               row.GetProperty("materia").GetArrayLength()!=0)continue;
            long price=row.GetProperty("pricePerUnit").GetInt64();
            int quantity=row.GetProperty("quantity").GetInt32();
            long reviewed=row.GetProperty("lastReviewTime").GetInt64();
            if(price is <=0 or >SellerPricing.MaxPrice || quantity<=0 || reviewed<=0)return null;
            var retainer=row.TryGetProperty("retainerName",out var seller)?seller.GetString()??"":"";
            rows.Add(new(dc,world,name,hq,price,quantity,retainer,reviewed));
        }
        var result=new MarketResult(rows.ToArray(),[],now){PlainItem=item};
        return result with{Listings=result.RecentSingles(quality,now).OrderBy(r=>r.Price).ThenBy(r=>r.WorldId).ToArray()};
    }

    private async Task<MarketResult> SearchCore(uint item,int region,int quality,CancellationToken token,
        bool force,uint world,string worldName,bool plain,bool requireComplete=false)
    {
        if(requireComplete)token.ThrowIfCancellationRequested();
        var key = $"{item}/{region}/{quality}/{world}";
        lock(cache)
            if(!force && cache.TryGetValue(key, out var saved) && DateTimeOffset.UtcNow - saved.FetchedAt < TimeSpan.FromSeconds(60)) return saved;
        var regions = world != 0 ? new[] { region > 0 ? Regions[region - 1] : "Selected world" } : region == 0 ? Regions : [Regions[region - 1]];
        var responses = await Task.WhenAll(regions.Select(async name =>
        {
            try
            {
                var qualityQuery = quality == 0 ? "" : quality == 1 ? "&hq=false" : "&hq=true";
                using var response = await http.GetAsync($"https://universalis.app/api/v2/{(world == 0 ? name : world.ToString(System.Globalization.CultureInfo.InvariantCulture))}/{item}?listings=100&entries=0{qualityQuery}", token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                if(requireComplete && response.StatusCode!=System.Net.HttpStatusCode.OK)throw new HttpRequestException("Incomplete market response");
                var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                return (Rows: Parse(body, name, world, worldName,plain?item:0,quality==2,requireComplete), Failed: (string?)null);
            }
            catch(OperationCanceledException) when(token.IsCancellationRequested) { throw; }
            catch(Exception ex) when(ex is HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException or FormatException or OverflowException or KeyNotFoundException)
            { return (Rows: Array.Empty<MarketListing>(), Failed: (string?)name); }
        })).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var result = new MarketResult(responses.SelectMany(r => r.Rows).OrderBy(r => r.Price).ThenBy(r => r.Total).ThenBy(r => r.World).ToArray(), responses.Where(r => r.Failed is not null).Select(r => r.Failed!).ToArray(), DateTimeOffset.UtcNow){PlainItem=plain?item:0};
        // Never cache an incomplete outage as a successful empty search.
        if(!plain && result.FailedRegions.Length == 0) lock(cache)
        {
            if(cache.Count >= 32) cache.Clear();
            cache[key] = result;
        }
        return result;
    }
    internal sealed record LootPrices(uint Item,long Median,int Sales,long? Asking,string World,DateTimeOffset Checked)
    {
        // Only populated for a single world. A regional sample cannot measure local demand.
        internal long? WeeklyUnits { get; init; }
        internal bool Capped { get; init; }
        // A verified reward can use HQ asks and sales independently.
        internal int HqSales { get; init; }
        internal string SaleMix=>HqSales==0?$"{Sales} NQ":HqSales==Sales?$"{Sales} HQ":$"{Sales-HqSales} NQ + {HqSales} HQ";
        internal LootPrices NqOnly()=>HqSales>0
            ?this with{Sales=Sales-HqSales,HqSales=0,Median=0,HqAsking=null}
            :HqAsking==null?this:this with{HqAsking=null};
        internal long? HqAsking { get; init; }
        internal bool CheaperHq=>HqAsking is >0 and <=SellerPricing.MaxPrice && (Asking==null || HqAsking<Asking);
        internal long? EffectiveAsk=>CheaperHq?HqAsking:Asking;
    }
    internal sealed record LootBatch(LootPrices[] Prices,string[] Missing,TimeSpan Delay);
    private sealed record LootSample(uint Item,List<long> Sales,long? Asking,string World,long? Units,bool Capped);

    private static long? HomeHqAsk(JsonElement row,uint item,DateTimeOffset now)
    {
        bool Number(string key,out long value)
        {
            value=0;
            return row.TryGetProperty(key,out var field) && field.ValueKind==JsonValueKind.Number && field.TryGetInt64(out value);
        }
        if(row.TryGetProperty("itemID",out _) && (!Number("itemID",out var id) || id!=item) ||
            !row.TryGetProperty("onMannequin",out var dummy) || dummy.ValueKind!=JsonValueKind.False ||
            !row.TryGetProperty("materia",out var melds) || melds.ValueKind!=JsonValueKind.Array || melds.GetArrayLength()!=0 ||
            !Number("quantity",out var quantity) || quantity!=1 ||
            !Number("lastReviewTime",out var reviewed) || reviewed<now.AddHours(-1).ToUnixTimeSeconds() || reviewed>now.ToUnixTimeSeconds() ||
            !Number("pricePerUnit",out var price) || price is <=0 or >SellerPricing.MaxPrice)return null;
        return price;
    }

    internal async Task<LootBatch> ReadLootPrices(string[] scopes,uint[] ids,CancellationToken token,int entries=20,
        bool verifyHomeWorld=false)
    {
        uint requestedWorld=0;
        bool singleWorld=scopes.Length==1 && uint.TryParse(scopes[0],out requestedWorld) && requestedWorld>0;
        if(verifyHomeWorld && !singleWorld)throw new ArgumentException("Expected a single home world.");
        bool MatchesWorld(JsonElement obj)=>!obj.TryGetProperty("worldID",out var w) ||
            w.TryGetUInt32(out uint value) && value==requestedWorld;
        if (entries is <1 or >100 || ids.Length is 0 or > 40 || scopes.Length is 0 or > 4) throw new ArgumentException("Invalid loot market request.");
        var now = DateTimeOffset.UtcNow;
        var samples = new List<LootSample>();
        var homePrices = new List<LootPrices>();
        var missing = new List<string>();
        var delay = TimeSpan.FromSeconds(2);
        foreach (var scope in scopes)
        {
            try
            {
                using var response = await http.GetAsync($"https://universalis.app/api/v2/{Uri.EscapeDataString(scope)}/{string.Join(",",ids)}?listings=10&entries={entries}",token).ConfigureAwait(false);
                if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                {
                    var retry = response.Headers.RetryAfter?.Delta ?? response.Headers.RetryAfter?.Date-now ?? TimeSpan.FromMinutes(1);
                    delay = TimeSpan.FromSeconds(Math.Clamp(retry.TotalSeconds,2,900));
                    missing.AddRange(scopes.Skip(Array.IndexOf(scopes,scope)));
                    break;
                }
                response.EnsureSuccessStatusCode();
                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
                var root = document.RootElement;
                bool incomplete = false;
                foreach (var id in ids)
                {
                    var entry = root;
                    if (root.TryGetProperty("items",out var items) && !items.TryGetProperty(id.ToString(),out entry)) { incomplete = true; continue; }
                    if (!entry.TryGetProperty("itemID",out var identity) || identity.GetUInt32()!=id ||
                        !entry.TryGetProperty("recentHistory",out var history) || history.ValueKind!=JsonValueKind.Array ||
                        !entry.TryGetProperty("listings",out var listings) || listings.ValueKind!=JsonValueKind.Array) { incomplete = true; continue; }
                    if(singleWorld && entry.TryGetProperty("worldID",out var returned) &&
                        (!returned.TryGetUInt32(out var returnedId) || returnedId.ToString()!=scope)){incomplete=true;continue;}
                    // A delivery quote must identify the requested world. Batched
                    // results may identify it once at the response root.
                    if(verifyHomeWorld && (!MatchesWorld(root) || !MatchesWorld(entry) ||
                        !root.TryGetProperty("worldID",out _) && !entry.TryGetProperty("worldID",out _) ||
                        history.EnumerateArray().Any(s=>!MatchesWorld(s)) ||
                        listings.EnumerateArray().Any(l=>!MatchesWorld(l)))){incomplete=true;continue;}
                    var sales = new List<long>();
                    List<SellerSale>? homeSales=verifyHomeWorld?new():null;
                    long? units=0;
                    int within=0;
                    foreach (var sale in history.EnumerateArray())
                    {
                        bool highQuality=false;
                        if(verifyHomeWorld)
                        {
                            if(!sale.TryGetProperty("hq",out var hq) || hq.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                                sale.TryGetProperty("itemID",out var saleItem) && (!saleItem.TryGetUInt32(out var saleId) || saleId!=id) ||
                                sale.TryGetProperty("quantity",out var amount) && (!amount.TryGetUInt32(out var quantity) || quantity==0) ||
                                sale.TryGetProperty("onMannequin",out var dummy) && dummy.ValueKind!=JsonValueKind.False)continue;
                            highQuality=hq.GetBoolean();
                        }
                        if(!sale.TryGetProperty("timestamp",out var ts) || !ts.TryGetInt64(out var at) ||
                            at<now.AddDays(-7).ToUnixTimeSeconds() || at>now.ToUnixTimeSeconds())continue;
                        within++;
                        if (sale.TryGetProperty("onMannequin",out var m) && m.ValueKind==JsonValueKind.True) continue;
                        if(!sale.TryGetProperty("pricePerUnit",out var px) || !px.TryGetInt64(out var price) || price<=0)continue;
                        if(homeSales!=null)
                            homeSales.Add(new(price,highQuality,1,DateTimeOffset.FromUnixTimeSeconds(at)));
                        else sales.Add(price);
                        if(sale.TryGetProperty("quantity",out var qty) && qty.TryGetInt32(out int count) && count>0)units+=count;
                        else units=null;
                    }
                    long? ask = null, hqAsk = null;
                    string world = "";
                    foreach (var row in listings.EnumerateArray())
                    {
                        if(verifyHomeWorld)
                        {
                            if(!row.TryGetProperty("hq",out var hq))continue;
                            if(hq.ValueKind==JsonValueKind.True && HomeHqAsk(row,id,now) is {} high && (hqAsk==null || high<hqAsk))
                                hqAsk=high;
                            if(hq.ValueKind!=JsonValueKind.False)continue;
                        }
                        if (row.TryGetProperty("onMannequin",out var m) && m.ValueKind==JsonValueKind.True) continue;
                        if (!row.TryGetProperty("pricePerUnit",out var px) || !px.TryGetInt64(out var price) || price<=0 || ask.HasValue && ask.Value<=price) continue;
                        ask = price;
                        world = row.TryGetProperty("worldName",out var w) ? w.GetString()??"" :
                            entry.TryGetProperty("worldName",out var ew) ? ew.GetString()??"" : scope;
                    }
                    if(homeSales!=null)
                    {
                        var selected=VentureMarket.DeliverySales(homeSales,now);
                        homePrices.Add(new(id,selected.Median,selected.Count,ask,world,now){
                            HqAsking=hqAsk,HqSales=selected.HqSales,WeeklyUnits=units,Capped=within>=entries});
                    }
                    else samples.Add(new(id,sales,ask,world,units,within>=entries));
                }
                if (incomplete) missing.Add(scope);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or FormatException or OverflowException or OperationCanceledException)
            { missing.Add(scope); }
        }
        if(verifyHomeWorld)return new(homePrices.DistinctBy(x=>x.Item).ToArray(),missing.Distinct().ToArray(),delay);
        var prices = samples.GroupBy(x=>x.Item).Select(group=>{
            var sales = group.SelectMany(x=>x.Sales).Order().ToArray();
            int n=sales.Length;
            var cheapest = group.Where(x=>x.Asking.HasValue).MinBy(x=>x.Asking);
            var median = n==0 ? 0 : sales[(n-1)/2]+(sales[n/2]-sales[(n-1)/2])/2;
            var first=group.First();
            return new LootPrices(group.Key,median,n,cheapest?.Asking,cheapest?.World??"",now){
                WeeklyUnits=singleWorld?first.Units:null,Capped=singleWorld && first.Capped};
        }).ToArray();
        return new(prices,missing.Distinct().ToArray(),delay);
    }

    internal static MarketListing[] Parse(string body, string region, uint fallbackWorld = 0, string fallbackName = "", uint plainItem = 0,bool plainHq=false,bool requireComplete=false)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if(plainItem!=0 && (!root.TryGetProperty("itemID",out var item) || item.GetUInt32()!=plainItem))
            throw new JsonException("Wrong market item");
        if(!root.TryGetProperty("listings", out var listings) || listings.ValueKind != JsonValueKind.Array)
            throw new JsonException("Missing market listings");
        // An unavailable or truncated search cannot establish the absence of NQ.
        if(requireComplete && (
            root.TryGetProperty("hasData",out var data) && !data.GetBoolean() ||
            root.TryGetProperty("listingsCount",out var count) && count.GetInt32()!=listings.GetArrayLength() ||
            root.TryGetProperty("regionName",out var name) && !string.Equals(name.GetString()?.Replace(' ','-'),region,StringComparison.OrdinalIgnoreCase) ||
            root.TryGetProperty("worldID",out var world) && world.ValueKind!=JsonValueKind.Null ||
            root.TryGetProperty("dcName",out var dc) && dc.ValueKind!=JsonValueKind.Null ||
            root.TryGetProperty("unresolvedItems",out var missing) && missing.GetArrayLength()!=0))
            throw new JsonException("Incomplete regional market listings");
        var rows = new List<MarketListing>();
        foreach(var listing in listings.EnumerateArray())
        {
            if(requireComplete && (
                listing.TryGetProperty("itemID",out var id) && id.GetUInt32()!=plainItem ||
                listing.GetProperty("onMannequin").ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                listing.GetProperty("materia").ValueKind!=JsonValueKind.Array))
                throw new JsonException("Unverified market listing");
            if(plainItem!=0 && (listing.GetProperty("hq").GetBoolean()!=plainHq ||
                !listing.TryGetProperty("onMannequin",out var dummy) || dummy.ValueKind!=JsonValueKind.False ||
                !listing.TryGetProperty("materia",out var melds) || melds.ValueKind!=JsonValueKind.Array ||
                melds.GetArrayLength()!=0))continue;
            var price = listing.GetProperty("pricePerUnit").GetInt64();
            var quantity = listing.GetProperty("quantity").GetInt32();
            var worldId = listing.TryGetProperty("worldID", out var worldValue) ? worldValue.GetUInt32() : fallbackWorld;
            if(requireComplete && (price is <=0 or >SellerPricing.MaxPrice || quantity<=0 || worldId==0 ||
                listing.GetProperty("lastReviewTime").GetInt64()<=0))throw new JsonException("Invalid market listing");
            if(price <= 0 || quantity <= 0 || worldId == 0 || price > long.MaxValue / quantity) continue;
            rows.Add(new(region, worldId, listing.TryGetProperty("worldName", out var worldLabel) ? worldLabel.GetString() ?? $"World {worldId}" : fallbackName.Length > 0 ? fallbackName : $"World {worldId}", listing.GetProperty("hq").GetBoolean(), price, quantity,
                listing.TryGetProperty("retainerName", out var retainer) ? retainer.GetString() ?? "" : "",
                listing.TryGetProperty("lastReviewTime", out var reviewed) && reviewed.TryGetInt64(out var timestamp) ? timestamp : 0));
        }
        return rows.ToArray();
    }
    internal static string Age(long timestamp, DateTimeOffset now)
    {
        if(timestamp <= 0 || timestamp > now.ToUnixTimeSeconds() + 300) return "Unknown";
        var seconds = Math.Max(0, now.ToUnixTimeSeconds() - timestamp);
        return seconds < 60 ? "Just now" : seconds < 3600 ? $"{seconds / 60}m ago" : seconds < 86400 ? $"{seconds / 3600}h ago" : $"{seconds / 86400}d ago";
    }
    public void Dispose() => http.Dispose();
}
