namespace EquinoxCompanion;

public sealed class MarketShoppingList
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<MarketShoppingRequest> Items { get; set; } = [];
}

// Persist the active list first. Completing it brings back the previous selection.
internal sealed partial class MarketShoppingBook
{
    private readonly List<MarketShoppingList> lists = [];
    internal IReadOnlyList<MarketShoppingList> Lists => lists;
    internal MarketShoppingList? Active => lists.FirstOrDefault();

    // Saved and shared rows carry English names only. Resolve the exact game
    // items once, so unrelated furnishings and other kinds of frame stay eligible.
    private readonly HashSet<string> frameNames = new(StringComparer.OrdinalIgnoreCase);
    internal void UseFrameNames(Func<uint, string> lookup)
    {
        frameNames.Clear();
        for (uint id = WorkshopFrames.FirstFrame; id <= WorkshopFrames.LastFrame; id++)
        {
            var name = lookup(id);
            if (!string.IsNullOrWhiteSpace(name)) frameNames.Add(name.Trim());
        }
    }
    internal bool IsFrameName(string? name) => name != null && frameNames.Contains(name.Trim());

    private string UniqueName(string? name)
    {
        var stem = string.Concat((name ?? "").Where(c => !char.IsControl(c)).Take(96))
            .Replace("##", " ").Trim();
        if (stem.Length == 0) stem = "Shopping list";
        var candidate = stem;
        for (int n = 2; lists.Any(x => string.Equals(x.Name, candidate, StringComparison.OrdinalIgnoreCase)); n++)
        {
            var suffix = $" #{n}";
            candidate = stem[..Math.Min(stem.Length, 96 - suffix.Length)] + suffix;
        }
        return candidate;
    }

    private static bool Valid(MarketShoppingRequest? item) =>
        item != null && !string.IsNullOrWhiteSpace(item.Name) && item.Quantity is >= 0 and <= MarketShopping.MaxQuantity;

    internal void Restore(IEnumerable<MarketShoppingList>? saved, IEnumerable<MarketShoppingRequest>? legacy)
    {
        var stored = saved?.ToArray() ?? [];
        lists.Clear();
        if (stored.Length == 0) RestoreOne("Previous shopping list", legacy);
        else foreach (var list in stored)
            if (list != null) RestoreOne(list.Name, list.Items, list.Id);

        void RestoreOne(string? name, IEnumerable<MarketShoppingRequest>? requests, string id = "")
        {
            if (requests == null) return;
            var items = requests.Where(Valid).DistinctBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .Take(MarketShopping.MaxItems).ToList();
            if (items.Any(x => x.Quantity > 0)) lists.Add(new() { Id = id, Name = UniqueName(name), Items = items });
        }
    }

    internal void Add(string name, IEnumerable<MarketShoppingRequest> requests)
    {
        var items = MarketShopping.WithRequirements([], requests.Where(item => !IsFrameName(item.Name)));
        if (items.Length == 0) throw new ArgumentException("No items to add to a shopping list.");
        var list = new MarketShoppingList { Id = Guid.NewGuid().ToString("N"), Name = UniqueName(name), Items = [.. items] };
        lists.Insert(0, list);
        QueueCreation(list);
    }

    // Copy only outstanding requests. Keep the shopper and their inventory
    // baseline on the original, with an independent ID for the new list.
    internal MarketShoppingList CopyOutstanding(MarketShoppingList source)
    {
        if (!lists.Contains(source)) throw new InvalidOperationException("This list has finished or was removed.");
        var selected = Active!;
        Add("Copy · " + source.Name, source.Items.Where(item => item.Quantity > 0));
        var copy = Active!;
        Select(selected);
        return copy;
    }

    internal void Select(MarketShoppingList list)
    {
        int index = lists.FindIndex(x => ReferenceEquals(x, list));
        if (index <= 0) return;
        lists.RemoveAt(index);
        lists.Insert(0, list);
    }

