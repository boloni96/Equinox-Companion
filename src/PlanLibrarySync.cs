using System.Text;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record LibraryFlight(LibraryRequest Request, Task<LibraryResult> Task);
    private sealed record LibraryInput(string Kind, string Id, string Name, string Author,
        RetrievalPreset? Plan, WorkshopQueueSave? Queue);
    private sealed record LibraryBuild(LibrarySource[] Sources, HashSet<string> Retained, string Error);
    private sealed record SharedView(string Summary, string[] Lines, Action Copy);
    private PlanPublisher? planPublisher;
    private readonly string libraryViewer = Guid.NewGuid().ToString("N");
    private string libraryScope = "", libraryOwner = "", libraryLabel = "";
    private string libraryStatus = "", libraryError = "", libraryMessage = "";
    private DateTimeOffset libraryPoll, libraryRetry, libraryCheck, libraryReceived, libraryVisibleUntil;
    private long libraryRevision = -1;
    private int libraryConflicts;
    private bool libraryCheckServer;
    private LibraryFlight? libraryFlight;
    private Task<LibraryBuild>? libraryBuild;
    private LibraryBuild? libraryLocal;
    private LibraryEntry[] libraryIndex = [];
    private LibraryRead? libraryRequested, librarySelection;
    private SharedView? libraryView;
    private bool LibraryVisible(DateTimeOffset now) => libraryVisibleUntil > now;

    private void ResetPlanLibrary(string scope)
    {
        ResetLinkedPlans(libraryScope != scope);
        libraryScope = scope;
        libraryShopping = null;
        libraryItems = [];
        libraryFilteredFrom = null;
        libraryRows = [];
        libraryIndex = [];
        libraryFlight = null;
        libraryBuild = null;
        libraryLocal = null;
        libraryReceived = libraryPoll = libraryRetry = libraryCheck = default;
        libraryRequested = librarySelection = null;
        libraryView = null;
        libraryRevision = -1;
        libraryConflicts = 0;
        libraryOwner = libraryError = libraryStatus = libraryMessage = "";
        libraryCheckServer = true;
        planPublisher = scope == "" ? null : (config.PlanPublishers ??= []).GetValueOrDefault(scope);
        if (planPublisher != null) planPublisher.Confirmed ??= [];
        libraryLabel = planPublisher?.Label ?? "";
    }

    // Copy only immutable entries and plain values on the framework thread.
    // Large lists are serialized and fingerprinted in the background.
    private LibraryInput[] CaptureLibraryInputs(string label)
    {
        List<LibraryInput> inputs = [];
        HashSet<string> queueIds = [];
        bool dirty = false;
        for (int i = 0; i < config.RetrievalPresets.Count; i++)
        {
            var plan = config.RetrievalPresets[i];
            if (string.IsNullOrEmpty(plan.PlanId))
            {
                config.RetrievalPresets[i] = plan = plan with { PlanId = Guid.NewGuid().ToString("N") };
                dirty = true;
            }
            var snapshot = plan with
            {
                Items = [.. plan.Items],
                RecipeChoices = plan.RecipeChoices == null ? null : new(plan.RecipeChoices),
                SendCategories = plan.SendCategories?.ToArray(),
                Entrust = plan.Entrust is { } rules ? new(new(rules.Keep),new(rules.CategoryKeep),[..rules.Protected]) : null
            };
            inputs.Add(new("plan", PlanLibrary.Hash(plan.PlanId)[..32], plan.Name, label, snapshot, null));
        }
        foreach (var queue in config.WorkshopQueues.Concat(config.SavedWorkshopQueues))
        {
            if (queue.Items.Length == 0) continue;
            if (!PlanLibrary.Hex(queue.LibraryId,32) || !queueIds.Add(queue.LibraryId))
            {
                queue.LibraryId = Guid.NewGuid().ToString("N");
                queueIds.Add(queue.LibraryId);
                dirty = true;
            }
            var crafter = config.SharedRoster?.People.SelectMany(p => p.Characters)
                .FirstOrDefault(c => c.ContentId == queue.Character.ToString());
            string author = crafter == null ? label : $"{label} · {crafter.Name} @ {crafter.World}";
            var snapshot = new WorkshopQueueSave
            {
                Name = queue.Name, Items = [..queue.Items], Completed = queue.Completed,
                UpgradeBatches = [.. queue.UpgradeBatches]
            };
            inputs.Add(new("queue", queue.LibraryId, queue.Name, author, null, snapshot));
        }
        if (dirty) SaveConfiguration();
        return inputs.ToArray();
    }

    private static LibraryBuild BuildLibrary(LibraryInput[] inputs)
    {
        List<LibrarySource> rows = [];
        HashSet<string> retained = [];
        string problem = "";
        foreach (var input in inputs)
        {
            try
            {
                if (!retained.Add(input.Kind + "/" + input.Id) ||
                    !PlanLibrary.Label(input.Name,input.Kind == "queue" ? 60 : 100) ||
                    !PlanLibrary.Label(input.Author,100)) throw new ArgumentException();
                var payload = input.Plan != null ? EncodeSharedPlan(input.Plan) : EncodeSharedQueue(input.Queue!);
                if (Encoding.UTF8.GetByteCount(payload) > 1_500_000) throw new ArgumentException();
                rows.Add(new(input.Kind,input.Id,input.Name,input.Author,payload,PlanLibrary.Hash(payload)));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or
                OverflowException or System.Text.Json.JsonException or IndexOutOfRangeException)
            {
                problem = $"Could not share {input.Name}. Check the name, size and saved rows.";
            }
        }
        return new([..rows],retained,problem);
    }

    private void ReceiveLibrary(LibraryRequest request, LibraryReply reply, DateTimeOffset now)
    {
        libraryIndex = reply.Entries;
        libraryOwner = reply.Owner;
        libraryReceived = now;
        libraryPoll = now.AddSeconds(WatchingLinkedPlans(now) ? 8 : 15);
        libraryError = "";
        libraryCheckServer = false;
        if (request.Change is { } change && planPublisher is { } publisher)
        {
            var slot = change.Kind + "/" + change.Id;
            if (change.Payload == null) publisher.Confirmed.Remove(slot);
            else publisher.Confirmed[slot] = reply.Entries.Single(e => e.Owner == reply.Owner && e.Slot == slot).Hash;
            SaveConfiguration();
        }
        ReceiveLinkedPlans(request, reply);
        if (librarySelection is not { } selected) return;
        if (!libraryIndex.Any(e => PlanLibrary.Matches(selected,e)))
        {
            librarySelection = libraryRequested = null;
            libraryView = null;
            libraryMessage = "That list has changed or was removed. Choose the latest version.";
        }
        else if (request.Read == selected && reply.Payload != null && LibraryVisible(now))
        {
            try
            {
                libraryView = selected.Kind == "plan" ? DecodeSharedPlan(reply.Payload) : DecodeSharedQueue(reply.Payload);
                libraryMessage = "";
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException)
            {
                libraryMessage = ex.Message;
            }
        }
    }

    private void UpdatePlanLibrary(DateTimeOffset now)
    {
        var scope = config.SyncEnabled && shoppingScope != "local" ? shoppingScope : "";
        if (libraryScope != scope) ResetPlanLibrary(scope);
        TickLinkedPlans();
        if (scope == "" || now < libraryRetry) return;
        var publisher = planPublisher;
        bool publishing = publisher?.Enabled == true;
        bool working = publishing || publisher?.Removing == true || publisher?.Confirmed.Count > 0;
        if (libraryFlight is { } flight)
        {
            if (!flight.Task.IsCompleted) return;
            libraryFlight = null;
            var result = flight.Task.IsCompletedSuccessfully ? flight.Task.Result : null;
            _ = flight.Task.Exception;
            if (result?.Reply is not { } reply)
            {
                libraryError = result?.Error ?? "Shared lists unavailable. Your local lists are safe.";
                libraryRetry = now.AddSeconds(result?.Refresh == true ? 1 : 45);
                libraryCheckServer = true;
                if (flight.Request.Read == librarySelection) libraryMessage = "";
                return;
            }
            ReceiveLibrary(flight.Request,reply,now);
            return;
        }
        // Prime only the metadata on pairing, so the ordinary pickers open populated.
        var watching = WatchingLinkedPlans(now) || LibraryVisible(now);
        if (!working && !watching && (libraryReceived != default || libraryError.Length > 0)) return;
        if (publishing && libraryBuild is { IsCompleted: true } build)
        {
            libraryBuild = null;
            if (!build.IsCompletedSuccessfully)
            {
                _ = build.Exception;
                libraryError = "Unable to prepare saved lists. Retrying.";
                libraryRevision = -1;
                libraryRetry = now.AddSeconds(30);
                return;
            }
            libraryLocal = build.Result;
            libraryStatus = libraryLocal.Error;
        }
        if (publishing && libraryBuild == null && libraryRevision != configurationRevision && now >= libraryCheck)
        {
            var inputs = CaptureLibraryInputs(publisher!.Label);
            libraryBuild = Task.Run(() => BuildLibrary(inputs));
            libraryRevision = configurationRevision;
            libraryCheck = now.AddSeconds(10);
        }
        var read = LibraryVisible(now) ? libraryRequested : null;
        if (!libraryCheckServer && watching) read ??= NextLinkedRead();
        LibraryChange? change = null;
        bool refresh = libraryCheckServer || (watching && now >= libraryPoll);
        if (read == null && !refresh && working && (!publishing || libraryLocal != null && libraryBuild == null))
        {
            change = PlanLibrary.Next(publisher!, libraryLocal?.Sources ?? [], libraryLocal?.Retained ?? [],
                libraryIndex,libraryOwner,out libraryConflicts,out bool saved);
            if (publisher!.Removing && !publishing && change == null && libraryConflicts == 0)
            {
                publisher.Removing = false;
                saved = true;
            }
            if (saved) SaveConfiguration();
            if (change == null && libraryConflicts == 0 && libraryLocal?.Error is not { Length: > 0 })
                libraryStatus = publishing ? $"Shared · {libraryLocal!.Sources.Length} saved lists" : "Sharing off";
            // Idle updates should not enumerate the entire index on every frame.
            if (change == null) libraryRetry = now.AddSeconds(2);
        }
        if (!refresh && read == null && change == null) return;
        libraryRequested = null;
        var key = config.PairingKey;
        var batch = new LibraryRequest(1,publisher?.Key ?? libraryViewer,read,change);
        libraryFlight = new(batch,Task.Run(() => sync.ExchangePlans(key,batch)));
    }
}
