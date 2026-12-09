using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private sealed record HouseRouteReply(HouseTrail[] Changes,HouseTrail? Ack);
    private Task<HouseRouteReply>? routeReadTask;
    private HouseRouteBook? routeRequestBook,routeActiveBook;
    private string routePairing="",routeSyncStatus="";
    private HouseTrail? routeSending;
    private DateTimeOffset nextRouteSync;
    private HouseRouteBook? ActiveRoutes()
    {
        if(config.PairingKey.Length!=64)return null;
        if(routePairing!=config.PairingKey){
            routePairing=config.PairingKey;
            var id=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(routePairing)));
            if(!config.HouseRouteBooks.TryGetValue(id,out routeActiveBook))config.HouseRouteBooks[id]=routeActiveBook=new();
            nextRouteSync=default;routeSyncStatus="";
        }
        return routeActiveBook;
    }
    private async Task<HouseRouteReply> ExchangeHouseRoutes(string token,long after,HouseTrail? send)
    {
        using var request=new HttpRequestMessage(HttpMethod.Post,"https://equinoxjournal.pages.dev/api/companion/house-routes");
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
        request.Content=JsonContent.Create(new {after,edit=send==null?null:new {send.Key,previous=send.Revision,send.Points}});
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var response=await voyageClient.SendAsync(request,timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<HouseRouteReply>(cancellationToken:timeout.Token).ConfigureAwait(false)
            ??throw new InvalidDataException("No house route reply");
    }
    private void SyncHouseRoutes(DateTimeOffset now)
    {
        var book=ActiveRoutes();
        if(routeReadTask is {IsCompleted:false})return;
        if(routeReadTask is {} task){
            routeReadTask=null;
            if(routeRequestBook!=book || book==null){_=task.Exception;return;}
            try{
                var reply=task.GetAwaiter().GetResult();
                if(reply.Changes==null)throw new InvalidDataException("Update the Journal Pages package.");
                book.Apply(reply.Changes,routeSending,reply.Ack);
                if(reply.Changes.Length>0 || routeSending!=null)SaveConfiguration();
                routeSyncStatus="Paired · checked "+now.LocalDateTime.ToString("T");
                nextRouteSync=now.AddSeconds(reply.Changes.Length>=6 || book.Queue.Count>0?1:30);
            }catch(Exception ex){
                nextRouteSync=now.AddSeconds(30);
                routeSyncStatus="Cloud unavailable · retrying in 30s · "+ex.GetBaseException().Message;
            }
        }
        if(book==null || !VoyagesPaired || now<nextRouteSync)return;
        routeRequestBook=book;
        routeSending=book.Queue.Values.FirstOrDefault();
        routeReadTask=ExchangeHouseRoutes(config.PairingKey,book.Cursor,routeSending);
    }
    private void SaveHouseTrail(HouseRouteBook book,string key,HouseStep[] points)
    {
        book.Edit(key,points);nextRouteSync=default;SaveConfiguration();
    }
}
