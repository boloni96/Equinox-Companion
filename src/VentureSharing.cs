using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private VentureBook ventureBook = new();
    private string ventureScope="", ventureSyncStatus="", ventureStatus="Open a Summoning Bell to record your retainers.";
    private readonly Dictionary<string,object> ventureReadCache=[];
    private Task<VoyageReply>? ventureExchange;
    private VentureSyncPolicy ventureSync=new();
    private DateTimeOffset venturePoll,ventureSaved;
    private readonly VentureObservation ventureObservation=new();
    private bool ventureDirty, ventureSynced;
    private long ventureRevision, ventureSyncRevision;
    private Task<Dictionary<string,VenturePlan>>? ventureImport;
    private string ventureImportMessage="";
    private T? VentureRead<T>(string id) where T:class
    {
        if(ventureReadCache.TryGetValue(id,out var cached))return (T)cached;
        if(!ventureBook.Local.TryGetValue(id,out var raw)||raw=="null")return null;
        var value=JsonSerializer.Deserialize<T>(raw);
        if(value!=null)ventureReadCache[id]=value;
        return value;
    }

    private void VentureSet<T>(string id,T? value) where T:class
    {
        var raw=JsonSerializer.Serialize(value);
        if(ventureBook.Local.GetValueOrDefault(id)==raw)return;
        ventureBook.Local[id]=raw;
        ventureReadCache.Remove(id);
        ventureRevision++;
        ventureDirty=true;
        if(ventureRun==null)venturePoll=default;
        else if(venturePoll>DateTimeOffset.UtcNow.AddSeconds(10))venturePoll=DateTimeOffset.UtcNow.AddSeconds(10);
    }
    private VentureRoster? VSnapshot(string cid)=>VS.BellResults.ContainsKey(cid)?null:VentureRead<VentureRoster>("c/"+cid);
    private VentureOrder VOrder(string id)=>VentureRead<VentureOrder>("o/"+id)??new();
    private VentureProgress? VProgress(string id)=>VentureRead<VentureProgress>("r/"+id);
    private VenturePlan? VPlan(string name)=>VentureRead<VenturePlan>("p/"+name);
    private IEnumerable<string> VentureNames()=>ventureBook.Local.Keys.Where(x=>x.StartsWith("p/")&&ventureBook.Local[x]!="null").Select(x=>x[2..]).OrderBy(x=>x);
    private void VentureNote(string character,string message,uint item=0,int quantity=0)
    {
        ventureStatus=message;
        ventureBook.History.Insert(0,new(DateTimeOffset.UtcNow.ToUnixTimeSeconds(),character,message,item,quantity));
        if(ventureBook.History.Count>400)ventureBook.History.RemoveRange(400,ventureBook.History.Count-400);
        ventureDirty=true;
    }
    private async Task<VoyageReply> ExchangeVentures(string token,byte[] body)
    {
        using var request=new HttpRequestMessage(HttpMethod.Post,"https://equinoxjournal.pages.dev/api/companion/venture-settings");
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
        request.Content=new ByteArrayContent(body);
        request.Content.Headers.ContentType=new MediaTypeHeaderValue("application/json"){CharSet="utf-8"};
        using var response=await voyageClient.SendAsync(request).ConfigureAwait(false);
        if(!response.IsSuccessStatusCode)
        {
            var reason=(int)response.StatusCode switch
            {
                400=>"Journal rejected venture settings. Check plans and orders.",
                401 or 403=>"Check your Journal pairing.",
                404=>"Update Journal to support Auto Ventures.",
                409=>"Review the saved plan linked to this retainer.",
                413=>"Venture update too large.",
                _=>"Journal unavailable. Try again shortly."
            };
            throw new HttpRequestException($"HTTP {(int)response.StatusCode} · {reason}",null,response.StatusCode);
        }
        var reply=await response.Content.ReadFromJsonAsync<VoyageReply>().ConfigureAwait(false);
        if(reply?.Settings==null)throw new InvalidDataException("Missing venture settings");
        foreach(var (key,raw) in reply.Settings)
        {
            bool valid=key.Length>=2 && (key[..2] switch
            {
                "c/"=>VentureSyncPolicy.ValidRoster(JsonSerializer.Deserialize<VentureRoster>(raw)),
                "p/"=>raw=="null"||VenturePolicy.Valid(JsonSerializer.Deserialize<VenturePlan>(raw)),
                "o/"=>JsonSerializer.Deserialize<VentureOrder>(raw) is {Plan:not null,Reset:not null} order && Enum.IsDefined(order.Mode),
                "r/"=>JsonSerializer.Deserialize<VentureProgress>(raw) is {Version:not null},
                _=>false
            });
            if(!valid)throw new InvalidDataException("Invalid venture settings");
        }
        return reply;
    }
    private void ScanVenturePlans()
    {
        var dir=Pi.ConfigFile.DirectoryName!;
        ventureImport=Task.Run(()=>
        {
            var file=new[]{Path.Combine(dir,"AutoRetainer","DefaultConfig.json"),Path.Combine(dir,"AutoRetainer.json")}.FirstOrDefault(File.Exists);
            if(file==null)return new Dictionary<string,VenturePlan>();
            if(new FileInfo(file).Length>32*1024*1024)throw new InvalidDataException("AutoRetainer settings exceed 32 MB.");
            return VenturePolicy.Import(File.ReadAllText(file));
        });
    }
    private void TickVentureSharing(DateTimeOffset now)
    {
        var key=VoyagesPaired?config.PairingKey:"";
        if(key!=ventureScope)
        {
            StopVentures(ventureScope.Length==0?"":"Pairing changed.",true);
            fcBalance=new();
            ventureScope=key;
            ventureBook=new();
            ventureReadCache.Clear();
            ventureSynced=false;
            ventureSync=new();
            ventureSyncStatus="";
            ventureRevision++;
            ventureExchange=null;
            venturePoll=default;ventureObservation.Reset();
            ventureImport=null;
            ventureRetry.Clear();ventureVerifyRetry.Clear();gearCooldown.Clear();supplyRetry.Clear();ventureCleanupRetry.Clear();ClearSupplyView();
            receiptRetry.Clear();priorReceipts.Clear();receiptPoll=default;
            rewardRead=null;rewardPoll=default;supplyEmpty.Clear();receiptReasons.Clear();
            rewardInventoryOwner=0;rewardInventoryNext=default;
            ClearVentureSelection();
            if(key.Length==0)return;
            var hash=MarketHistorySharing.Hash(key);
            if(!config.VentureBooks.TryGetValue(hash,out var book))config.VentureBooks[hash]=book=new();
            ventureBook=book;
            int repaired=VentureSyncPolicy.RepairRosters(book,now.ToUnixTimeSeconds());
            if(repaired>0)VentureNote("Journal",$"Recovered {repaired} cached roster(s). Bell visits refresh retainer details.");
            if(!VS.ReviewedSingleClassDefaults)
            {
                foreach(var (cid,owner) in VS.Owners)
                    if(VSnapshot(cid) is {} roster)
                        VentureSupplyPolicy.HoldRepeatedStarters(VS,cid,owner,roster.Rows);
                VS.ReviewedSingleClassDefaults=true;
                ventureDirty=true;
            }
            ScanVenturePlans();
        }
        if(key.Length==0)return;
        if(ventureSync.ExpireGcLists(ventureBook,now.ToUnixTimeSeconds()))
        {
            ventureReadCache.Clear();
            ventureDirty=true;
            ventureRevision++;
            venturePoll=default;
        }
        TickFcBalance(now);
        if(ventureImport is { IsCompleted:true } import)
        {
            ventureImport=null;
            var added=0;
            if(import.IsCompletedSuccessfully)
            {
                foreach(var (name,plan) in import.Result)
                {
                    var signature=MarketHistorySharing.Hash(name+JsonSerializer.Serialize(plan.Steps)+plan.End);
                    if(!ventureBook.Imports.Add(signature))continue;
                    ventureDirty=true;
                    if(ventureBook.Local.ContainsKey("p/"+name))continue;
                    VentureSet("p/"+name,plan);
                    added++;
                }
                ventureImportMessage=$"{added} AutoRetainer plans copied · existing plans kept.";
            }
            else ventureImportMessage="Could not read AutoRetainer plans. Try scanning again.";
        }
        if(ventureDirty && now>=ventureSaved)
        {
            ventureSaved=now.AddSeconds(2);
            ventureDirty=false;
            SaveConfiguration();
        }
        if(ventureExchange is {IsCompleted:false})return;
        if(ventureExchange is {} task)
        {
            ventureExchange=null;
            if(!task.IsCompletedSuccessfully || !ventureSync.CompleteReply(task.Result.Settings))
            {
                ventureSynced=false;
                var error=task.Exception?.GetBaseException();
                if(ventureSync.RetrySettingsOnly((error as HttpRequestException)?.StatusCode,now))
                {
                    ventureSyncStatus="Checking plans again without roster updates…";
                    venturePoll=default;
                    return;
                }
                ventureSyncStatus="Venture sync failed · "+(error?.Message??(task.IsCanceled?
                    "Journal request cancelled or timed out.":"Journal did not confirm every edit."));
                venturePoll=now.AddMinutes(1);
                if(ventureRequest!=null){ventureRequest=null;ventureStatus="Start skipped. Press Start to retry.";}
                return;
            }
            var (changed,conflict)=ventureSync.Merge(ventureBook,task.Result.Settings,now.ToUnixTimeSeconds());
            if(changed)
            {
                ventureReadCache.Clear();
                ventureDirty=true;
                ventureRevision++;
            }
            ventureSynced=!ventureSync.Pending(ventureBook,now);
            ventureSyncStatus=conflict?"Journal kept a newer edit. Review your settings.":
                !ventureSynced?"Syncing venture settings…":
                ventureSync.RostersWaiting(ventureBook,now)?"Plans synced · roster update will retry":"Paired ventures synced";
            if(conflict && ventureRequest!=null){ventureRequest=null;ventureStatus="Settings changed. Review them before starting.";}
            if(ventureSynced && (ventureRequest==null || ventureSyncRevision>=ventureRequest.Revision))
            {
                venturePoll=now.AddMinutes(1);
                if(ventureRequest is {} request){ventureRequest=null;BeginVentureRoute(request,now);}
                return;
            }
            venturePoll=default;
        }
        if(now<venturePoll){
            if(ventureRequest is {TimersUntil:not null} pending && ventureSynced && ventureSyncRevision>=pending.Revision && now>=ventureTimerRecheck){
                ventureRequest=null;
                BeginVentureRoute(pending,now);
            }
            return;
        }
        ventureSyncRevision=ventureRevision;
        ventureExchange=ExchangeVentures(key,ventureSync.Prepare(ventureBook,now));
    }
}
