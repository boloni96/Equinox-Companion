using System.Runtime.CompilerServices;
using System.Text;
using EquinoxCompanion;

internal static class OrganizerPlanTemplateTests
{
    [ModuleInitializer]
    internal static void Run()
    {
        var checks = 0;
        void Check(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException("Shared Organizer plan · " + reason);
            checks++;
        }
        void Reject(Action action, string reason)
        {
            try { action(); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException) { checks++; return; }
            throw new InvalidOperationException("Shared Organizer accepted " + reason);
        }

        var items = Enumerable.Range(1, 8902).Select(i => new RetrievalEntry((uint)i, "Source name", 1_000_000)).ToArray();
        items[1] = new RetrievalEntry(2, "Source ore", 7, 81, true)
        {
            Purpose = WorkshopPurpose.Registration, WorkshopGroup = "Private binding", ExtraFrameOriginal = true
        };
        var names = items.ToDictionary(x => x.ItemId, x => $"Local item {x.ItemId}");
        Dictionary<uint, RetrievalRecipe[]> recipes = new() { [2] = [new(81, 2, 1, [], "Job")] };
        var original = new RetrievalPreset("Entrust Everything", items, 1, true, true,
            RetrievalMode.AllMaterials, new() { [2] = 81 }, RetrievalQuality.HqOnly, 123456789123UL, [4, 5],
            new(items.ToDictionary(x => x.ItemId, _ => 123), new() { [4] = 2 }, [42, 78]),
            "private-plan-id", 11, 8, false);

        RetrievalPreset Read(string json) => OrganizerPlanTemplate.Decode(json, names, recipes, id => id is 4 or 5);
        RetrievalPreset RoundTrip(RetrievalPreset plan) => Read(OrganizerPlanTemplate.Encode(plan));
        var wire = OrganizerPlanTemplate.Encode(original);
        Check(Encoding.UTF8.GetByteCount(wire) < 1_500_000, "8,902 rows with per-item keep amounts");
        foreach (var secret in new[] { "DestinationRetainer", "123456789123", "private-plan-id", "Private binding", "Source name" })
            Check(!wire.Contains(secret), "omit " + secret);
        var preview = Read(wire);
        Check(preview.Items.Length == 8902 && preview.Items[0].Quantity == 1_000_000, "large list");
        Check(preview.Items[1] == new RetrievalEntry(2, "Local item 2", 7, 81, true), "local names and recipe, no binding");
        Check(preview.IncludesSubcrafts && preview.ArtisanPreset && preview.Mode == RetrievalMode.AllMaterials &&
              preview.RecipeChoices![2] == 81 && preview.Quality == RetrievalQuality.HqOnly, "recipe options");
        Check(preview.Entrust!.Keep[7] == 123 && preview.Entrust.CategoryKeep[4] == 2 &&
              preview.Entrust.Protected.SequenceEqual(new uint[] { 42, 78 }), "keep and protect");
        Check(preview.PlanId == "" && preview.DestinationRetainer == 0 &&
              preview.SendCategories!.SequenceEqual(new uint[] { 4, 5 }) && preview.FilterPlanCategories == false &&
              preview.CategoryWithdrawQuantity == 11 && preview.CategoryKeepQuantity == 8, "portable settings");
        Check(OrganizerPlanTemplate.Encode(preview) == wire, "stable snapshot");
        var copy = OrganizerPlanTemplate.Copy(preview, [original], "Entrust Everything (2)");
        Check(copy.Name == "Entrust Everything (3)" && copy.PlanId.Length == 32 && copy.DestinationRetainer == 0,
            "independent identity, preserve editor");
        var second = OrganizerPlanTemplate.Copy(preview, [original, copy], "");
        copy.Entrust!.Keep[7] = 99;
        copy.Entrust.Protected[0] = 2;
        copy.RecipeChoices!.Clear();
        copy.Items[0] = items[1];
        Check(second.PlanId != copy.PlanId && second.Entrust!.Keep[7] == 123 && second.Entrust.Protected[0] == 42 &&
              second.RecipeChoices![2] == 81 && second.Items[0].ItemId == 1 && preview.Items[0].ItemId == 1, "deep copies");
        Reject(() => OrganizerPlanTemplate.Copy(preview, Enumerable.Repeat(original, 25).ToArray(), ""), "over capacity");

        var empty = new RetrievalPreset("Categories", [], SendCategories: [5], Entrust: new([], new() { [5] = 8 }, [42]));
        Check(RoundTrip(empty).Entrust!.CategoryKeep[5] == 8, "category-only Entrust");
        var small = new RetrievalPreset("Normal", [new(2, "Ore", 4)], Multiplier: 3);
        Check(RoundTrip(small).Multiplier == 3 && RoundTrip(small).Entrust is null, "normal list");
        Reject(() => Read("{"), "malformed data");
        Reject(() => Read(new string('a', 1_500_001)), "oversized record");
        Reject(() => RoundTrip(small with { Items = [new(10000, "Fake", 1)] }), "unknown item");
        Reject(() => RoundTrip(small with { Items = [new(1, "Fake", 1, 81)] }), "mismatched recipe");
        Reject(() => RoundTrip(small with { RecipeChoices = new() { [2] = 39 } }), "invalid recipe override");
        Reject(() => RoundTrip(small with { Multiplier = int.MaxValue }), "invalid multiplier");
        Reject(() => RoundTrip(small with { Multiplier = 1_000_000 }), "inflated quantity");
        Reject(() => RoundTrip(small with { Mode = (RetrievalMode)55 }), "unknown mode");
        Reject(() => RoundTrip(empty with { SendCategories = [6] }), "unknown category");
        Reject(() => RoundTrip(empty with { Entrust = new(new() { [3] = -1 }, [], []) }), "negative keep");
        Reject(() => RoundTrip(empty with { Entrust = new([], [], [9999]) }), "unknown protection ID");
        Console.WriteLine($"Shared Organizer plans · {checks} checks passed");
    }
}
