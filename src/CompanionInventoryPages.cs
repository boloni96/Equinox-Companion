using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
namespace EquinoxCompanion;
public sealed partial class CompanionSync
{
    public async Task<InventoryReadResult> ReadInventory(string key,SharedRoster roster)
    {
        try{
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(90));
            return await ReadInventoryPages(key,roster.ItemStoragePaging>=2,deadline.Token);
        }
        catch(Exception ex)when(ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or ProfileReadException or IOException){
            return new(null,ProfileFailure("Shared inventory",ex)+"; keeping saved inventory.");
        }
    }
    private sealed record InventoryPage(string Snapshot,int Total,SharedItemLocation[] Locations,int? Next);
    private const int WidePageSize=500;
    private async Task<InventoryPage?> ReadInventoryPage(string key,bool wide,int offset,string? snapshot,int total,CancellationToken token)
    {
        var url="https://equinoxjournal.pages.dev/api/companion/roster?inventoryPage="+offset;
        if(wide)url+="&wide=1";
        if(snapshot!=null)url+="&snapshot="+Uri.EscapeDataString(snapshot);
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);AddInstallationHeader(request);
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        if(response.StatusCode==HttpStatusCode.Conflict)return null;
        if(!response.IsSuccessStatusCode)throw new HttpRequestException("Shared inventory page unavailable",null,response.StatusCode);
        var page=JsonSerializer.Deserialize<InventoryPage>(await ReadProfileBody(response,wide?3800000:1200000,token).ConfigureAwait(false),Json);
        if(page==null||string.IsNullOrWhiteSpace(page.Snapshot)||page.Snapshot.Length>100||page.Total is <0 or >50000||
            page.Locations==null||page.Locations.Length>(wide?WidePageSize:80)||
            snapshot!=null&&(snapshot!=page.Snapshot||total!=page.Total))throw new JsonException("Invalid shared inventory page");
        var end=offset+page.Locations.Length;
        if(page.Next is {} next ? next!=end||next<=offset||next>=page.Total : end!=page.Total)
            throw new JsonException("Invalid inventory continuation");
        var seen=new HashSet<(string,string)>(page.Locations.Length);
        foreach(var row in page.Locations){
            if(row==null||string.IsNullOrEmpty(row.OwnerId)||string.IsNullOrEmpty(row.Key)||row.Items==null||
                row.Items.Length>10000||row.Stacks?.Length>10000||!seen.Add((row.OwnerId,row.Key)))
                throw new JsonException("Invalid shared inventory location");
        }
        return page;
    }

    private async Task<InventoryReadResult> ReadInventoryPages(string key,bool wide,CancellationToken token)
    {
        var conflicts=new List<string>();
        // Valid observations from different attempts may update individual locations.
        // Only a complete, contiguous chain under one snapshot may remove any location.
        var observed=new Dictionary<(string Owner,string Key),SharedItemLocation>();
        var retryOffset=0;
        for(var attempt=0;attempt<3;attempt++){
            var locations=new List<SharedItemLocation>();
            var seen=new HashSet<(string,string)>();
            var buffered=new Dictionary<int,InventoryPage>();
            string? snapshot=null;var offset=0;var total=-1;var restart=false;
            var prefetch=wide;
            for(var pageNumber=0;pageNumber<1000;pageNumber++){
                if(!buffered.ContainsKey(offset)){
                    // Get the snapshot from page zero. Then overlap at most three wide reads.
                    // On busy accounts, include the page that conflicted early in the retry
                    // so a changing prefix cannot permanently starve the later characters.
                    var offsets=new List<int>{offset};
                    if(prefetch&&snapshot!=null){
                        if(retryOffset>offset&&retryOffset<total&&retryOffset%WidePageSize==0&&!buffered.ContainsKey(retryOffset))
                            offsets.Add(retryOffset);
                        for(var n=offset+WidePageSize;n<total&&offsets.Count<3;n+=WidePageSize)
                            if(!buffered.ContainsKey(n)&&!offsets.Contains(n))offsets.Add(n);
                    }
                    var pages=await Task.WhenAll(offsets.Select(n=>ReadInventoryPage(key,wide,n,snapshot,total,token))).ConfigureAwait(false);
                    for(var i=0;i<pages.Length;i++){
                        if(pages[i] is not {} result){
                            if(!restart){
                                retryOffset=offsets[i];
                                conflicts.Add($"attempt {attempt+1}: offset {retryOffset}, {locations.Count}/{(total<0?"unknown":total.ToString())} locations received");
                            }
                            restart=true;
                            continue;
                        }
                        buffered.Add(offsets[i],result);
                        foreach(var row in result.Locations){
                            var identity=(row.OwnerId,row.Key);
                            if(!observed.TryGetValue(identity,out var previous)||row.At>previous.At)observed[identity]=row;
                        }
                    }
                    if(restart)break;
                }
                var page=buffered[offset];
                buffered.Remove(offset);
                snapshot=page.Snapshot;total=page.Total;
                foreach(var row in page.Locations){
                    if(!seen.Add((row.OwnerId,row.Key)))throw new JsonException("Duplicate shared inventory location");
                    locations.Add(row);
                }
                if(page.Next==null){
                    if(locations.Count!=total)throw new JsonException("Incomplete shared inventory");
                    return new(locations.ToArray(),null,Snapshot:snapshot);
                }
                // A server may cut a page short at its byte limit. Follow the actual
                // continuation and discard any guesses that no longer align with it.
                if(page.Locations.Length!=WidePageSize){prefetch=false;buffered.Clear();}
                offset=page.Next.Value;
            }
            if(!restart)break;
        }
        if(observed.Count>0)return new(observed.Values.ToArray(),null,false,
            $"Shared inventory: refreshed {observed.Count} storage locations; inventory changed during download. Unread locations kept; full refresh will retry.");
        throw new ProfileReadException("inventory snapshot changed during all three download attempts ("+string.Join("; ",conflicts)+")");
    }
}

public sealed record InventoryReadResult(SharedItemLocation[]? Locations,string? Error,bool Complete=true,string? Notice=null,string? Snapshot=null)
{
    public SharedRoster ApplyTo(SharedRoster current)
    {
        if(Locations is not {} items)return current;
        var merged=new Dictionary<(string,string),SharedItemLocation>(current.ItemLocations?.Length??0);
        foreach(var saved in current.ItemLocations??[]){
            var key=(saved.OwnerId,saved.Key);
            if(!merged.TryGetValue(key,out var old)||saved.At>old.At)merged[key]=saved;
        }
        if(Complete){
            // Membership is authoritative, but a newer observation of the same
            // location can have arrived while the request was in flight.
            SharedItemLocation[]? retained=null;
            for(var i=0;i<items.Length;i++){
                var item=items[i];
                if(merged.TryGetValue((item.OwnerId,item.Key),out var old)&&old.At>item.At)
                    (retained??=items.ToArray())[i]=old;
            }
            return current with{ItemLocations=retained??items,ItemLocationsTruncated=false};
        }
        foreach(var item in items){
            var key=(item.OwnerId,item.Key);
            if(!merged.TryGetValue(key,out var previous)||item.At>previous.At)merged[key]=item;
        }
        return current with{ItemLocations=merged.Values.ToArray(),ItemLocationsTruncated=true};
    }
}
