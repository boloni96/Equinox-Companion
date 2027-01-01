namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private static string EncodeSharedPlan(RetrievalPreset plan) => OrganizerPlanTemplate.Encode(plan);

    private SharedView DecodeSharedPlan(string payload)
    {
        if (retrievalCatalog is not { } catalog)
        {
            LoadRetrievalCatalog();
            throw new InvalidOperationException("Open Organizer and retry once the item catalogue is ready.");
        }
        var categories = StorageGroups().SelectMany(group => group.Categories).ToDictionary(c => c.Id, c => c.Name);
        var plan = OrganizerPlanTemplate.Decode(payload, catalog.Names, catalog.Recipes, categories.ContainsKey);
        var lines = new List<string>();
        foreach (var id in plan.SendCategories ?? [])
        {
            var keep = plan.Entrust?.CategoryKeep.GetValueOrDefault(id) ?? plan.CategoryKeepQuantity;
            lines.Add($"{categories[id]} · withdraw {plan.CategoryWithdrawQuantity:N0} · keep {keep:N0}");
        }
        var protectedItems = plan.Entrust?.Protected.ToHashSet();
        foreach (var row in plan.Items)
        {
            var note = protectedItems?.Contains(row.ItemId) == true ? " · protected"
                : plan.Entrust is { } rules ? $" · keep {rules.Keep.GetValueOrDefault(row.ItemId):N0}" : "";
            lines.Add($"{(long)row.Quantity * plan.Multiplier:N0} × {row.Name}{note}");
        }
        var mode = plan.Entrust != null ? "Entrust" : plan.Mode switch
        {
            RetrievalMode.AllMaterials => "All materials",
            RetrievalMode.DirectIngredients => "Direct ingredients",
            RetrievalMode.FinalItems => "Final items",
            _ => "Completed items"
        };
        var quality = plan.Quality switch
        {
            RetrievalQuality.HqOnly => "HQ only",
            RetrievalQuality.NqOnly => "NQ only",
            _ => "Any quality"
        };
        var summary = $"{mode} · {quality} · {plan.Items.Length:N0} items · {plan.SendCategories?.Length ?? 0} categories" +
            " · A saved copy can protect gear from sales and Expert Delivery. Choose a local destination before entrusting.";
        return new SharedView(summary, lines.ToArray(), () =>
        {
            var copy = OrganizerPlanTemplate.Copy(plan, config.RetrievalPresets, retrievalName);
            config.RetrievalPresets.Add(copy);
            SaveConfiguration();
        });
    }
}
