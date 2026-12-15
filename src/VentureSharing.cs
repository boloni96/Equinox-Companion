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
    private Dictionary<string,string> ventureSent=[];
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
    private async Task<VoyageReply> ExchangeVentures(string token,VoyageChange[] edits)
    {
        using var request=new HttpRequestMessage(HttpMethod.Post,"https://equinoxjournal.pages.dev/api/companion/venture-settings");
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
        request.Content=JsonContent.Create(edits);
        using var response=await voyageClient.SendAsync(request).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var reply=await response.Content.ReadFromJsonAsync<VoyageReply>().ConfigureAwait(false);
        if(reply?.Settings==null)throw new InvalidDataException("Missing venture settings");
        foreach(var (key,raw) in reply.Settings)
        {
            bool valid=key[..2] switch
            {
                "c/"=>JsonSerializer.Deserialize<VentureRoster>(raw) is {Rows.Length:<=10} roster && roster.Rows.All(x=>x is {Id.Length:>0,Name.Length:>0,Return:>=0 and <=253402300799}),
                "p/"=>raw=="null"||VenturePolicy.Valid(JsonSerializer.Deserialize<VenturePlan>(raw)),
                "o/"=>JsonSerializer.Deserialize<VentureOrder>(raw) is {Plan:not null,Reset:not null} order && Enum.IsDefined(order.Mode),
                "r/"=>JsonSerializer.Deserialize<VentureProgress>(raw) is {Version:not null},
                _=>false
            };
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
            ventureScope=key;
            ventureBook=new();
            ventureReadCache.Clear();
            ventureSynced=false;
            ventureRevision++;
            ventureExchange=null;
            venturePoll=default;ventureObservation.Reset();
            ventureImport=null;
            ventureRetry.Clear();ventureVerifyRetry.Clear();gearCooldown.Clear();supplyRetry.Clear();ClearSupplyView();
            receiptRetry.Clear();priorReceipts.Clear();receiptPoll=default;
            rewardRead=null;rewardPoll=default;supplyEmpty.Clear();receiptReasons.Clear();
            rewardInventoryOwner=0;rewardInventoryNext=default;
            ClearVentureSelection();
            if(key.Length==0)return;
            var hash=MarketHistorySharing.Hash(key);
            if(!config.VentureBooks.TryGetValue(hash,out var book))config.VentureBooks[hash]=book=new();
            ventureBook=book;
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
            if(!task.IsCompletedSuccessfully)
            {
                ventureSyncStatus="Sync unavailable · "+(task.Exception?.GetBaseException().Message??"cancelled");
                venturePoll=now.AddMinutes(1);
                ventureSynced=false;
                if(ventureRequest!=null){ventureRequest=null;ventureStatus="Start skipped. Check the Journal connection and version.";}
                return;
            }
            var conflict=false;
            foreach(var (id,value) in task.Result.Settings)
            {
                var sent=ventureSent.GetValueOrDefault(id);
                if(ventureBook.Local.GetValueOrDefault(id)!=sent || sent==value)continue;
                if(sent!=ventureBook.Baseline.GetValueOrDefault(id))conflict=true;
                ventureBook.Local[id]=value;
                ventureReadCache.Remove(id);
                ventureDirty=true;
                ventureRevision++;
            }
            if(ventureBook.Baseline.Count!=task.Result.Settings.Count || task.Result.Settings.Any(x=>ventureBook.Baseline.GetValueOrDefault(x.Key)!=x.Value))ventureDirty=true;
            ventureBook.Baseline=task.Result.Settings;
            ventureSyncStatus=conflict?"Journal kept a newer edit. Review your settings.":"Paired ventures synced";
            ventureSynced=true;
            if(conflict && ventureRequest!=null){ventureRequest=null;ventureStatus="Settings changed. Review them before starting.";}
            if(!ventureBook.Local.Any(x=>ventureBook.Baseline.GetValueOrDefault(x.Key)!=x.Value) &&
                (ventureRequest==null || ventureSyncRevision>=ventureRequest.Revision))
            {
                venturePoll=now.AddMinutes(1);
                if(ventureRequest is {} request){ventureRequest=null;BeginVentureRoute(request,now);}
                return;
            }
            venturePoll=default;
        }
        if(now<venturePoll)return;
        var edits=ventureBook.Local.OrderBy(x=>x.Key.StartsWith("p/")&&x.Value!="null"?0:1).Where(x=>ventureBook.Baseline.GetValueOrDefault(x.Key)!=x.Value)
            .Select(x=>new VoyageChange(x.Key,ventureBook.Baseline.GetValueOrDefault(x.Key),x.Value)).Take(80).ToList();
        // Only acknowledge edits actually sent. Later batches and simultaneous local edits remain pending.
        while(edits.Count>1 && JsonSerializer.SerializeToUtf8Bytes(edits).Length>110000)edits.RemoveRange(edits.Count/2,edits.Count-edits.Count/2);
        ventureSent=new(ventureBook.Baseline);
        foreach(var edit in edits)ventureSent[edit.Id]=edit.Value;
        ventureSyncRevision=ventureRevision;
        ventureExchange=ExchangeVentures(key,edits.ToArray());
    }
}
