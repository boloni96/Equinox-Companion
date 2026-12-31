namespace EquinoxCompanion;

public sealed record SubmarineSupplies(string FcId,int Ceruleum,int RepairKits,int InventorySpace,int InventoryCapacity);
public sealed record SharedSubmarineSupplies(string CharacterId,DateTimeOffset ObservedAt,SubmarineSupplies Data);
public sealed record SubmarineSupplyView(int? Ceruleum,int? RepairKits,int? InventorySpace,int? InventoryCapacity,DateTimeOffset At,bool Observed);

public static class SubmarineSupplyStatus
{
    public static bool Valid(SubmarineSupplies? s) => s is not null && System.Text.RegularExpressions.Regex.IsMatch(s.FcId??"",@"^[1-9]\d{0,19}$") &&
        s.Ceruleum is >=0 and <=10000000 && s.RepairKits is >=0 and <=10000000 && s.InventoryCapacity is >0 and <=140 && s.InventorySpace>=0 && s.InventorySpace<=s.InventoryCapacity;
    public static SubmarineSupplyView? Select(string fcId,SharedSubmarineSupplies? direct,SharedCachedVoyage? cached)
    {
        if(direct is not null&&direct.Data.FcId==fcId&&Valid(direct.Data))return new(direct.Data.Ceruleum,direct.Data.RepairKits,direct.Data.InventorySpace,direct.Data.InventoryCapacity,direct.ObservedAt,true);
        return cached?.Data.FcId==fcId?new(cached.Data.Ceruleum,cached.Data.RepairKits,cached.Data.InventorySpace,null,cached.ImportedAt,false):null;
    }
    public static string Summary(SubmarineSupplyView? s) => s is null?"Supplies not recorded":$"C.T: {s.Ceruleum?.ToString()??"?"} · R.K: {s.RepairKits?.ToString()??"?"} · i: {s.InventorySpace?.ToString()??"?"}"+(s.InventoryCapacity is {} cap?$"/{cap}":"");
    public static string Freshness(SubmarineSupplyView s,DateTimeOffset now) => s.Observed?
        $"Supplies observed {DisplayTime.Local(s.At)}"+(now-s.At>=TimeSpan.FromHours(24)?" · older reading; log in to refresh":" · last recorded reading"):
        $"Cached supplies imported {DisplayTime.Local(s.At)} · game observation time unknown";
}

public sealed record ChestWithdrawal(string FcId,int Mask,DateTimeOffset At);
public sealed record FleetAccess(bool? Launch = null, int? ChestMask = null, DateTimeOffset? ChestAt = null)
{
    // Certain FCs grant access bits for tabs which the chest does not yet
    // display. Only a finished survey can distinguish these from unread tabs.
    public int Unavailable {get;init;}
    public DateTimeOffset? SurveyedAt {get;init;}
    public FleetAccess WithRights(int mask,DateTimeOffset at) => this with{
        ChestMask=mask,ChestAt=at,Unavailable=mask==ChestMask?Unavailable:0,
        SurveyedAt=mask==ChestMask?SurveyedAt:null};
    // Legacy local masks have no timestamp and cannot establish current permissions.
    public FleetAccess ForDisplay(string fc,ChestWithdrawal? shared)
    {
        var local=ChestAt.HasValue && ChestMask is >=0 and <=31;
        if(shared is {Mask:>=0 and <=31} && shared.FcId==fc && (!local||shared.At>=ChestAt!.Value))
            return WithRights(shared.Mask,shared.At);
        return local?this:this with{ChestMask=null,ChestAt=null};
    }
}

public sealed record FleetChestPage(DateTimeOffset At, int Tanks, int Kits)
{
    // One item ID per part. An empty array is observed empty, null is unknown.
    public uint[]? Parts {get;init;}
    // Null on older surveys. Never infer that an unclassified part is tradable.
    public uint[]? BoundParts {get;init;}
    public DateTimeOffset? PartsPending {get;init;}
    // Older local records tracked components only. Missing credits are unknown.
    public int? DiveCredits {get;init;}
    public static FleetChestPage From(DateTimeOffset at, StorageStack[] stacks) =>
        new(at, stacks.Where(s => s.ItemId == 10155).Sum(s => s.Quantity),
                stacks.Where(s => s.ItemId == 10373).Sum(s => s.Quantity)){
            DiveCredits=stacks.Where(s=>!s.Hq && s.ItemId==22317).Sum(s=>s.Quantity)
        };
}

public readonly record struct FleetChestStockView(int Pages, int Tanks, int Kits, int UsableTanks, int UsableKits, DateTimeOffset Oldest)
{
    public bool Unverified { get; init; }
    public FleetChestStockView Add(FleetChestPage page, int tab, int? withdrawalMask)
    {
        bool usable = withdrawalMask is not int mask || (mask & (1 << tab)) != 0;
        return new(Pages + 1, Tanks + page.Tanks, Kits + page.Kits,
            UsableTanks + (usable ? page.Tanks : 0), UsableKits + (usable ? page.Kits : 0),
            Pages == 0 || page.At < Oldest ? page.At : Oldest){Unverified=withdrawalMask==null};
    }

    public string Summary => Pages == 0 ? "C.T (FC): ? · R.K (FC): ?" : $"C.T (FC): {Tanks:N0} · R.K (FC): {Kits:N0}";
    public string Hover => Summary + (Pages == 0 ? " · no recorded tabs" : $" · {Pages}/5 tabs recorded")
        + (Pages==0?"":Unverified?"\nWithdrawal unverified · open the chest as this character to check access":
           $"\nWithdrawable: {UsableTanks:N0} tanks · {UsableKits:N0} kits");
}

public static class VoyageBudget
{
    public static int Count(IReadOnlyList<(int Fuel, int Repair)> costs, int fuel, int kits, int interval)
        => Count(costs.Select(c => new VesselBudget(c.Fuel, [new(c.Repair, interval, 0)])).ToArray(), fuel, kits);

    // Rotate in roster order. Each component has its own first repair and cycle.
    public static int Count(IReadOnlyList<VesselBudget> costs, int fuel, int kits)
    {
        if (costs.Count == 0 || fuel < 0 || kits < 0 || costs.Any(c => c.Fuel <= 0 || c.Parts.Length == 0 ||
            c.Parts.Any(p => p.Kits <= 0 || p.Interval < 1 || p.Remaining < 0))) return 0;
        int low = 0, high = fuel / costs.Min(c => c.Fuel);
        while (low < high)
        {
            int count = low + (int)(((long)high - low + 1) / 2);
            long tanks = 0, repairs = 0;
            for (int i = 0; i < costs.Count; i++)
            {
                long voyages = count / costs.Count + (i < count % costs.Count ? 1 : 0);
                tanks += voyages * costs[i].Fuel;
                foreach (var part in costs[i].Parts) repairs += part.Cost(voyages);
            }
            if (tanks <= fuel && repairs <= kits) low = count;
            else high = count - 1;
        }
        return low;
    }
}
