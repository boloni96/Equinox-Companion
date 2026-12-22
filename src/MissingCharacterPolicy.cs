using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace EquinoxCompanion;

internal sealed record MissingCharacter(string PersonId, string Person, string AccountId, string Account,
    string CharacterId, string ContentId, string Name, string World)
{
    public bool Linked => ulong.TryParse(ContentId, out var id) && id > 0 && id.ToString(System.Globalization.CultureInfo.InvariantCulture) == ContentId;
}

internal sealed class MissingCharacterPolicy
{
    private string sample = "";
    private DateTimeOffset since, last;
    private int samples;

    // Require a fresh, unchanged sequence. A freeze between two frames isn't evidence.
    internal bool Ready(string fingerprint, DateTimeOffset now, bool empty)
    {
        if (sample != fingerprint || now < last || now - last > TimeSpan.FromSeconds(1))
        {
            sample = fingerprint;
            since = now;
            samples = 0;
        }
        last = now;
        return fingerprint.Length > 0 && ++samples >= 3 &&
            now - since >= TimeSpan.FromMilliseconds(empty ? 2500 : 1000);
    }

    // Visitors have visible rows but do not consume a home slot. Keep all rows
    // for account identification and the content ID checks below.
    internal static int HomeSlots(string world, LoginProbeEntry[] rows) =>
        rows.Count(r => string.Equals(r.World, world, StringComparison.OrdinalIgnoreCase));

    internal static bool Complete(IEnumerable<string> labels, string world, LoginProbeEntry[] rows)
    {
        if (string.IsNullOrWhiteSpace(world) || rows.Any(r => string.IsNullOrWhiteSpace(r.Name) ||
            string.IsNullOrWhiteSpace(r.World) || !ulong.TryParse(r.ContentId, out var id) || id == 0)
            || rows.Select(r => r.ContentId).Distinct().Count() != rows.Length) return false;
        var named = false;
        var count = -1;
        foreach (var label in labels)
        {
            if (label.Trim().Equals(world, StringComparison.OrdinalIgnoreCase)) named = true;
            var parts = label.Split('/');
            if (parts.Length != 2 || !int.TryParse(parts[0], out var used) || !int.TryParse(parts[1], out var capacity)) continue;
            if (count >= 0 || capacity is < 1 or > 16 || used < 0 || used > capacity) return false;
            count = used;
        }
        return named && count == HomeSlots(world, rows);
    }

    internal static MissingCharacter[] Find(SharedRoster roster, string personId, string accountId, string world,
        LoginProbeEntry[] rows, HashSet<string> onDataCenter)
    {
        if (string.IsNullOrWhiteSpace(personId) || string.IsNullOrWhiteSpace(accountId) || string.IsNullOrWhiteSpace(world)) return [];
        var owners = roster.People.Where(p => p.Id == personId).ToArray();
        if (owners.Length != 1) return [];
        var person = owners[0];
        var all = roster.People.SelectMany(p => p.Characters).ToArray();
        var result = new List<MissingCharacter>();
        foreach (var c in person.Characters)
        {
            if (c.AccountId != accountId || c.World != world || string.IsNullOrWhiteSpace(c.Name) ||
                string.IsNullOrWhiteSpace(c.Id) || onDataCenter.Contains(c.ContentId)) continue;
            // Locked rows, travellers, renames and possible name reuse all veto a removal.
            if (rows.Any(r => r.ContentId == c.ContentId || (r.World == world &&
                string.Equals(r.Name.Trim(), c.Name.Trim(), StringComparison.OrdinalIgnoreCase)))) continue;
            if (all.Count(other => other.Id == c.Id) != 1 ||
                (!string.IsNullOrEmpty(c.ContentId) && all.Count(other => other.ContentId == c.ContentId) != 1)) continue;
            var target = new MissingCharacter(personId, person.Name, accountId, c.Account, c.Id, c.ContentId, c.Name, c.World);
            if (target.Linked) result.Add(target);
        }
        return result.ToArray();
    }
}

public sealed partial class CompanionSync
{
    internal sealed record RemovalResult(bool Removed, string Message);
    private sealed record RemovalReceipt(bool Removed, string CharacterId, string ContentId, long Revision);

    internal async Task<RemovalResult> RemoveConfirmedCharacter(string key, MissingCharacter target)
    {
        if (!target.Linked || key.Length != 64) return new(false, "Check the Journal link before removing this character.");
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://equinoxjournal.pages.dev/api/companion/characters/remove");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            AddInstallationHeader(request);
            request.Content = JsonContent.Create(new {
                id = Guid.NewGuid().ToString("N"), confirmed = true, target.PersonId, target.AccountId,
                target.CharacterId, target.ContentId, target.Name, target.World
            }, options: Json);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return new(false, response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => "Pair this client with Journal again.",
                HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.MethodNotAllowed =>
                    "Journal removal is unavailable. Check that Journal 7.11.326 or newer is deployed.",
                HttpStatusCode.Conflict => "Journal could not confirm this exact character. Refresh the roster and check the entry in Journal.",
                _ => "Journal did not confirm removal. Check the roster before retrying."
            });
            await response.Content.LoadIntoBufferAsync(16384).ConfigureAwait(false);
            var receipt = await response.Content.ReadFromJsonAsync<RemovalReceipt>(Json, cancel.Token).ConfigureAwait(false);
            if (receipt is { Removed: true, Revision: > 0 } && receipt.CharacterId == target.CharacterId && receipt.ContentId == target.ContentId)
                return new(true, $"Removed {target.Name} @ {target.World} from Journal. Refreshing the roster.");
        }
        catch (Exception) { /* A lost response cannot be treated as a confirmed removal. */ }
        return new(false, "Removal unconfirmed. Check the Journal roster before retrying.");
    }
}
