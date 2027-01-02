using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace EquinoxCompanion;

public sealed partial class CompanionSync
{
    private const string ReturnUpgrade="Shared returns need Journal 7.11.350 or later.";

    private async Task<VoyageReturnPage> ReadVoyageReturns(string key,VoyageReturnRequest batch,CancellationToken token)
    {
        using var request=new HttpRequestMessage(HttpMethod.Post,
            "https://equinoxjournal.pages.dev/api/companion/voyage-returns");
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);
        AddInstallationHeader(request);
        request.Content=JsonContent.Create(batch,options:Json);
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var body=await ReadProfileBody(response,1_000_000,token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<VoyageReturnPage>(body,Json)??throw new JsonException();
    }

    private static VoyageReturnCache ReadReturnCache(string path,string scope,DateTimeOffset now)
    {
        try
        {
            if(File.Exists(path))
            {
                using var file=File.OpenRead(path);
                if(file.Length<=64_000_000)
                {
                    var data=JsonSerializer.Deserialize<VoyageReturnCache>(file,Json);
                    if(VoyageReturnSharing.ValidCache(data,scope,now))return data!;
                }
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException) {}
        return new(scope,0,[]);
    }

    private static void SaveReturnCache(string path,VoyageReturnCache cache,CancellationToken token)
    {
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var file=File.Create(temp))JsonSerializer.Serialize(file,cache,Json);
            token.ThrowIfCancellationRequested();
            File.Move(temp,path,true);
        }
        finally
        {
            try{File.Delete(temp);}catch(Exception e) when(e is IOException or UnauthorizedAccessException) {}
        }
    }

    internal async Task<VoyageReturnResult> SyncVoyageReturns(string key,string directory,
        VoyageReturnCache? previous,VoyageHaul[] local,SharedRoster? roster,DateTimeOffset now,CancellationToken token)
    {
        string scope=PlanLibrary.Hash("voyage-returns/"+key);
        var path=Path.Combine(directory,"voyage-returns-"+scope+".json");
        var cache=previous?.Scope==scope ? previous : ReadReturnCache(path,scope,now);
        try
        {
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(cancel.Token,token);
            var result=await VoyageReturnSharing.Exchange(cache,local,VoyageReturnSharing.Companies(roster),now,
                batch=>ReadVoyageReturns(key,batch,stop.Token),stop.Token).ConfigureAwait(false);
            if(!ReferenceEquals(result.Cache,cache))
            {
                try{SaveReturnCache(path,result.Cache,stop.Token);}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException)
                {
                    return result with{Error="Returns received. Offline cache unavailable."};
                }
            }
            return result;
        }
        catch(HttpRequestException ex) when(ex.StatusCode is HttpStatusCode.NotFound or
            HttpStatusCode.MethodNotAllowed or HttpStatusCode.Forbidden)
        {
            return new(cache,false,ReturnUpgrade);
        }
        catch(HttpRequestException ex) when(ex.StatusCode==HttpStatusCode.Unauthorized)
        {
            return new(new(scope,0,[]),false,"Check your Journal pairing key.");
        }
        catch(JsonException){return new(cache,false,ReturnUpgrade);}
        catch(InvalidDataException){return new(cache,false,"Could not verify shared returns.");}
        catch(Exception ex) when(ex is HttpRequestException or OperationCanceledException or
            IOException or ProfileReadException or ObjectDisposedException)
        {
            return new(cache,false,ProfileFailure("Shared returns",ex));
        }
    }
}
