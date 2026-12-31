namespace EquinoxCompanion;

internal enum PlanHoverAction { Ignore, SelectInventory, Add, Remove }
internal sealed record RetrieverStock(ulong Retainer,string Holder,uint Item,string Name,int Quantity,DateTimeOffset? At,bool Hq=false);

// Edits replace the plan array. A worker or previously displayed page belongs
// to that exact plan, character and quality, even when the names match.
internal readonly record struct OrganizerPreviewScope(ulong Character,RetrievalEntry[] Items,RetrievalQuality Quality)
{
    internal bool Matches(ulong owner,RetrievalEntry[] items,RetrievalQuality quality)=>
        owner!=0&&owner==Character&&ReferenceEquals(items,Items)&&quality==Quality;
}

// View only. Transfers always resolve their own live scope via FilteredPlanItems.
// The editor replaces the source array on edits, so scrolling needs no item lookups.
internal sealed class OrganizerPlanRows
{
    private RetrievalEntry[]? searchSource, transferSource;
    private RetrievalEntry[] matches = [], allowed = [];
    private string term = "";
    private readonly HashSet<uint> transferCategories = [];
    private RetrievalEntry[]? hoverSource;
    private uint hoverId;
    private bool listed;
    private RetrieverStock[]? holderStock;
    private uint holderItem;
    private RetrievalQuality holderQuality;
    private string holderText = "";
    private RetrievalEntry[]? movementSource;
    private int movementVersion;
    private bool hasMovements;

    // Stock refresh replaces the array. Only look up a tooltip on hover, once per snapshot.
    internal string HolderDetails(RetrieverStock[] stock, RetrievalQuality quality, uint item)
    {
        if (ReferenceEquals(stock, holderStock) && item == holderItem && quality == holderQuality)
            return holderText;
        var holders = new List<string>();
        foreach (var row in stock)
            if (row.Item == item && RetainerRetrieval.AllowsQuality(row.Hq, quality))
                holders.Add(row.Holder + ": " + row.Quantity);
        holderText = string.Join("\n", holders);
        holderStock = stock;
        holderItem = item;
        holderQuality = quality;
        return holderText;
    }

    // Only cache the button state. Clicking Organize always resolves the current rules.
    internal bool HasMovements(int version, RetrievalEntry[] items, Func<StorageRoute[]> resolve)
    {
        if (version != movementVersion || !ReferenceEquals(movementSource, items)) {
            hasMovements = resolve().Length != 0;
            movementVersion = version;
            movementSource = items;
        }
        return hasMovements;
    }

    // The same item can appear in several stacks, or outside the current search.
    // Only SelectInventory can fall through to the inventory's own selection.
    internal PlanHoverAction InventoryHover(bool editing, RetrievalEntry[] items, uint id, int action)
    {
        if (id == 0 || action == 0) return PlanHoverAction.Ignore;
        if (!editing) return PlanHoverAction.SelectInventory;
        if (!ReferenceEquals(hoverSource, items) || hoverId != id) {
            hoverSource = items;
            hoverId = id;
            listed = Array.Exists(items, e => e.ItemId == id);
        }
        if (action < 0) return listed ? PlanHoverAction.Remove : PlanHoverAction.Ignore;
        if (listed) return PlanHoverAction.Ignore;
        return PlanHoverAction.Add;
    }

    // Entrust uses Keep, while withdrawal plans use the add-items quantity.
    // Neither depends on how many copies are in the hovered stack.
    internal static RetrievalEntry InventoryEntry(uint id, string name, int quantity, EntrustSelection? entrust) =>
        new(id, name, entrust == null ? Math.Clamp(quantity, 1, RetainerRetrieval.MaxQuantity) : 1);

    internal RetrievalEntry[] Search(RetrievalEntry[] items, string query)
    {
        if (ReferenceEquals(items, searchSource) && term == query) return matches;
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var id = uint.TryParse(query.Trim().TrimStart('#'), out var value) ? value : 0;
        matches = words.Length == 0 ? items : items.Where(e => e.ItemId == id ||
            words.All(word => e.Name.Contains(word, StringComparison.OrdinalIgnoreCase))).ToArray();
        term = query;
        searchSource = items;
        return matches;
    }

