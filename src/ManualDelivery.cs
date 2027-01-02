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

internal readonly record struct DeliveryCopies(int Total, int Tradable);

// Preview evidence only. Capture each gap when it occurs, before another
// stop consumes a protected copy or the return carrier adds its own stock.
internal sealed class DeliveryItemEvidence(DeliveryCopies bags,int garden,int keep)
{
    internal readonly record struct Gap(string Recipient,int? Held,int Assigned,int Short,int Earlier,int Protected);
    internal readonly List<Gap> Gaps=[];
    internal int Relay;
    internal void Record(string recipient,int? held,int grant,int missing,int available,int pending)
    {
        int earlier=Math.Max(0,bags.Tradable-garden-keep)+Relay-available;
        Gaps.Add(new(recipient,held,grant,missing,earlier,Math.Min(available,pending)));
    }

    internal string Summary()
    {
        var facts=new List<string>{$"{bags.Total} in carrier bags"};
        if(bags.Total>bags.Tradable)facts.Add($"{bags.Total-bags.Tradable} cannot be traded");
        if(garden>0)facts.Add($"{garden} reserved for gardening");
        if(keep>0)facts.Add($"{keep} reserved for the carrier");
        if(Relay>0)facts.Add($"{Relay} available for return stops on the second carrier");
        if(Gaps.Count>0){
            int held=Gaps.Max(g=>g.Protected);
            if(held>0)facts.Add($"{held} held for saved upgrades");
            int used=Gaps.Max(g=>g.Earlier+g.Assigned);
            if(used>0)facts.Add($"{used} allocated on this route");
        }
        return string.Join(" · ",facts);
    }
}

// Journal only accepts a reduction before either client arms the trade.
// The receiver checks the same reduced top-up against its own live counts.
internal static class DeliveryAvailability
{
    internal static DeliveryItem[] Offer(DeliveryItem[] requested, TradeBagSlot[] bags,
        Func<uint,int> garden, DeliveryItem[]? protectedStock)
    {
        var available=DeliveryHoldings.Counts(bags,true);
        var stock=new ManualDeliveryStock(key=>new DeliveryCopies(available.GetValueOrDefault(key),
            available.GetValueOrDefault(key)),garden,(_,_)=>0);
        var stop=stock.Allocate([new("",requested,false)],false,protectedStock:protectedStock);
        return stop.Length==0?[]:stop[0].Items;
    }

    internal static int Gap(DeliveryItem item,int held,Dictionary<string,int>? limits)
    {
        int need=Math.Max(0,item.Quantity-held);
        return limits!=null && limits.TryGetValue(item.ItemId+(item.Hq?":true":":false"),out int cap)
            ? Math.Min(need,cap) : need;
    }
}

