using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;

internal static class WorkshopGatherListTests
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception("GatherBuddy export · " + message);
    }

    [ModuleInitializer]
    internal static void Run()
    {
        const uint Ore = 100, Coke = 101, Frame = 102, Fish = 103, Ingot = 104, Shard = 2;
        var recipes = new Dictionary<uint, RetrievalRecipe[]>
        {
            [Ingot] = [new(1, Ingot, 2, [new(Ore, "Ore", 10), new(Coke, "Coke", 1)], "BSM")]
        };
        RetrievalEntry[] outputs = [new(Ingot, "Ingot", 201), new(Frame, "Frame", 2), new(Fish, "Fish", 3)];
        bool CanGather(uint id) => id is Ore or Shard or Fish;
        // One ingot already in stock. 100 crafts need 1,000 ore. The workshop
        // combines 150 retainer ore and 300 FC chest ore in its stored column.
        PreparationPlan Plan(int bags, int stored) => CraftingPreparation.Build(outputs, recipes,
            new Dictionary<uint, int> { [Ingot] = 1, [Ore] = bags },
            new Dictionary<uint, int> { [Ore] = stored }, true);
        WorkshopGatherList Export(PreparationPlan plan, int bags, uint counted) =>
            WorkshopGatherList.Build(plan.Missing, true, CanGather, id =>
                id == Ore ? new(bags, counted) : default);
        static int OreTarget(WorkshopGatherList list) => list.Materials.Single(m => m.Source.ItemId == Ore).Target;

        var current = Plan(50, 450);
        var counted = Export(current, 50, 150);
        Check(counted.Materials.Length == 2 && counted.Skipped.Select(e => e.ItemId).ToHashSet().SetEquals([Coke, Frame]),
            "only gatherable raw items, including fish");
        Check(counted.Materials.Single(m => m.Source.ItemId == Ore).Source.Quantity == 500 &&
            OreTarget(counted) == 700 && OreTarget(Export(current, 50, 0)) == 550,
            "add back only bags and the retainers GBR counts, never chest stock");
        Check(OreTarget(Export(Plan(350, 150), 350, 150)) == 1000,
            "moving chest stock before copying leaves 500 to gather");
        Check(!Export(Plan(550, 450), 550, 150).Materials.Any(m => m.Source.ItemId == Ore),
            "fully supplied materials disappear");
        var full = CraftingPreparation.ArtisanPlan(current, outputs, recipes, false);
        Check(OreTarget(WorkshopGatherList.Build(full.Missing, false, CanGather, _ => new(50, 150))) == 1010,
            "full queue uses gross recipe demand including yield rounding");

        var large = WorkshopGatherList.Build([new(Shard, "Fire shard", 30000), new(Shard, "Fire shard", 198),
            new(Ore, "Ore", 20)], true, CanGather, id => id == Shard ? new(1, 9999) : default);
        Check(large.Materials.Length == 2 && large.Materials[0] is { Target: 40198, MultipleLoads: true },
            "shared shard demand is preserved and the counted stock is added only once");
        using var compressed = new MemoryStream(Convert.FromBase64String(large.ClipboardText()));
        using var stream = new GZipStream(compressed, CompressionMode.Decompress);
        Check(stream.ReadByte() == 6, "GBR clipboard version byte");
        using var json = JsonDocument.Parse(stream);
        var cfg = json.RootElement;
        Check(cfg.GetProperty("ItemIds").EnumerateArray().Select(v => v.GetUInt32()).SequenceEqual([Shard, Ore]) &&
            cfg.GetProperty("Quantities").GetProperty("2").GetUInt32() == 40198 &&
            cfg.GetProperty("Quantities").GetProperty("100").GetUInt32() == 20 &&
            cfg.GetProperty("EnabledItems").GetProperty("2").GetBoolean() &&
            cfg.GetProperty("PrefferedLocations").ValueKind == JsonValueKind.Object &&
            cfg.GetProperty("Name").GetString()!.Length > 0 && cfg.GetProperty("Description").GetString()!.Length > 0 &&
            !cfg.GetProperty("Enabled").GetBoolean() && !cfg.GetProperty("Fallback").GetBoolean() &&
            !cfg.GetProperty("RemoveCompletedItems").GetBoolean(), "native clipboard fields and inactive list");
        var none = WorkshopGatherList.Build([new(Frame, "Frame", 1)], true, CanGather, _ => throw new Exception());
        try { none.ClipboardText(); throw new Exception("Empty clipboard write allowed"); }
        catch (InvalidOperationException) { }
        try
        {
            WorkshopGatherList.Build([new(Ore, "Ore", 999999)], true, CanGather, _ => new(1, 0));
            throw new Exception("Oversized target would silently truncate");
        }
        catch (InvalidOperationException) { }
        Console.WriteLine("Workshop GatherBuddy export passed · native v6, storage, yields, fish, crystals and limits.");
    }
}
