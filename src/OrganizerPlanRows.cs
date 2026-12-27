namespace EquinoxCompanion;

// View only. Transfers always resolve their own live scope via FilteredPlanItems.
// The editor replaces the source array on edits, so scrolling needs no item lookups.
internal sealed class OrganizerPlanRows
{
    private RetrievalEntry[]? searchSource, transferSource;
    private RetrievalEntry[] matches = [], allowed = [];
    private string term = "";
    private readonly HashSet<uint> transferCategories = [];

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
