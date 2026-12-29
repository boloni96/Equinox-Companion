namespace EquinoxCompanion;

public sealed class MarketShoppingList
{
    public string Name { get; set; } = "";
    public List<MarketShoppingRequest> Items { get; set; } = [];
}

// Persist the active list first. Completing it brings back the previous selection.
internal sealed class MarketShoppingBook
{
    private readonly List<MarketShoppingList> lists = [];
    internal IReadOnlyList<MarketShoppingList> Lists => lists;
    internal MarketShoppingList? Active => lists.FirstOrDefault();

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
            if (list != null) RestoreOne(list.Name, list.Items);

        void RestoreOne(string? name, IEnumerable<MarketShoppingRequest>? requests)
        {
            if (requests == null) return;
            var items = requests.Where(Valid).DistinctBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .Take(MarketShopping.MaxItems).ToList();
            if (items.Any(x => x.Quantity > 0)) lists.Add(new() { Name = UniqueName(name), Items = items });
        }
    }

    internal void Add(string name, IEnumerable<MarketShoppingRequest> requests)
    {
        var items = MarketShopping.WithRequirements([], requests);
        if (items.Length == 0) throw new ArgumentException("No items to add to a shopping list.");
        lists.Insert(0, new() { Name = UniqueName(name), Items = [.. items] });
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

    internal void Reset()
    {
        previous.Clear();
        current.Clear();
        watching = null;
        owner = 0;
    }

    internal void Begin() => current.Clear();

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

        bool changed = false;
        if (owner == character && ReferenceEquals(watching, list))
        {
            foreach (var (id, total) in current)
            {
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
