namespace EquinoxCompanion;

internal static class CraftingWithdrawal
{
    // A pending bell visit belongs to the transfer. Its lifetime is independent
    // of the Organizer window and ends on cancellation or handoff to the run.
    internal sealed class BellPlan(RetrievalEntry[] entries, RetrievalQuality quality, bool subtract,
        bool all, int tradeFilter)
    {
        private readonly RetrievalEntry[] items = entries.ToArray();

        internal bool Matches(RetrievalEntry[] current, RetrievalQuality currentQuality,
            bool subtractBags, bool transferAll, int filter) =>
            quality == currentQuality && subtract == subtractBags && all == transferAll &&
            tradeFilter == filter && items.SequenceEqual(current);
    }

    internal static string? BellBlocker(ulong owner, uint world, ulong character, uint currentWorld,
        uint homeWorld, bool combat, bool zoning, bool cutscene, string? conflict)
    {
        if (character == 0 || character != owner) return "The active character changed.";
        if (zoning) return "An area transition started.";
        if (currentWorld != world) return "The active world changed.";
        if (currentWorld != homeWorld) return "Use a bell on your home world.";
        if (combat) return "Combat started.";
        if (cutscene) return "A cutscene started.";
        return conflict == null ? null : conflict + " is active.";
    }

    internal static RetrievalPreset Create(uint itemId, string name, bool rawMaterials)
    {
        if (itemId == 0) throw new ArgumentException("Choose an item first.");
        return new RetrievalPreset("Craft · " + name, [new(itemId, name, 1)],
            Mode: rawMaterials ? RetrievalMode.AllMaterials : RetrievalMode.DirectIngredients);
    }
}
