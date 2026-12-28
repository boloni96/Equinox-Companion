namespace EquinoxCompanion;

// Keep the entire draft for edits and saved lists. Only Items goes to Journal.
internal sealed record DeliveryDraftRow(string Label, DeliveryItem? Item, bool Untradable = false);
internal sealed record ManualDeliveryList(DeliveryDraftRow[] Rows)
{
    internal DeliveryItem[] Items { get; } = Rows.Where(r => !r.Untradable).Select(r => r.Item!).ToArray();

    internal static ManualDeliveryList Parse(string text, Func<string,IEnumerable<(uint Id,bool Untradable)>> catalog)
    {
        var parsed = MarketShopping.Parse(text);
        if (parsed.Errors.Length > 0) throw new InvalidOperationException(string.Join("\n", parsed.Errors));
        var rows = new List<DeliveryDraftRow>();
        foreach (var entry in parsed.Items) {
            bool hq = entry.Name.EndsWith(" [HQ]", StringComparison.OrdinalIgnoreCase);
            var name = hq ? entry.Name[..^5] : entry.Name;
            var matches = catalog(name).Where(r => r.Id > 1).ToArray();
            var tradable = matches.Where(r => !r.Untradable).ToArray();
            if (matches.Length == 0 || tradable.Length > 1)
                throw new InvalidOperationException("Unknown or ambiguous item: " + entry.Name);
            var row = tradable.Length == 1 ? tradable[0] : matches[0];
            rows.Add(new(entry.Name, new DeliveryItem(row.Id, hq, entry.Quantity), row.Untradable));
        }
        return new(rows.ToArray());
    }
}

internal readonly record struct DeliveryCopies(int Total, int Tradable)
{
    internal bool HasBlocked => Total > Tradable;
}

// Allocate a limited supply only where actual untradable copies are known.
// Missing items and incomplete observations still use normal shortage checks.
// Build this before posting the route so both clients agree on every quantity.
internal sealed class ManualDeliveryStock(
    Func<TradeItemKey,DeliveryCopies?> source,
    Func<uint,int> reserve,
    Func<string,TradeItemKey,int?> onHand)
{
    private readonly Dictionary<TradeItemKey,int> remaining = [];
    internal readonly Dictionary<TradeItemKey,int> Skipped = [];

    private int? Available(TradeItemKey key)
    {
        if (remaining.TryGetValue(key, out var count)) return count;
        if (source(key) is not { HasBlocked: true } stock) return null;
        return remaining[key] = Math.Max(0, stock.Tradable - reserve(key.Item));
    }

    // Top-ups are bag targets. Charge only the gap, in visit order, once per key.
    internal DeliveryRoundStop[] Allocate(IEnumerable<DeliveryRoundStop> stops, bool topUp, string? second = null)
    {
        var result = new List<DeliveryRoundStop>();
        foreach (var stop in stops) {
            var items = new List<DeliveryItem>();
            foreach (var item in stop.Items) {
                var key = new TradeItemKey(item.ItemId, item.Hq);
                if (Available(key) is not int available) {
                    items.Add(item);
                    continue;
                }
                int held = topUp ? onHand(stop.Recipient, key) ?? 0 : 0;
                int need = Math.Max(0, item.Quantity - held);
                int grant = Math.Min(available, need);
                remaining[key] = available - grant;
                if (grant == need) items.Add(item);
                else {
                    Skipped[key] = checked(Skipped.GetValueOrDefault(key) + need - grant);
                    // Preserve the Alt's personal copies even when the Main has
                    // nothing to add. They cannot fund the return deliveries.
                    if (grant > 0 || (held > 0 && stop.Recipient == second))
                        items.Add(item with { Quantity = held + grant });
                }
            }
            if (items.Count > 0) result.Add(stop with { Items = items.ToArray() });
        }
        return result.ToArray();
    }

    internal DeliveryRelayPlan Relay(string first, string second, DeliveryRoundStop[] outbound,
        DeliveryRoundStop[] returning, bool topUp, Func<TradeItemKey,DeliveryCopies?> secondStock)
    {
        // The second carrier is visited last, with personal supplies reserved first.
        var forward = Allocate(outbound.OrderBy(s => s.Recipient == second), topUp, second);
        if (topUp) {
            var personal = forward.FirstOrDefault(s => s.Recipient == second).Items ?? [];
            foreach (var key in returning.SelectMany(s => s.Items).Select(i => new TradeItemKey(i.ItemId,i.Hq)).Distinct()) {
                if (secondStock(key) is not {} other) continue;
                int? left = Available(key);
                if (!left.HasValue && other.HasBlocked && source(key) is {} main)
                    left = Math.Max(0, main.Tradable - reserve(key.Item) - forward.Sum(s => {
                        var target = s.Items.FirstOrDefault(i => i.ItemId == key.Item && i.Hq == key.Hq)?.Quantity ?? 0;
                        return Math.Max(0, target - (onHand(s.Recipient, key) ?? 0));
                    }));
                if (!left.HasValue) continue;
                int keep = personal.FirstOrDefault(i => i.ItemId == key.Item && i.Hq == key.Hq)?.Quantity ?? 0;
                remaining[key] = checked(left.Value + Math.Max(0, other.Tradable - keep));
            }
        }
        var back = Allocate(returning, topUp);
        if (back.Length == 0)
            return new(first, "", topUp, DeliveryRoundStop.Visits(forward, topUp, onHand), [], [], []);
        return DeliveryRelayPlan.Build(first, second, forward, back, topUp, onHand);
    }
}
