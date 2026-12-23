using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record VoyageChange(string Id, string? Previous, string Value);
    private sealed record VoyageReply(Dictionary<string,string> Settings);
    private readonly HttpClient voyageClient = new() { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 2_000_000 };
    private Task<VoyageReply>? voyageExchange;
    private Dictionary<string,string> voyageSent = [];
    private string voyageRequestKey = "";
    private DateTimeOffset voyagePoll;
    private bool voyageAgain, voyageStartInRequest;
    private Action? voyageStart;
    private const string VoyageSyncSuccess = "Paired voyage settings synced.";
    private string voyageSharingStatus = "";
    private bool VoyagesPaired => config.SyncEnabled && config.PairingKey.Length == 64;

    private Dictionary<string,string> VoyageSettings()
    {
        var settings = new Dictionary<string,string>();
        foreach (var (name, points) in config.VoyagePlans) settings["plan/" + name] = string.Join(",", points);
        foreach (var (vessel, mode) in config.VoyageOrders) settings["order/" + vessel] = mode;
        return settings;
    }

    private void VoyageEdited()
    {
        rosterRevision++;
        voyageAgain = true;
        voyagePoll = default;
        if (VoyagesPaired) voyageSharingStatus = "Saving paired voyage settings…";
        voyageBudgetText.Clear();
        SaveConfiguration();
    }

    private void WithPairedVoyages(Action start)
    {
        if (!VoyagesPaired) { start(); return; }
        if (voyageStart != null) return;
        var starter = Player.ContentId;
        var pairing = config.PairingKey;
        voyageStart = () =>
        {
            if (starter == Player.ContentId && pairing == config.PairingKey) start();
            else fleetMessage = "The starting character or pairing changed. Press Start again.";
        };
        voyageStartInRequest = false;
        voyagePoll = default;
        fleetMessage = "Checking paired voyage settings before starting…";
    }

    private async Task<VoyageReply> ExchangeVoyages(string key, VoyageChange[] changes)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://equinoxjournal.pages.dev/api/companion/voyage-settings");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Content = JsonContent.Create(changes);
        using var response = await voyageClient.SendAsync(request).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<VoyageReply>().ConfigureAwait(false);
        return result?.Settings != null ? result : throw new InvalidDataException("Missing paired voyage settings");
    }

    private void TickVoyageSharing(DateTimeOffset now)
    {
        if (voyageExchange is { IsCompleted: false }) return;
        if (voyageExchange != null)
        {
            var task = voyageExchange;
            voyageExchange = null;
            if (!VoyagesPaired || config.PairingKey != voyageRequestKey)
            {
                _ = task.Exception;
                voyageStart = null;
                voyagePoll = default;
                return;
            }
            if (!task.IsCompletedSuccessfully)
            {
                var error = task.Exception?.GetBaseException().Message ?? "Request cancelled";
                voyageSharingStatus = "Voyage settings could not sync · " + error;
                if (voyageStart != null) fleetMessage = voyageSharingStatus + ". Press Start to retry.";
                if (voyageStart != null && fleetWatch?.Preparing == true)
                    LogVoyage("", "Always ON sync failed · " + error, true);
                voyageStart = null;
                voyagePoll = now.AddMinutes(1);
                return;
            }
            var local = VoyageSettings();
            var remote = task.Result.Settings;
            bool changed = false, conflict = false;
            foreach (var (id, value) in remote)
            {
                var sent = voyageSent.GetValueOrDefault(id);
                var current = local.GetValueOrDefault(id);
                if (current != sent || current == value) continue;
                if (sent != null && config.VoyageSyncBase.GetValueOrDefault(id) != sent) conflict = true;
                if (id.StartsWith("order/")) config.VoyageOrders[id[6..]] = value;
                else if (id.StartsWith("plan/")) config.VoyagePlans[id[5..]] = value.Split(',').Select(uint.Parse).ToArray();
                changed = true;
            }
            if (changed || remote.Count != config.VoyageSyncBase.Count || remote.Any(x => config.VoyageSyncBase.GetValueOrDefault(x.Key) != x.Value))
            {
                rosterRevision++;
                config.VoyageSyncBase = remote;
                voyageBudgetText.Clear();
                SaveConfiguration();
            }
            voyageSharingStatus = conflict ? "Paired settings synced · a competing edit was kept from the Journal." : VoyageSyncSuccess;
            var ready = !voyageAgain && voyageStartInRequest;
            if (ready && voyageStart != null)
            {
                var start = voyageStart;
                voyageStart = null;
                start();
            }
            voyagePoll = voyageAgain || voyageStart != null ? default : now.AddMinutes(1);
        }
        if (!VoyagesPaired || now < voyagePoll) return;
        var scope = MarketHistorySharing.Hash(config.PairingKey);
        if (config.VoyageSyncScope != scope)
        {
            if (config.VoyageSyncScope.Length > 0)
            {
                config.VoyageScopeCopies[config.VoyageSyncScope] = VoyageSettings();
                config.VoyagePlans.Clear();
                config.VoyageOrders.Clear();
                if (config.VoyageScopeCopies.TryGetValue(scope, out var saved))
                    foreach (var (id, value) in saved)
                    {
                        if (id.StartsWith("order/")) config.VoyageOrders[id[6..]] = value;
                        else if (id.StartsWith("plan/")) config.VoyagePlans[id[5..]] = value.Split(',').Select(uint.Parse).ToArray();
                    }
                voyageBudgetText.Clear();
            }
            config.VoyageSyncBase = [];
            config.VoyageSyncScope = scope;
            SaveConfiguration();
        }
        voyageSent = VoyageSettings();
        var changes = voyageSent.Where(x => config.VoyageSyncBase.GetValueOrDefault(x.Key) != x.Value)
            .Select(x => new VoyageChange(x.Key, config.VoyageSyncBase.GetValueOrDefault(x.Key), x.Value)).Take(201).ToArray();
        voyageAgain = changes.Length > 200;
        voyageStartInRequest = voyageStart != null;
        voyageRequestKey = config.PairingKey;
        voyageExchange = ExchangeVoyages(voyageRequestKey, changes.Take(200).ToArray());
    }
}
