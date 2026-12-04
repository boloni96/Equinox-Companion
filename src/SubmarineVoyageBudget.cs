using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private readonly Dictionary<string,(DateTimeOffset Until,string Text)> voyageBudgetText = new();
    private void DrawCharacterVoyageBudget(SharedCharacter character, SubmarineDisplayIndex index, SubmarineSupplyView? bags,
        SharedVoyage? observed, SharedCachedVoyage? cache)
    {
        var now = DateTimeOffset.UtcNow;
        if (!voyageBudgetText.TryGetValue(character.Id, out var summary) || now >= summary.Until)
        {
            summary = (now.AddSeconds(2), CharacterVoyageBudget(character, index, bags, observed, cache));
            voyageBudgetText[character.Id] = summary;
        }
        ImGui.TextWrapped(summary.Text);
    }

    private string CharacterVoyageBudget(SharedCharacter character, SubmarineDisplayIndex index, SubmarineSupplyView? bags,
        SharedVoyage? observed, SharedCachedVoyage? cache)
    {
        var pages = new List<FleetChestPage>();
        for (int tab = 20000; tab < 20005; tab++)
        {
            string key = $"fc:{character.FcId}:{tab}";
            var saved = config.FleetChestPages.GetValueOrDefault(key);
            var historical = index.ChestPages.GetValueOrDefault(key);
            var page = saved == null || historical != null && historical.At > saved.At ? historical : saved;
            if (page != null) pages.Add(page);
        }
        int tanks = pages.Sum(p => p.Tanks), kits = pages.Sum(p => p.Kits);
        string chest = pages.Count == 0 ? "FC chest unrecorded · open its item tabs to count supplies" :
            $"Shared FC chest · {tanks:N0} tanks · {kits:N0} kits · {pages.Count}/5 item tabs recorded · oldest {DisplayTime.Local(pages.Min(p => p.At))}";
        var costs = new List<(int Fuel,int Repair)>();
        var names = (observed?.Submarines.Select(s => s.Name) ?? []).Union(cache?.Data.Submarines.Select(s => s.Name) ?? []);
        foreach (var name in names)
        {
            var mode = Order(character.FcId, name);
            if (mode == "Off") continue;
            var live = observed?.Submarines.FirstOrDefault(s => s.Name == name);
            var imported = cache?.Data.Submarines.FirstOrDefault(s => s.Name == name);
            var route = ResolveVoyagePlan(mode);
            if (route.Length == 0 && mode is ("Redeploy" or "Level up" or "Level up + unlock"))
                route = live?.Route.Where(p => p != 0).Select(p => (uint)p).ToArray()
                    ?? imported?.Route.Where(p => p > 0).Select(p => (uint)p).ToArray() ?? [];
            var parts = live?.Parts.Select(p => (uint)p).ToArray() ?? imported?.PartItems.Select(id =>
                id > 0 ? DataManager.GetExcelSheet<Item>().GetRowOrDefault((uint)id)?.AdditionalData.RowId ?? 0u : 0u).ToArray();
            if (route.Length == 0 || parts?.Length != 4)
                return chest + $"\nEstimate pending · record {name}’s route and equipped parts.";
            int fuel = 0, repair = 0;
            foreach (uint id in route)
            {
                var cost = DataManager.GetExcelSheet<SubmarineExploration>().GetRowOrDefault(id)?.CeruleumTankReq ?? 0;
                if (cost <= 0) return chest + $"\nEstimate pending · unknown sector cost for {name}.";
                fuel += cost;
            }
            foreach (uint id in parts)
            {
                var cost = DataManager.GetExcelSheet<SubmarinePart>().GetRowOrDefault(id)?.RepairMaterials ?? 0;
                if (cost <= 0) return chest + $"\nEstimate pending · unknown repair cost for {name}.";
                repair += cost;
            }
            costs.Add((fuel, repair));
        }
        if (costs.Count == 0) return chest + "\nSelect a voyage mode for a submarine to estimate launches.";
        if (bags?.Ceruleum is not int carriedFuel || bags.RepairKits is not int carriedKits)
            return chest + "\nVoyage estimate pending · character inventory unrecorded.";
        var interval = Math.Clamp(config.FleetVoyagesPerRepair, 1, 100);
        var count = VoyageBudget.Count(costs, carriedFuel + tanks, carriedKits + kits, interval);
        return chest + $"\nEstimated voyages: {count:N0} individual launches · {carriedFuel+tanks:N0} tanks and {carriedKits+kits:N0} kits recorded in total."
            + $"\nPer fleet round: {costs.Sum(c => c.Fuel)} tanks for {costs.Count} launches. Budget {costs.Sum(c => c.Repair)} kits per {interval} round(s) for full repairs.";
    }
}
