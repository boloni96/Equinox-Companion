using System.Globalization;
using System.Text.RegularExpressions;
namespace EquinoxCompanion;

public sealed record MarketShoppingRequest(string Name, int Quantity);
internal sealed record MarketImport(MarketShoppingRequest[] Items, string[] Errors);
internal sealed record MarketWorldPlan(uint WorldId, string World, string Region, long Available, long BuyQuantity, long Cost, bool Complete, MarketListing[] Purchases)
{
    internal MarketListing[] UnitPricePurchases { get; init; } = [];
    internal bool HasUnitPriceAlternative => !Purchases.SequenceEqual(UnitPricePurchases);
}

// Plans puts complete options first, ordered by whole-stack cost. Read the
// same cached estimate as the collapsed row, independent of table sorting.
internal readonly record struct ShoppingEstimate(int Needed, int Priced, decimal Gil)
{
    internal static MarketWorldPlan? Cheapest(MarketWorldPlan[] plans) =>
        plans.Length > 0 && plans[0].Complete ? plans[0] : null;

    internal ShoppingEstimate Include(int quantity, MarketWorldPlan[] plans) =>
        quantity <= 0 ? this : Cheapest(plans) is {} plan
            ? new(Needed + 1, Priced + 1, Gil + plan.Cost)
            : new(Needed + 1, Priced, Gil);

    internal string Label => Priced == 0 ? $"0/{Needed} priced · Estimate —" :
        $"{Priced}/{Needed} priced · {(Priced == Needed ? "Total" : "Subtotal")} ~{Gil:N0} gil";
}

internal readonly record struct MarketTableSort(int Column, bool Descending = false)
{
    internal IEnumerable<T> By<T, TKey>(IEnumerable<T> rows, Func<T, TKey> key, IComparer<TKey>? comparer = null) =>
        Descending ? rows.OrderByDescending(key, comparer) : rows.OrderBy(key, comparer);
}

// A world's smaller total and lowest-unit-price options can belong at different
// positions in the table. Always keep the actual stacks with the displayed price.
internal readonly record struct MarketPlanRow(MarketWorldPlan Plan, bool UnitPrice, long Quantity, long Cost)
{
    internal MarketListing[] Stacks => UnitPrice ? Plan.UnitPricePurchases : Plan.Purchases;
    internal decimal GilPerItem => Quantity > 0 ? (decimal)Cost / Quantity : 0;
}

// Display orders are local to a table. New search results and quantity edits
// replace the source arrays, so unchanged frames can reuse the sorted rows.
internal sealed class MarketPlanOrder
{
    private MarketWorldPlan[]? source;
    private MarketTableSort last;
    private MarketPlanRow[] rows = [];

    internal MarketPlanRow[] Rows(MarketWorldPlan[] plans, MarketTableSort sort, Func<uint, string> dataCenter)
    {
        if (ReferenceEquals(source, plans) && last == sort) return rows;
        var options = new List<MarketPlanRow>(plans.Length);
        foreach (var plan in plans)
        {
            options.Add(new(plan, false, plan.BuyQuantity, plan.Cost));
            var alternative = plan.UnitPricePurchases;
            if (alternative.Length > 0 && plan.HasUnitPriceAlternative)
                options.Add(new(plan, true, alternative.Sum(x => (long)x.Quantity), alternative.Sum(x => x.Total)));
        }
        var text = StringComparer.OrdinalIgnoreCase;
        IEnumerable<MarketPlanRow> ordered = sort.Column switch
        {
            0 => sort.By(options, r => r.Plan.World, text),
            1 => sort.By(options, r => dataCenter(r.Plan.WorldId) + " / " + r.Plan.Region, text),
            2 => sort.By(options, r => r.UnitPrice),
            3 => sort.By(options, r => r.Quantity),
            4 => sort.By(options, r => r.GilPerItem),
            5 => sort.By(options, r => r.Cost),
            6 => sort.By(options, r => r.Stacks.Length),
            _ => options
        };
        rows = ordered.ToArray();
        source = plans;
        last = sort;
        return rows;
    }
}

internal sealed class MarketListingOrder
{
    private MarketListing[]? source;
    private MarketTableSort last;
    private int[] indices = [];

    internal int[] Indices(MarketListing[] listings, MarketTableSort sort, Func<uint, string> dataCenter)
    {
        if (ReferenceEquals(source, listings) && last == sort) return indices;
        var positions = Enumerable.Range(0, listings.Length);
        var text = StringComparer.OrdinalIgnoreCase;
        IEnumerable<int> ordered = sort.Column switch
        {
            0 => sort.By(positions, i => listings[i].Price),
            1 => sort.By(positions, i => listings[i].Quantity),
            2 => sort.By(positions, i => listings[i].Total),
            3 => sort.By(positions, i => !listings[i].Hq),
            4 => sort.By(positions, i => listings[i].World, text),
            5 => sort.By(positions, i => dataCenter(listings[i].WorldId) + " / " + listings[i].Region, text),
            6 => ByAge(positions, listings, sort.Descending),
            7 => sort.By(positions, i => listings[i].Retainer, text),
            _ => positions
        };
        indices = ordered.ToArray();
        source = listings;
        last = sort;
        return indices;
    }

