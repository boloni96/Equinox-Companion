using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EquinoxCompanion;

// This is a portable description, never a serialized local preset. In particular,
// a destination, PlanId, retainer assignment or workshop binding cannot travel.
internal static class OrganizerPlanTemplate
{
    private const int MaxBytes = 1_500_000;
    private const int MaxQuantity = RetainerRetrieval.MaxQuantity;
    private static readonly JsonSerializerOptions Format = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 10
    };

    // Use the receiving client's item names. Short row keys keep even a large
    // Entrust list well within the Journal record size.
    private sealed record Row(uint I, int Q, uint R, bool M);
    private sealed record Document(int Version, string Name, Row[] Items, int Multiplier,
        bool IncludesSubcrafts, bool ArtisanPreset, RetrievalMode Mode,
        Dictionary<uint, uint>? RecipeChoices, RetrievalQuality Quality,
        uint[]? SendCategories, EntrustSelection? Entrust, int CategoryWithdrawQuantity,
        int CategoryKeepQuantity, bool? FilterPlanCategories);

    internal static string Encode(RetrievalPreset plan)
    {
        var document = new Document(1, plan.Name, plan.Items.Select(x =>
            new Row(x.ItemId, x.Quantity, x.RecipeId, x.ReadyMaterial)).ToArray(),
            plan.Multiplier, plan.IncludesSubcrafts, plan.ArtisanPreset, plan.Mode,
            plan.RecipeChoices, plan.Quality, plan.SendCategories, plan.Entrust,
            plan.CategoryWithdrawQuantity, plan.CategoryKeepQuantity, plan.FilterPlanCategories);
        var payload = JsonSerializer.Serialize(document, Format);
        CheckSize(payload);
        return payload;
    }

    private static void CheckSize(string payload)
    {
        if (Encoding.UTF8.GetByteCount(payload) > MaxBytes)
            throw new ArgumentException("This Organizer plan exceeds the shared list size limit.");
    }

    internal static RetrievalPreset Decode(string payload, IReadOnlyDictionary<uint, string> names,
        IReadOnlyDictionary<uint, RetrievalRecipe[]> recipes, Func<uint, bool> knownCategory)
    {
        CheckSize(payload);
        Document? doc;
        try { doc = JsonSerializer.Deserialize<Document>(payload, Format); }
        catch (JsonException) { throw new ArgumentException("Unreadable shared Organizer plan. Refresh and try again."); }
        if (doc is null || doc.Version != 1 || doc.Items is null ||
            string.IsNullOrWhiteSpace(doc.Name) || doc.Name.Length > 100 ||
            doc.Name.Any(char.IsControl) || doc.Name.Contains("##") ||
            !Enum.IsDefined(doc.Mode) || !Enum.IsDefined(doc.Quality) ||
            doc.Multiplier is < 1 or > MaxQuantity ||
            doc.CategoryWithdrawQuantity is < 1 or > MaxQuantity ||
            doc.CategoryKeepQuantity is < 0 or > MaxQuantity)
            throw new ArgumentException("Invalid Organizer plan name, format or settings.");

        string Item(uint id) => id != 0 && names.TryGetValue(id, out var name)
            ? name : throw new ArgumentException($"Unknown item #{id} in the shared plan.");
        void CheckRecipe(uint item, uint recipe)
        {
            if (recipe == 0 || !recipes.TryGetValue(item, out var choices) ||
                !choices.Any(x => x.Id == recipe && x.ItemId == item))
                throw new ArgumentException($"Recipe #{recipe} is unavailable for {Item(item)}.");
        }
        void Category(uint id)
        {
            if (id == 0 || !knownCategory(id))
                throw new ArgumentException($"Unknown category #{id} in the shared plan.");
        }

        var seen = new HashSet<uint>();
        var entries = new RetrievalEntry[doc.Items.Length];
        for (var i = 0; i < entries.Length; i++)
        {
            var row = doc.Items[i];
            if (row is null || !seen.Add(row.I) || row.Q < 1 || (long)row.Q * doc.Multiplier > MaxQuantity)
                throw new ArgumentException("Duplicate item or invalid shared plan quantity.");
            if (row.R != 0) CheckRecipe(row.I, row.R);
            entries[i] = new(row.I, Item(row.I), row.Q, row.R, row.M);
        }
        foreach (var (item, recipe) in doc.RecipeChoices ?? [])
        {
            Item(item);
            CheckRecipe(item, recipe);
        }
        foreach (var id in doc.SendCategories ?? []) Category(id);
        if (doc.Entrust is { } rules)
        {
            if (rules.Keep is null || rules.CategoryKeep is null || rules.Protected is null ||
                rules.Keep.Values.Concat(rules.CategoryKeep.Values).Any(x => x is < 0 or > MaxQuantity))
                throw new ArgumentException("Invalid Entrust keep amounts or protection list.");
            foreach (var item in rules.Keep.Keys.Concat(rules.Protected)) Item(item);
            foreach (var id in rules.CategoryKeep.Keys) Category(id);
        }
        return new(doc.Name, entries, doc.Multiplier, doc.IncludesSubcrafts, doc.ArtisanPreset,
            doc.Mode, doc.RecipeChoices, doc.Quality, SendCategories: doc.SendCategories, Entrust: doc.Entrust,
            CategoryWithdrawQuantity: doc.CategoryWithdrawQuantity, CategoryKeepQuantity: doc.CategoryKeepQuantity,
            FilterPlanCategories: doc.FilterPlanCategories);
    }

    // Reserve even an unsaved editor name so saving it later cannot replace
    // the new copy. Repeated copies also own separate mutable Entrust rules.
    internal static RetrievalPreset Copy(RetrievalPreset preview, IReadOnlyCollection<RetrievalPreset> saved, string workingName)
    {
        if (saved.Count >= 25)
            throw new InvalidOperationException("All 25 Organizer plan slots are full. Free a slot before copying.");
        var names = saved.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        names.Add(workingName);
        var name = preview.Name;
        for (var n = 2; names.Contains(name); n++)
        {
            var suffix = $" ({n})";
            var length = Math.Min(preview.Name.Length, 100 - suffix.Length);
            if (char.IsHighSurrogate(preview.Name[length - 1])) length--;
            name = preview.Name[..length] + suffix;
        }
        return preview with
        {
            PlanId = Guid.NewGuid().ToString("N"), Name = name, DestinationRetainer = 0,
            Items = preview.Items.ToArray(), SendCategories = preview.SendCategories?.ToArray(),
            RecipeChoices = preview.RecipeChoices is { } recipes ? new(recipes) : null,
            Entrust = preview.Entrust is { } rules
                ? new(new(rules.Keep), new(rules.CategoryKeep), rules.Protected.ToArray()) : null
        };
    }
}
