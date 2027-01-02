using System.Security.Cryptography;
using System.Text.Json;

namespace EquinoxCompanion;

public sealed class MarketShoppingState
{
    public List<MarketShoppingList> Lists { get; set; } = [];
    public List<ShoppingChange> Pending { get; set; } = [];
    // Older CountInventory values were written by list creation and Journal
    // sync as well as the checkbox. Only a local user choice owns this setting.
    public bool CountReceivedItems { get; set; } = true;
}

public sealed record ShoppingChange(string OpId, string ListId, string Action, string Name, int Quantity,
    MarketShoppingRequest[]? Items = null);
internal sealed record ShoppingRequest(int Version, long Revision, ShoppingChange[] Changes);
internal sealed record ShoppingReply(int Version, long Revision, string[] Accepted, MarketShoppingList[]? Lists);

internal sealed partial class MarketShoppingBook
{
    private readonly List<ShoppingChange> pending = [];
    private long revision = -1;
    internal int PendingCount => pending.Count;
    internal MarketShoppingList? NewestShared { get; private set; }

    internal void Connect(MarketShoppingState state, string installationId)
    {
        revision = -1; // Always read the full Journal once, including after a restart.
        NewestShared = null;
        pending.Clear();
        pending.AddRange(state.Pending ?? []);
        Restore(state.Lists, null);
        var seen = new HashSet<string>();
        foreach (var list in lists)
        {
            if (ValidId(list.Id) && seen.Add(list.Id)) continue;
            // Two clients can open the very same pre-pairing config. Give those
            // exact copies the same creation ID even if both upgrade at once.
            var input = JsonSerializer.SerializeToUtf8Bytes(new { installationId, list.Name, list.Items });
            list.Id = Convert.ToHexString(SHA256.HashData(input).AsSpan(0, 16)).ToLowerInvariant();
            seen.Add(list.Id);
            QueueCreation(list);
        }
        // Preserve the original migration ID even when a second client still
        // runs a version that includes frames in the saved list.
        lists.RemoveAll(RemoveFrameRows);
    }

    private bool RemoveFrameRows(MarketShoppingList list)
    {
        int removed = list.Items.RemoveAll(item =>
        {
            if (!IsFrameName(item.Name)) return false;
            QueueChange(list.Id, "remove", item.Name);
            return true;
        });
        return removed != 0 && !list.Items.Any(item => item.Quantity > 0);
    }

    internal void SaveTo(MarketShoppingState state)
    {
        state.Lists = [.. lists];
        state.Pending = [.. pending];
    }

    private void QueueCreation(MarketShoppingList list) =>
        pending.Add(new(list.Id, list.Id, "create", list.Name, 0, [.. list.Items]));

    private void QueueChange(string listId, string action, string name = "", int quantity = 0) =>
        pending.Add(new(Guid.NewGuid().ToString("N"), listId, action, name, quantity));

    internal ShoppingRequest Request()
    {
        // Even three worst-case JSON-escaped 100-item imports plus 29 small
        // edits fit in the endpoint's 512 KiB request. Preserve causal order.
        int count = 0, creates = 0;
        while (count < pending.Count && count < 32)
        {
            if (pending[count].Action == "create" && ++creates > 3) break;
            count++;
        }
        return new(1, revision, [.. pending.Take(count)]);
    }

    private static bool ValidId(string? id) => id is { Length: 32 } &&
        id.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static bool ValidList(MarketShoppingList? list) =>
        list != null && ValidId(list.Id) && !string.IsNullOrWhiteSpace(list.Name) &&
        list.Name.Length <= 96 && !list.Name.Any(char.IsControl) &&
        list.Items is { Count: > 0 and <= MarketShopping.MaxItems } &&
        list.Items.All(x => Valid(x) && x.Name.Length <= 200 && !x.Name.Any(char.IsControl)) &&
        list.Items.Any(x => x.Quantity > 0) &&
        list.Items.DistinctBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Count() == list.Items.Count;

    internal bool Accept(ShoppingRequest sent, ShoppingReply reply)
    {
        if (sent.Revision != revision || reply.Version != 1 || reply.Revision < 0 || reply.Revision < revision ||
            reply.Accepted == null || !reply.Accepted.SequenceEqual(sent.Changes.Select(x => x.OpId)) ||
            !reply.Accepted.SequenceEqual(pending.Take(sent.Changes.Length).Select(x => x.OpId))) return false;
        if (reply.Lists == null) return sent.Changes.Length == 0 && reply.Revision == revision;

        var incoming = new Dictionary<string, MarketShoppingList>();
        foreach (var list in reply.Lists)
        {
            if (!ValidList(list) || !incoming.TryAdd(list.Id, new()
                { Id = list.Id, Name = list.Name, Items = [.. list.Items] })) return false;
        }

        // Inventory changes and edits can arrive while a request is in flight.
        // Reapply only that unsent tail on top of the authoritative response.
        foreach (var change in pending.Skip(sent.Changes.Length)) Replay(incoming, change);
        // Apply outstanding row removals first, so another sync while a batch
        // is pending cannot queue the same cleanup again.
        foreach (var list in incoming.Values.ToArray())
            if (RemoveFrameRows(list)) incoming.Remove(list.Id);
        var ordered = new List<MarketShoppingList>();
        foreach (var local in lists)
        {
            if (!incoming.Remove(local.Id, out var updated)) continue;
            // Preserve local order, selection, price results and inventory baseline.
            local.Items = updated.Items;
            ordered.Add(local);
        }
        bool firstDelivery = lists.Count == 0;
        lists.Clear();
        lists.AddRange(ordered);
        NewestShared = null;
        // Journal returns lists in creation order. Highlight the last new
        // one, leaving an existing local selection untouched.
        foreach (var added in incoming.Values)
        {
            added.Name = UniqueName(added.Name);
            lists.Add(added);
            NewestShared = added;
        }
        if (firstDelivery && NewestShared != null) Select(NewestShared);
        revision = reply.Revision;
        pending.RemoveRange(0, sent.Changes.Length);
        return true;
    }

    private static void Replay(Dictionary<string, MarketShoppingList> all, ShoppingChange edit)
    {
        if (edit.Action == "create" && edit.Items != null)
        {
            all.TryAdd(edit.ListId, new() { Id = edit.ListId, Name = edit.Name, Items = [.. edit.Items] });
            return;
        }
        if (!all.TryGetValue(edit.ListId, out var list)) return;
        if (edit.Action == "delete") { all.Remove(edit.ListId); return; }
        int row = list.Items.FindIndex(x => string.Equals(x.Name, edit.Name, StringComparison.OrdinalIgnoreCase));
        if (row < 0) return;
        var item = list.Items[row];
        if (edit.Action == "remove") list.Items.RemoveAt(row);
        else list.Items[row] = item with { Quantity = edit.Action == "gain"
            ? Math.Max(0, item.Quantity - edit.Quantity) : edit.Quantity };
        if (!list.Items.Any(x => x.Quantity > 0)) all.Remove(edit.ListId);
    }
}