    private static IEnumerable<int> ByAge(IEnumerable<int> positions, MarketListing[] rows, bool descending)
    {
        var latest = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 300;
        long Reviewed(int i) => rows[i].Reviewed > 0 && rows[i].Reviewed <= latest ? rows[i].Reviewed : 0;
        var knownFirst = positions.OrderBy(i => Reviewed(i) == 0);
        return descending ? knownFirst.ThenBy(Reviewed) : knownFirst.ThenByDescending(Reviewed);
    }
}

internal static class MarketShopping
{
    internal const int MaxItems = 100, MaxQuantity = 1_000_000;
    private static readonly Regex Line = new(@"^\s*([0-9]+(?:,[0-9]{3})*)\s*[x×]\s*(\S.*?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // Shopping always uses net shortages. GatherBuddy's absolute targets include stock already owned.
    internal static MarketShoppingRequest[] MissingMaterials(PreparationPlan plan, Func<uint, bool>? canGather = null)
    {
        var missing = RetainerRetrieval.Combine(plan.Missing.Where(e => e.Quantity > 0 && !WorkshopFrames.IsFrame(e.ItemId)));
        return missing.Where(e => canGather == null || !canGather(e.ItemId))
            .Select(e => new MarketShoppingRequest(e.Name, e.Quantity)).ToArray();
    }

    // Updating a shortage twice must not double the purchase quantity.
    // Keep unrelated shopping entries; the latest shortage replaces a matching quantity.
    internal static MarketShoppingRequest[] WithRequirements(IEnumerable<MarketShoppingRequest> existing,IEnumerable<MarketShoppingRequest> requirements)
    {
        var result=existing.ToList();
        foreach(var item in requirements){
            if(string.IsNullOrWhiteSpace(item.Name)||item.Quantity is <1 or >MaxQuantity)throw new ArgumentException("Invalid missing-material quantity.");
            var index=result.FindIndex(e=>e.Name.Equals(item.Name,StringComparison.OrdinalIgnoreCase));
            if(index<0)result.Add(item);else result[index]=item;
        }
        if(result.Count>MaxItems)throw new ArgumentException($"Each shopping list supports {MaxItems} items. Split this export into smaller lists.");
        return result.ToArray();
    }
    internal static MarketImport Parse(string text, Func<string, bool>? skipFrame = null)
    {
        if(text.Length > 20000) return new([], ["The list is too long (maximum 20,000 characters)."]);
        bool skippedFrames = false;
        var items = new List<MarketShoppingRequest>(); var errors = new List<string>(); var lineNumber = 0;
        foreach(var line in text.Replace("\r", "").Split('\n'))
        {
            lineNumber++; if(string.IsNullOrWhiteSpace(line)) continue;
            var match = Line.Match(line);
            if(!match.Success || !int.TryParse(match.Groups[1].Value.Replace(",", ""), NumberStyles.None, CultureInfo.InvariantCulture, out var quantity) || quantity is < 1 or > MaxQuantity || match.Groups[2].Value.Length > 200)
            { errors.Add($"Line {lineNumber}: use a positive quantity and item name, like 3x Ashen Alumen."); continue; }
            var name = match.Groups[2].Value.Trim();
            if (skipFrame?.Invoke(name) == true) { skippedFrames = true; continue; }
            var at = items.FindIndex(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if(at >= 0)
            {
                if((long)items[at].Quantity + quantity > MaxQuantity) errors.Add($"Line {lineNumber}: combined quantity exceeds {MaxQuantity:N0}.");
                else items[at] = items[at] with { Quantity = items[at].Quantity + quantity };
            }
            else items.Add(new(name, quantity));
        }
        if(items.Count > MaxItems) errors.Add($"Import up to {MaxItems} different items at once.");
        if(items.Count == 0 && errors.Count == 0) errors.Add(skippedFrames
            ? "Only submarine frames were found. These stay in FC Workshop."
            : "Paste the remaining-ingredients list first.");
        return new(items.ToArray(), errors.ToArray());
    }
    internal static MarketWorldPlan[] Plans(IEnumerable<MarketListing> listings, int needed)
    {
        if(needed < 1) return [];
        var plans = new List<MarketWorldPlan>();
        foreach(var group in listings.Where(x => x.Quantity > 0 && x.Price > 0).GroupBy(x => x.WorldId))
        {
            var rows = group.OrderBy(x => x.Price).ThenBy(x => x.Total).ToArray();
            long available = 0, quantity = 0, cost = 0; var chosen = new List<MarketListing>();
            foreach(var row in rows)
            {
                available += row.Quantity;
                if(quantity >= needed) continue;
                if(cost > long.MaxValue - row.Total) continue;
                chosen.Add(row); quantity += row.Quantity; cost += row.Total;
            }
            var unitPricePurchases = chosen.ToArray();
            // Avoid a cheap-unit oversized stack when one sufficient stack costs less.
            var single = rows.Where(x => x.Quantity >= needed).OrderBy(x => x.Total).FirstOrDefault();
            if(single is not null && (quantity < needed || single.Total < cost))
            { chosen = [single]; quantity = single.Quantity; cost = single.Total; }
            plans.Add(new(group.Key, rows[0].World, rows[0].Region, available, quantity, cost, quantity >= needed, chosen.ToArray()) { UnitPricePurchases = unitPricePurchases });
        }
        return plans.OrderByDescending(x => x.Complete).ThenBy(x => x.Cost).ThenBy(x => x.World, StringComparer.Ordinal).ToArray();
    }
}
