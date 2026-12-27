namespace EquinoxCompanion;

internal enum PlanHoverAction { Ignore, SelectInventory, Add, Remove, Full }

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
        return items.Length >= RetainerRetrieval.MaxEntries ? PlanHoverAction.Full : PlanHoverAction.Add;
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
