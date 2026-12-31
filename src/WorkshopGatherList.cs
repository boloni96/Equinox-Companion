using System.IO.Compression;
using System.Text.Json;

namespace EquinoxCompanion;

// A normal, user-owned Auto-Gather list. Importing it must not start a run.
internal sealed record WorkshopGatherList(bool MissingOnly, WorkshopGatherList.Material[] Materials,
    RetrievalEntry[] Skipped)
{
    internal sealed record Material(RetrievalEntry Source, int Target, bool MultipleLoads);
    internal readonly record struct Have(int Bags, uint Retainers);

    // Export only. The queue, complete-quality sets, withdrawals and recipes
    // keep their exact quantities, even when the optional reserve is missing.
    internal static PreparationPlan WithBuffer(PreparationPlan plan, int percent,
        IReadOnlyDictionary<uint,uint>? otherOrders=null)
    {
        percent = Math.Clamp(percent, 0, 100);
        var missing = new List<RetrievalEntry>();
        foreach (var row in plan.Rows)
        {
            if (!row.IsRaw || WorkshopFrames.IsFrame(row.ItemId)) continue;
            // Round once for the combined ingredient demand. Never let stock
            // of the wrong quality hide an actual turn-in shortage.
            long extra = (row.Required * (long)percent + 99) / 100;
            // Enabled primary GBR lists represent separate orders. Buffer the
            // workshop alone and deduct physical stock once across both needs.
            long other = otherOrders?.GetValueOrDefault(row.ItemId) ?? 0;
            long quantity = Math.Max(row.Missing, row.Required + extra + other - row.Available);
            if (quantity > 0) missing.Add(new(row.ItemId, row.Name, checked((int)quantity)));
        }
        return plan with { Missing = missing.ToArray() };
    }

    internal static WorkshopGatherList Build(IEnumerable<RetrievalEntry> raw, bool missingOnly,
        Func<uint, bool> canGather, Func<uint, Have> have)
    {
        var materials = new List<Material>();
        var skipped = new List<RetrievalEntry>();
        foreach (var entry in RetainerRetrieval.Combine(raw))
        {
            if (!canGather(entry.ItemId))
            {
                skipped.Add(entry);
                continue;
            }

            // The workshop already deducted bags, retainers and workshop chest stock.
            // GBR stops at an absolute target, so restore only what GBR itself counts.
            var stock = have(entry.ItemId);
            var target = missingOnly ? (long)entry.Quantity + stock.Bags + stock.Retainers : entry.Quantity;
            if (stock.Bags < 0 || target is < 1 or > 999_999)
                throw new InvalidOperationException($"Split the queue before copying. {entry.Name} exceeds GatherBuddy's target limit of 999,999.");
            var loads = CrystalStorage.IsItem(entry.ItemId) && target - stock.Retainers > 9999;
            materials.Add(new(entry, (int)target, loads));
        }
        return new(missingOnly, materials.ToArray(), skipped.ToArray());
    }

    internal string ClipboardText(string? name=null,string? description=null)
    {
        if (Materials.Length == 0)
            throw new InvalidOperationException("No gatherable materials to copy.");

        // GBR AutoGatherList.Config v6. The double f in PrefferedLocations is
        // intentional. The importer requires that exact key, even for an empty map.
        var config = new
        {
            ItemIds = Materials.Select(m => m.Source.ItemId).ToArray(),
            Quantities = Materials.ToDictionary(m => m.Source.ItemId, m => m.Target),
            PrefferedLocations = new Dictionary<uint, uint>(),
            EnabledItems = Materials.ToDictionary(m => m.Source.ItemId, _ => true),
            Name = name ?? (MissingOnly ? "Workshop missing materials" : "Workshop full requirements"),
            Description = description ?? "Imported from Equinox Companion FC workshop",
            FolderPath = "",
            Order = 0,
            Enabled = false,
            Fallback = false,
            RemoveCompletedItems = false
        };
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.WriteByte(6);
            JsonSerializer.Serialize(gzip, config);
        }
        return Convert.ToBase64String(output.ToArray());
    }
}