// Allocate one pool in route order. Zero is a known shortage. Only a remote
// supplier with incomplete observations needs to defer the count to the live check.
// Never mutate the saved requests or the workshop's target quantities.
internal sealed class ManualDeliveryStock(
    Func<TradeItemKey,DeliveryCopies?> source,
    Func<uint,int> reserve,
    Func<string,TradeItemKey,int?> onHand)
{
    private readonly Dictionary<TradeItemKey,int> remaining = [];
    internal readonly Dictionary<TradeItemKey,int> Skipped = [];
    internal Dictionary<TradeItemKey,DeliveryItemEvidence>? Evidence;
    private Dictionary<(string Recipient,TradeItemKey Key),int>? priority;
    private Dictionary<TradeItemKey,int>? pending;

    // Combined submarine runs may visit new registrations on ALT before
    // handing off the saved refits for MAIN. Protect the latter across legs.
    internal void Prioritize(string recipient,DeliveryItem[] goals)
    {
        foreach(var item in goals){
            var key=new TradeItemKey(item.ItemId,item.Hq);
            int gap=item.Quantity-(onHand(recipient,key)??0);
            if(gap<=0)continue;
            priority??=new();pending??=new();
            priority.Add((recipient,key),gap);
            pending[key]=checked(pending.GetValueOrDefault(key)+gap);
        }
    }

    private int? Available(TradeItemKey key, DeliveryItem[]? protectedStock)
    {
        if (remaining.TryGetValue(key, out var count)) return count;
        if (source(key) is not {} stock) return null;
        var keep = protectedStock?.FirstOrDefault(i => i.ItemId == key.Item && i.Hq == key.Hq)?.Quantity ?? 0;
        int garden=reserve(key.Item);
        Evidence?.Add(key,new(stock,garden,keep));
        return remaining[key] = Math.Max(0, stock.Tradable - garden - keep);
    }

    // Top-ups are bag targets. Charge only the gap, in visit order, once per key.
    internal DeliveryRoundStop[] Allocate(IEnumerable<DeliveryRoundStop> stops, bool topUp, string? second = null, DeliveryItem[]? protectedStock = null)
    {
        var result = new List<DeliveryRoundStop>();
        foreach (var stop in stops) {
            var items = new List<DeliveryItem>();
            var requests=stop.Organizer?.AtStop(key=>Available(key,protectedStock)??0,
                key=>topUp?onHand(stop.Recipient,key)??0:0)??stop.Items;
            foreach (var item in requests) {
                var key = new TradeItemKey(item.ItemId, item.Hq);
                if (Available(key, protectedStock) is not int available) {
                    items.Add(item);
                    continue;
                }
                int? observed = topUp ? onHand(stop.Recipient, key) : 0;
                int held = observed ?? 0;
                int need = Math.Max(0, item.Quantity - held);
                int keep=0;
                if(priority!=null && pending!=null){
                    if(priority.Remove((stop.Recipient,key),out int own))pending[key]-=own;
                    keep=pending.GetValueOrDefault(key);
                }
                int grant = Math.Min(Math.Max(0,available-keep), need);
                remaining[key] = available - grant;
                if (grant == need) items.Add(item);
                else {
                    Skipped[key] = checked(Skipped.GetValueOrDefault(key) + need - grant);
                    Evidence?[key].Record(stop.Recipient,observed,grant,need-grant,available,keep);
                    // Preserve the Alt's personal copies even when the Main has
                    // nothing to add. They cannot fund the return deliveries.
                    if (grant > 0 || (held > 0 && stop.Recipient == second))
                        items.Add(item with { Quantity = held + grant });
                }
            }
            if (items.Count > 0) result.Add(stop with { Items = items.ToArray(), Organizer=null });
        }
        return result.ToArray();
    }

    internal DeliveryRelayPlan Relay(string first, string second, DeliveryRoundStop[] outbound,
        DeliveryRoundStop[] returning, bool topUp, Func<TradeItemKey,DeliveryCopies?> secondStock,
        DeliveryItem[]? sourceReserve = null, DeliveryItem[]? secondReserve = null)
    {
        // The second carrier is visited last, with personal supplies reserved first.
        var forward = Allocate(outbound.OrderBy(s => s.Recipient == second), topUp, second, sourceReserve);
        if (topUp) {
            // Unselected workshop reserves only describe existing usable copies.
            // A bound part on Alt cannot create a second purchase on Main.
            if (secondReserve != null)
                secondReserve = secondReserve.Select(i => i with {
                    Quantity = Math.Min(i.Quantity, secondStock(new(i.ItemId,i.Hq))?.Tradable ?? i.Quantity)
                }).Where(i => i.Quantity > 0).ToArray();
            var personal = forward.FirstOrDefault(s => s.Recipient == second).Items ?? secondReserve ?? [];
            foreach (var key in returning.SelectMany(s => s.Items).Select(i => new TradeItemKey(i.ItemId,i.Hq)).Distinct()) {
                if (Available(key, sourceReserve) is not int left || secondStock(key) is not {} other) continue;
                int keep = personal.FirstOrDefault(i => i.ItemId == key.Item && i.Hq == key.Hq)?.Quantity ?? 0;
                int extra=Math.Max(0,other.Tradable-keep);
                if(Evidence!=null)Evidence[key].Relay=extra;
                remaining[key] = checked(left + extra);
            }
        }
        var back = Allocate(returning, topUp, protectedStock: sourceReserve);
        if (back.Length == 0)
            return new(first, "", topUp, DeliveryRoundStop.Visits(forward, topUp, onHand), [], sourceReserve ?? [], []);
        return DeliveryRelayPlan.Build(first, second, forward, back, topUp, onHand, sourceReserve, secondReserve);
    }
}