    // Credit the list that owned this batch, even if completing it changes Active.
    internal bool Purchase(MarketShoppingList list, string itemName, uint quantity)
    {
        if (quantity == 0) return false;
        int index = lists.FindIndex(x => ReferenceEquals(x, list));
        if (index < 0) return false;
        int row = list.Items.FindIndex(x => x.Quantity > 0 &&
            string.Equals(x.Name, itemName, StringComparison.OrdinalIgnoreCase));
        if (row < 0) return false;
        var item = list.Items[row];
        QueueChange(list.Id, "gain", item.Name, (int)Math.Min(quantity, (uint)MarketShopping.MaxQuantity));
        list.Items[row] = item with { Quantity = (int)Math.Max(0L, (long)item.Quantity - quantity) };
        if (!list.Items.Any(x => x.Quantity > 0)) lists.RemoveAt(index);
        return true;
    }

    internal bool UpdateActive(IEnumerable<MarketShoppingRequest> requests)
    {
        if (Active is not { } active) return false;
        var items = requests.ToList();
        if (items.Count > MarketShopping.MaxItems || !items.All(Valid))
            throw new ArgumentException("Invalid shopping list or quantity.");
        if (items.Count == 0) QueueChange(active.Id, "delete");
        else foreach (var old in active.Items)
        {
            var replacement = items.FirstOrDefault(x => string.Equals(old.Name, x.Name, StringComparison.OrdinalIgnoreCase));
            if (replacement == null) QueueChange(active.Id, "remove", old.Name);
            else if (replacement.Quantity != old.Quantity) QueueChange(active.Id, "set", old.Name, replacement.Quantity);
        }
        if (!items.Any(x => x.Quantity > 0))
        {
            lists.RemoveAt(0);
            return true;
        }
        active.Items = items;
        return false;
    }
}

// Compare complete totals across all carried slots. A move, sort or stack split
// leaves the total unchanged. A decrease only lowers the baseline for next time.
internal sealed class MarketInventoryTracker
{
    private Dictionary<uint, int> previous = new(640), current = new(640);
    private MarketShoppingList? watching;
    private ulong owner;
    private uint awaitingWorkshopItem;

    internal void Reset()
    {
        previous.Clear();
        current.Clear();
        watching = null;
        owner = 0;
        awaitingWorkshopItem = 0;
    }

    internal void Begin() => current.Clear();

    internal void AwaitWorkshopWithdrawal(uint itemId) => awaitingWorkshopItem = itemId;

    // The workshop already credited these materials when pricing the batch.
    // Advance the baseline by the verified amount only. Other gains in the
    // same observation, including more of this item, still count.
    internal void AccountForWorkshopWithdrawal(ulong character, MarketShoppingBook book, uint itemId, int quantity)
    {
        if (awaitingWorkshopItem == itemId) awaitingWorkshopItem = 0;
        if (owner == 0 || owner != character || watching == null || !ReferenceEquals(watching, book.Active) ||
            itemId == 0 || quantity <= 0) return;
        previous[itemId] = previous.GetValueOrDefault(itemId) + quantity;
    }

    internal void Add(uint itemId, int quantity)
    {
        if (itemId != 0 && quantity > 0)
            current[itemId] = current.GetValueOrDefault(itemId) + quantity;
    }

    internal bool Finish(ulong character, MarketShoppingBook book, Func<uint, string> name)
    {
        if (character == 0 || book.Active is not { } list)
        {
            Reset();
            return false;
        }

        // A cancellation can leave the bag update visible without a verified
        // receipt. Establish a fresh count for that item on the first settled
        // sample. Other items and later purchases still apply normally.
        uint interrupted = awaitingWorkshopItem;
        awaitingWorkshopItem = 0;
        bool changed = false;
        if (owner == character && ReferenceEquals(watching, list))
        {
            foreach (var (id, total) in current)
            {
                if (id == interrupted) continue;
                int gained = total - previous.GetValueOrDefault(id);
                if (gained <= 0 || !book.Purchase(list, name(id), (uint)gained)) continue;
                changed = true;
                if (!ReferenceEquals(list, book.Active)) break;
            }
        }

        // The next list inherits the final stock level, never the gains in this batch.
        (previous, current) = (current, previous);
        watching = book.Active;
        owner = character;
        return changed;
    }
}
