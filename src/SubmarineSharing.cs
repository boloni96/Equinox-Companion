using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record VoyageReply(Dictionary<string,string> Settings);
    private readonly HttpClient voyageClient = new() { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 2_000_000 };
    private Task<VoyageReply>? voyageExchange;
    private VoyageTargetSync.Batch voyageSent = null!;
    private string voyageRequestKey = "";
    private DateTimeOffset voyagePoll;
    private bool voyageAgain, voyageStartInRequest;
    private Action? voyageStart;
    private const string VoyageSyncSuccess = "Paired voyage settings synced.";
    private string voyageSharingStatus = "";
    private bool VoyagesPaired => config.SyncEnabled && config.PairingKey.Length == 64;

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

    private async Task<VoyageReply> ExchangeVoyages(string key, VoyageTargetSync.Change[] changes)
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
        void Error(string error)
        {
            voyageSharingStatus = "Voyage settings could not sync · " + error;
            if (voyageStart != null) fleetMessage = voyageSharingStatus + ". Press Start to retry.";
            if (voyageStart != null && fleetWatch?.Preparing == true)
                LogVoyage("", "Always ON sync failed · " + error, true);
            voyageStart = null;
            voyagePoll = now.AddMinutes(1);
        }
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
                Error(task.Exception?.GetBaseException().Message ?? "Request cancelled");
                return;
            }
            // Refresh a clean, open plan in place. Unsaved edits belong to
            // the person at the keyboard and are never overwritten by a poll.
            var name=planName;
            bool open=name.Length>0 && config.VoyagePlans.TryGetValue(name,out var prior) &&
                planPoints.SequenceEqual(prior) && SameDraftTargets(name);
            VoyageTargetSync.Result result;
            try{ result=VoyageTargetSync.Apply(config,voyageSent,task.Result.Settings); }
            catch(InvalidDataException e){ Error(e.Message);return; }
            if(result.Changed){
                if(open && config.VoyagePlans.TryGetValue(name,out var updated) &&
                    (!planPoints.SequenceEqual(updated) || !SameDraftTargets(name))){
                    planPoints=updated.ToList();
                    planMap=Sector(updated[0]).Map.RowId;
                    RestoreLootTargets(name);
                }
                rosterRevision++;
                voyageBudgetText.Clear();
                SaveConfiguration();
            }
            voyageSharingStatus = result.Conflict ? "Paired settings synced · a competing edit was kept from the Journal." : VoyageSyncSuccess;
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
        try{
            bool switching=config.VoyageSyncScope.Length>0 && config.VoyageSyncScope!=scope;
            if(VoyageTargetSync.Scope(config,scope)){
                if(switching){
                    planName=plannerVessel=plannerFc="";
                    planPoints.Clear();
                    lootTargets.Clear();
                }
                rosterRevision++;
                voyageBudgetText.Clear();
                SaveConfiguration();
            }
            voyageSent=VoyageTargetSync.Begin(config);
        }catch(InvalidDataException e){ Error(e.Message);return; }
        voyageAgain=voyageSent.More;
        voyageStartInRequest=voyageStart!=null;
        voyageRequestKey=config.PairingKey;
        voyageExchange=ExchangeVoyages(voyageRequestKey,voyageSent.Changes);
    }

    private bool SameDraftTargets(string name)
    {
        var saved=config.VoyagePlanLootTargets.GetValueOrDefault(TargetKey(name));
        return (saved?.Count??0)==lootTargets.Count &&
            lootTargets.All(p=>saved?.GetValueOrDefault(p.Key)==p.Value);
    }
}
