using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private void RefreshFleetBudget(DateTimeOffset now)
    {
        nextFleetUnlockRead = default;
        voyageBudgetText.Clear();
        ObserveSafely("voyage budget", () => ObserveActivities(now));
    }

    private SubmarineDisplayIndex? budgetIndex;
    private readonly Dictionary<string,uint[]> budgetRoutes = new();
    private readonly Dictionary<string,(DateTimeOffset Until,(string Text,string Tip) Budget)> voyageBudgetText = new();

    private static string RepairEstimate(PartService[] parts)
    {
        var known = parts.Where(p => p.Samples > 0).ToArray();
        if (known.Length == 0) return "Learning · awaiting a measured voyage";
        int min = known.Min(p => p.Interval), max = known.Max(p => p.Interval);
        string range = min == max ? $"{min}" : $"{min}–{max}";
        return $"{range} {(max == 1 ? "voyage" : "voyages")} per part from full" +
            (known.Length < 4 ? $" · learning {4 - known.Length} more" : "");
    }

    private static string RepairDetail(PartService[] parts)
    {
        string[] names = ["Hull", "Stern", "Bow", "Bridge"];
        return string.Join("\n", parts.Select((p, i) => p.Samples == 0
            ? $"{names[i]} · learning · budget one repair per voyage"
            : $"{names[i]} · {p.Interval} from full · " +
              (p.Remaining is int left ? $"{left} more launches before repair" : "condition unverified") +
              $" · {p.Samples} measured {(p.Samples == 1 ? "voyage" : "voyages")}"));
    }

    private void DrawCharacterVoyageBudget(SharedCharacter character, SubmarineDisplayIndex index, SubmarineSupplyView? bags,
        SharedVoyage? observed, SharedCachedVoyage? cache)
    {
        if (!ReferenceEquals(budgetIndex, index))
        {
            voyageBudgetText.Clear();
            budgetIndex = index;
        }
        var now = DateTimeOffset.UtcNow;
        if (!voyageBudgetText.TryGetValue(character.Id, out var summary) || now >= summary.Until)
        {
            summary = (now.AddSeconds(2), CharacterVoyageBudget(character, index, bags, observed, cache));
            voyageBudgetText[character.Id] = summary;
        }
        ImGui.TextWrapped(summary.Budget.Text);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(summary.Budget.Tip);
    }

    private FleetChestStockView FleetChestStock(SharedCharacter character, SubmarineDisplayIndex index, FleetAccess access)
    {
        FleetChestStockView stock = default;
        if (character.FcMember == false || string.IsNullOrEmpty(character.FcId)) return stock;
        for (int tab = 0; tab < 5; tab++)
        {
            string key = $"fc:{character.FcId}:{20000 + tab}";
            var local = config.FleetChestPages.GetValueOrDefault(key);
            var shared = index.ChestPages.GetValueOrDefault(key);
            var page = local == null || shared != null && shared.At > local.At ? shared : local;
            if (page != null) stock = stock.Add(page, tab, access.ChestMask);
        }
        return stock;
    }

    private (string Text,string Tip) CharacterVoyageBudget(SharedCharacter character, SubmarineDisplayIndex index, SubmarineSupplyView? bags,
        SharedVoyage? observed, SharedCachedVoyage? cache)
    {
        var access = DisplayFleetAccess(character);
        var stock = FleetChestStock(character, index, access);
        int tanks = stock.UsableTanks, kits = stock.UsableKits;
        string chest = stock.Summary;
        string coverage = stock.Pages == 0 ? "Open the FC chest item tabs to record supplies." :
            $"Shared FC chest · {stock.Pages}/5 item tabs recorded · oldest {DisplayTime.Local(stock.Oldest)}";
        string launch = access.Launch switch { true => "confirmed", false => "last action unavailable", _ => "unverified" };
        chest += "\nLaunch: " + launch + " · FC withdrawal: " + (access.ChestMask is int rights
            ? (rights == 0 ? "none" : string.Join(",", Enumerable.Range(0,5).Where(i => (rights & (1 << i)) != 0).Select(i => i+1))) : "?");
        coverage += $"\nLaunch: {launch}. Chest withdrawals: " + (access.ChestMask is int bits
            ? (bits == 0 ? "none" : "tabs " + string.Join(", ", Enumerable.Range(0,5).Where(i => (bits & (1 << i)) != 0).Select(i => i+1)))
            : "unverified · forecast assumes access to recorded tabs");
        (string, string) Pending(string why,string? shortReason=null) => (chest + "\nEstimate pending · "+(shortReason??why), coverage + "\n" + why);
        var costs = new List<VesselBudget>();
        var assumptions = new List<string>();
        var names = (observed?.Submarines.Select(s => s.Name) ?? []).Union(cache?.Data.Submarines.Select(s => s.Name) ?? []);
        var remote=config.SharedRoster?.Voyages?.FirstOrDefault(v=>v.FcId==character.FcId)?.UnlockedSectors;
        var recorded=(config.FleetUnlockedSectors.GetValueOrDefault(character.FcId)??[])
            .Concat((remote??[]).Where(id=>id is >0 and <=255).Select(id=>(byte)id)).ToArray();
        var visited=(observed?.FcId==character.FcId ? observed.Submarines.SelectMany(s=>s.Route.Select(id=>(int)id)) : Enumerable.Empty<int>())
            .Concat(cache?.Data.FcId==character.FcId ? cache.Data.Submarines.SelectMany(s=>s.Route) : Enumerable.Empty<int>());
        var unlocked=SubmarineVoyagePolicy.ForecastSectors(recorded,visited);
        var slots = observed?.Slots ?? cache?.Data.Slots;
        byte milestone = slots is >= 1 and <= 3 ? SubmarineVoyagePolicy.SlotSectors[slots.Value - 1] : (byte)0;
        bool partialMap=!recorded.Any(id=>id>0);
        if(partialMap) assumptions.Add("FC map unrecorded. Estimate uses the two starting sectors and any stops recorded on this FC’s voyages.");
        var handoffRoster=Handoff(character.FcId)!=null && GetFleetView() is {} snapshot ? RosterSubs(snapshot) : null;
        foreach (var name in names)
        {
            var mode = handoffRoster?.FirstOrDefault(s=>s.Row.Fc==character.FcId && s.Row.Name==name)?.Effective??Order(character.FcId,name);
            if (mode == "Off") continue;
            var live = observed?.Submarines.FirstOrDefault(s => s.Name == name);
            var imported = cache?.Data.Submarines.FirstOrDefault(s => s.Name == name);
            int rank = live?.Rank ?? imported?.Rank ?? 0;
            var parts = live?.Parts ?? imported?.PartItems.Select(id => (ushort)(id > 0 ?
                DataManager.GetExcelSheet<Item>().GetRowOrDefault((uint)id)?.AdditionalData.RowId ?? 0u : 0u)).ToArray();
            if (rank <= 0 || parts?.Length != 4 || parts.Any(id => id == 0 || !DataManager.GetExcelSheet<SubmarinePart>().TryGetRow(id, out _)))
                return Pending($"Record {name}’s rank and equipped parts for {mode}.");
            uint[] route;
            if (mode == "Redeploy")
            {
                route = live?.Route.Where(p => p != 0).Select(p => (uint)p).ToArray()
                    ?? imported?.Route.Where(p => p > 0).Select(p => (uint)p).ToArray() ?? [];
                if (route.Length == 0) return Pending($"{name} · Redeploy needs a previous route.");
            }
            else
            {
                var plan = ResolveVoyagePlan(mode);
                if (bags?.Ceruleum is not int bagFuel) return Pending("Character inventory has not been recorded.");
                int available = bagFuel + tanks;
                var key = $"{partialMap}/{milestone}/{mode}/{rank}/{string.Join(",",parts)}/{string.Join(",",plan)}/{Convert.ToHexString(unlocked)}/{available}";
                if (!budgetRoutes.TryGetValue(key, out var forecast))
                {
                    var stats = FleetStats((uint)rank, parts);
                    var sectors = unlocked.ToHashSet();
                    if (mode is "Level up" or "Level up + unlock")
                        forecast = SuggestFleetRoute(BuildFleetSuggestions((uint)rank, mode, sectors.Contains, milestone, parts), stats.Speed, stats.Range, available,!partialMap && mode=="Level up + unlock");
                    else
                        forecast = plan.Length is >= 1 and <= 5 && AvailableRoute(plan, rank, sectors.Contains)
                            ? OrderFleetRoute(plan, stats.Speed, stats.Range) : [];
                    if (budgetRoutes.Count >= 256) budgetRoutes.Clear();
                    budgetRoutes[key] = forecast;
                }
                route = forecast;
                if (route.Length == 0 && available == 0) return (chest + "\nEst. voyages: 0 · no recorded tanks", coverage);
                if (route.Length == 0) return Pending($"{name} · {mode}: no feasible route with the recorded build, sectors and fuel.");
            }
            int fuel = 0;
            var repair = new int[4];
            foreach (uint id in route)
            {
                var cost = DataManager.GetExcelSheet<SubmarineExploration>().GetRowOrDefault(id)?.CeruleumTankReq ?? 0;
                if (cost <= 0) return Pending($"Unknown sector cost for {name}.");
                fuel += cost;
            }
            for (int i = 0; i < parts.Length; i++)
            {
                var cost = DataManager.GetExcelSheet<SubmarinePart>().GetRowOrDefault(parts[i])?.RepairMaterials ?? 0;
                if (cost <= 0) return Pending($"Unknown repair cost for {name}.");
                repair[i] = cost;
            }
            var services = config.FleetWear.Forecast(character.FcId, live?.Slot ?? -1,
                live?.RegisterTime ?? 0, parts, route, live?.ReturnTime ?? 0, repair);
            costs.Add(new(fuel, services));
            if(mode=="Level up + unlock")
            {
                if(!route.Any(id=>SubmarineVoyagePolicy.CurrentUnlockTargets(id,(uint)rank,b=>unlocked.Contains(b),child=>Sector(child).RankReq).Any()))
                {
                    mode=$"Leveling at rank {rank}";
                    var later=unlocked.SelectMany(id=>SubmarineVoyagePolicy.DiscoveryChildren(id)).Distinct()
                        .Where(id=>!unlocked.Contains((byte)id)).Select(Sector).Where(s=>s.RankReq>rank)
                        .OrderBy(s=>s.RankReq).ThenBy(s=>s.RowId).FirstOrDefault();
                    if(later.RowId!=0) mode+=$" · {later.Location} needs rank {later.RankReq} to visit";
                }
                else if(partialMap) mode="Leveling estimate · FC map unrecorded";
            }
            assumptions.Add($"{name} · {mode} · {string.Join(" → ", route.Select(id => Sector(id).Location.ToString()))} · {fuel} C.T");
            assumptions.Add(RepairEstimate(services) + "\n" + RepairDetail(services));

        }
        if (costs.Count == 0) return Pending("Select a voyage mode for a submarine to estimate launches.");
        if (bags?.Ceruleum is not int carriedFuel || bags.RepairKits is not int carriedKits)
            return Pending("Character inventory has not been recorded.");
        var count = VoyageBudget.Count(costs, carriedFuel + tanks, carriedKits + kits);
        int learned = costs.Count(c => c.Parts.All(p => p.Samples > 0));
        string progress = learned == costs.Count ? " · measured wear" : $" · wear learned {learned}/{costs.Count}";
        string basis = stock.Pages == 0 ? " · bags only" : stock.Pages < 5 ? $" · {stock.Pages}/5 FC tabs" : "";
        return (chest + $"\nEst. voyages: {count:N0}{basis}{(partialMap?" · partial map":"")}{progress}",
            coverage + $"\nBags + recorded FC tabs: {carriedFuel+tanks:N0} ceruleum tanks and {carriedKits+kits:N0} repair kits."
            + $"\n{costs.Count} launches per round use {costs.Sum(c => c.Fuel)} tanks. Repairs are estimated separately for each part.\n" +
            string.Join("\n", assumptions) + "\nProjection repeats these routes at current ranks and unlocks.");
    }
}
