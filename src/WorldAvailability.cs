using System.Net.Http;
using System.Text.Json;
using System.IO;

namespace EquinoxCompanion;

internal sealed record WorldAvailability(DateTimeOffset Updated, Dictionary<string,bool> Worlds)
{
    internal bool IsFresh(DateTimeOffset now)=>Updated<=now.AddMinutes(1)&&Updated>=now.AddMinutes(-3);

    // An assigned switch already passed a live World check before logout. Keep that
    // evidence only for this switch, until its original deadline. New status wins.
    internal static WorldAvailability? ForLogin(WorldAvailability? verified,WorldAvailability? latest,
        DateTimeOffset now,DateTimeOffset deadline)
    {
        if(now>=deadline)return null;
        if(latest?.IsFresh(now)==true && (verified==null || latest.Updated>=verified.Updated))return latest;
        return verified;
    }

    // Keep the fleet's last verified snapshot through refresh gaps. A newer
    // verified observation can still report a newly offline or reopened World.
    internal static WorldAvailability? ForTour(WorldAvailability? saved,WorldAvailability? latest,DateTimeOffset now)=>
        latest!=null && latest.IsFresh(now) && (saved==null || latest.Updated>saved.Updated) ? latest : saved;

    internal static async Task<WorldAvailability> Read(HttpClient client,CancellationToken token)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        using var stream=await client.GetStreamAsync("https://equinoxjournal.pages.dev/api/world-status",timeout.Token).ConfigureAwait(false);
        using var document=await JsonDocument.ParseAsync(stream,cancellationToken:timeout.Token).ConfigureAwait(false);
        return Parse(document.RootElement);
    }

    internal static WorldAvailability Parse(JsonElement root)
    {
        var worlds=new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
        if(!root.GetProperty("fresh").GetBoolean())throw new InvalidDataException("World status is delayed.");
        bool lobbyOnline=root.GetProperty("lobby").GetProperty("status").GetString()=="online";
        bool Online(JsonElement node)=>node.GetProperty("status").GetString()=="online";
        bool AvailableGroup(JsonElement node)=>node.GetProperty("status").GetString() is "online" or "partial";
        foreach(var region in root.GetProperty("regions").EnumerateArray())
            foreach(var dc in region.GetProperty("datacenters").EnumerateArray())
                foreach(var world in dc.GetProperty("worlds").EnumerateArray())
                    worlds[world.GetProperty("name").GetString()!]=lobbyOnline&&AvailableGroup(region)&&AvailableGroup(dc)&&Online(world);
        return new(root.GetProperty("updatedAt").GetDateTimeOffset(),worlds);
    }
}
