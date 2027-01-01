using System.Globalization;

namespace EquinoxCompanion;

// Before counts NQ copies of this item in the four inventory bags.
internal sealed record VentureMaterialQuote(uint Item,string Name,int Price,int Amount,int Before)
{
    internal Guid Plan {get;init;}
    internal string WorkshopKey {get;init;}="";
    internal int Order {get;init;}
    internal int Ineligible {get;init;}
    internal bool CurrentOnly {get;init;}
}

internal static class VentureMaterialPolicy
{
    internal enum Demand { Hold, Workshop, Personal }

    // The queue exists even when every seal item is covered, unavailable,
    // or claimed by helpers. Only a fresh visit without a list can top up.
    internal static Demand Source(bool workshopEnabled,int projects,Guid plan,Guid expected,
        bool currentOnly,bool workshopStarted)
    {
        if(projects<0 || expected!=Guid.Empty && plan!=expected)return Demand.Hold;
        if(projects>0 || plan!=Guid.Empty)return workshopEnabled?Demand.Workshop:Demand.Hold;
        return currentOnly || workshopStarted ? Demand.Hold : Demand.Personal;
    }

    // Second Lieutenant, Materials. Require the same live price and rank at the counter.
    private static readonly (uint Item,int Price)[] Items=[
        (5530,200),(5532,200),(5119,200),(5501,200),(7596,1500),(7597,1500)];

    internal static IEnumerable<uint> SealItems=>Items.Select(i=>i.Item);

    internal static int UnitSeals(uint id)
    {
        foreach(var (item,cost) in Items)if(id==item)return cost;
        return 0;
    }

    internal static int MaterialBit(uint id)
    {
        for(int i=0;i<Items.Length;i++)if(Items[i].Item==id)return 1<<i;
        return 0;
    }

    internal static IEnumerable<(uint Item,int Price,int Shortage)> Offers(
        IReadOnlyDictionary<uint,int> workshop,IReadOnlyDictionary<uint,int> stock)
    {
        // Source() handles a list with no remaining lines. Never concatenate
        // personal targets to the end of a workshop order.
        var needs=workshop.Count>0?workshop:stock;
        foreach(var (id,cost) in Items)
            if(needs.GetValueOrDefault(id)>0)yield return (id,cost,needs[id]);
    }

    internal static int RoomMinimum(int available,int seals,int max,int reward)
    {
        if(available<=0 || seals<0 || max<seals || reward is <=0 or >10000)return 0;
        int needed=Math.Max(0,VentureRewardPolicy.SealRoom(reward)-(max-seals));
        int amount=(needed+199)/200;
        return available>=amount?amount:0;
    }

    // Permission to buy materials is independent of permission to buy Ventures.
    private static bool Enabled(SupplySettings cfg)=>
        cfg.Enabled && cfg.BuyMaterials && cfg.Valid() && cfg.MaterialHours is >=1 and <=720 &&
        cfg.MaterialDailySeals is >0 and <=1000000 && cfg.MaterialTargets!=null;

    internal static bool CanPlan(SupplySettings cfg,SupplyForecast forecast,bool recovering)=>
        Enabled(cfg) && !recovering && forecast.Known && double.IsFinite(forecast.Rate) &&
        forecast.DispatchCost>=0;

    internal static int Target(SupplySettings cfg,SupplyForecast forecast)=>
        Math.Max(forecast.TargetTokens(cfg),forecast.For(cfg.MaterialHours));

    internal static bool Covered(SupplySettings cfg,SupplyForecast forecast,bool recovering)=>
        CanPlan(cfg,forecast,recovering) && forecast.DispatchCost<=forecast.Tokens && !forecast.NeedsRestock(cfg) &&
        forecast.Tokens>=Target(cfg,forecast);

    // Recovery delays shopping for materials. Its exit flag can lag behind
    // a verified receipt, so the automatic Venture cap always applies.
    internal static int LimitVentures(SupplySettings cfg,SupplyForecast forecast,int allowed)=>
        CanPlan(cfg,forecast,false) ? Math.Min(allowed,Math.Max(0,Target(cfg,forecast)-forecast.Tokens)) : allowed;

    // Opening up space for an officer reward is not a restock request.
    // An unavailable material quote never grants permission to buy Ventures.
    // Apply the same cap when selecting a blocked offer and at confirmation.
    internal static int ForSealRoom(SupplySettings cfg,SupplyForecast forecast,bool materialsChosen,int allowed)
    {
        if(materialsChosen || allowed<=0)return 0;
        if(!cfg.BuyMaterials)return allowed;
        if(!CanPlan(cfg,forecast,false))return 0;
        return LimitVentures(cfg,forecast,allowed);
    }

    internal static int Quantity(SupplySettings cfg,int seals,int spent,int price,int shortage,int capacity)
    {
        if(!Enabled(cfg) || seals<=cfg.KeepSeals || spent<0 || spent>=cfg.MaterialDailySeals ||
            price<=0 || shortage<=0 || capacity<=0)return 0;
        int budget=Math.Min(seals-cfg.KeepSeals,cfg.MaterialDailySeals-spent);
        // The quartermaster accepts up to 99 ordinary items per exchange.
        // Venture currency uses the separate, configurable dialog limit.
        return Math.Min(Math.Min(shortage,capacity),Math.Min(Math.Min(cfg.Batch,99),budget/price));
    }

    private static bool Valid(VentureMaterialQuote quote)=>
        quote is {Item:>0 and not 21072,Price:>0,Amount:>=1 and <=999,Before:>=0} &&
        !string.IsNullOrWhiteSpace(quote.Name) && (long)quote.Price*quote.Amount<=int.MaxValue;

    internal static bool MatchReceipt(VentureMaterialQuote quote,int beforeSeals,int afterSeals,int afterBags)=>
        Valid(quote) && afterSeals>=0 && afterBags>=0 &&
        (long)beforeSeals-afterSeals==(long)quote.Price*quote.Amount && afterBags-quote.Before==quote.Amount;

    internal static bool ExchangePrompt(string prompt,VentureMaterialQuote quote,string singular="",string plural="")
    {
        if(!Valid(quote) || string.IsNullOrWhiteSpace(prompt))return false;
        // Ignore game icons and wrapping. Never strip digits, arbitrary commas
        // or words from the confirmation or match only part of an item name.
        static string Clean(string value)=>string.Join(" ",string.Concat(value.Where(c=>c<'\uE000'||c>'\uF8FF'))
            .Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
        var text=Clean(prompt);
        var total=quote.Amount*quote.Price;
        var grouped=total.ToString("N0",CultureInfo.InvariantCulture);
        var count=quote.Amount.ToString(CultureInfo.InvariantCulture);
        bool Matches(string noun)
        {
            if(string.IsNullOrWhiteSpace(noun))return false;
            var item=Clean(noun);
            if(item.Length==0)return false;
            bool Cost(string cost)
            {
                bool Exact(string what)=>string.Equals(text,$"Exchange {cost} seals for {what}?",StringComparison.OrdinalIgnoreCase);
                return Exact($"{count} {item}") || quote.Amount==1 && (Exact(item) || Exact("a "+item) || Exact("an "+item));
            }
            return Cost(grouped) || total>=1000 &&
                (Cost(total.ToString(CultureInfo.InvariantCulture)) || Cost(grouped.Replace(',',' ')));
        }
        return Matches(quote.Name) || Matches(quote.Amount==1?singular:plural);
    }
}