    internal RetrievalEntry[] Transfer(RetrievalEntry[] items, bool filter, HashSet<uint> categories, Func<uint,uint> category)
    {
        if (!filter) return items;
        if (ReferenceEquals(items, transferSource) && transferCategories.SetEquals(categories)) return allowed;
        allowed = PlanItemScope.Filter(items, true, categories, category);
        transferCategories.Clear();
        transferCategories.UnionWith(categories);
        transferSource = items;
        return allowed;
    }
}

// Apply a single editor change to the full plan or to the cached search results.
// Copy only the affected data so Undo can restore mixed amounts exactly.
internal sealed record PlanAmountEdit(string? Plan, RetrievalEntry[] Before, RetrievalEntry[] After,
    EntrustSelection? BeforeEntrust, EntrustSelection? AfterEntrust, int Changed)
{
    internal static PlanAmountEdit? Create(string? plan, RetrievalEntry[] items, EntrustSelection? entrust,
        RetrievalEntry[] scope, int amount)
    {
        if (amount < (entrust == null ? 1 : 0) || amount > RetainerRetrieval.MaxQuantity)
            throw new ArgumentOutOfRangeException(nameof(amount));
        if (scope.Length == 0) return null;
        var ids = ReferenceEquals(items, scope) ? null : scope.Select(e => e.ItemId).ToHashSet();
        var protectedIds = entrust?.Protected.ToHashSet();
        var after = items;
        var settings = entrust;
        var changed = 0;
        for (var i = 0; i < items.Length; i++) {
            var entry = items[i];
            var id = entry.ItemId;
            if (ids != null && !ids.Contains(id)) continue;
            if (settings == null) {
                if (entry.Quantity == amount) continue;
                if (changed == 0) after = (RetrievalEntry[])items.Clone();
                after[i] = entry with { Quantity = amount };
            } else {
                if (protectedIds!.Contains(id) || settings.Keep.GetValueOrDefault(id) == amount) continue;
                if (changed == 0) settings = settings with { Keep = new(settings.Keep) };
                if (amount == 0) settings.Keep.Remove(id);
                else settings.Keep[id] = amount;
            }
            changed++;
        }
        return changed == 0 ? null : new(plan, items, after, entrust, settings, changed);
    }

    internal bool CanUndo(string? plan, RetrievalEntry[] items, EntrustSelection? entrust) =>
        Plan == plan && ReferenceEquals(After, items) && ReferenceEquals(AfterEntrust, entrust);

    internal bool Undo(string? plan, ref RetrievalEntry[] items, ref EntrustSelection? entrust)
    {
        if (!CanUndo(plan, items, entrust)) return false;
        items = Before;
        entrust = BeforeEntrust;
        return true;
    }
}

internal sealed record RemovedPlanItem(string? Plan, RetrievalEntry Item, RetrievalEntry[] Before,
    RetrievalEntry[] After, bool Selected, uint? Recipe, int? Keep)
{
    internal static RemovedPlanItem? Remove(string? plan, RetrievalEntry[] items, uint id,
        HashSet<uint> selected, Dictionary<uint,uint> recipes, EntrustSelection? entrust)
    {
        var item = Array.Find(items, e => e.ItemId == id);
        if (item == null) return null;
        var after = items.Where(e => e.ItemId != id).ToArray();
        return new(plan, item, items, after, selected.Remove(id),
            recipes.Remove(id, out var recipe) ? recipe : null,
            entrust != null && entrust.Keep.Remove(id, out var keep) ? keep : null);
    }

    internal bool CanUndo(string? plan, RetrievalEntry[] items) => Plan == plan && ReferenceEquals(After, items);

    internal bool Undo(string? plan, ref RetrievalEntry[] items, HashSet<uint> selected,
        Dictionary<uint,uint> recipes, EntrustSelection? entrust)
    {
        if (!CanUndo(plan, items)) return false;
        items = Before;
        if (Selected) selected.Add(Item.ItemId);
        if (Recipe.HasValue) recipes[Item.ItemId] = Recipe.Value;
        if (Keep.HasValue && entrust != null) entrust.Keep[Item.ItemId] = Keep.Value;
        return true;
    }
}
