using EquinoxCompanion;
using System.Runtime.CompilerServices;

internal static class SubmarineVoyageTests
{
    [ModuleInitializer]
    internal static void CheckDispatch()
    {
        const string repair = "Use your last repair kit to repair your vessel’s hull?";
        if (!SubmarineVoyagePolicy.MatchesRepairPrompt("  " + repair, repair)
            || SubmarineVoyagePolicy.MatchesRepairPrompt(repair.Replace("hull", "stern"), repair)
            || SubmarineVoyagePolicy.MatchesRepairPrompt("Leave the workshop?", repair)
            || SubmarineVoyagePolicy.MatchesRepairPrompt("", ""))
            throw new Exception("Confirm only the exact pending component repair.");

        if (SubmarineVoyagePolicy.RepairFunding(2, 1) != RepairBudget.Insufficient
            || SubmarineVoyagePolicy.RepairFunding(2, 2) != RepairBudget.Funded
            || SubmarineVoyagePolicy.RepairFunding(0, 5) != RepairBudget.Unknown)
            throw new Exception("Check the selected part's repair cost before spending the kits.");

        var frontier = SubmarineVoyagePolicy.DiscoveryParents(id => id is 1 or 2 or 3);
        if (!frontier.SetEquals(new uint[] { 2, 3 }) || SubmarineVoyagePolicy.DiscoveryParents(_ => true).Count != 0)
            throw new Exception("Discovery routes must target accessible parents of still-locked sectors.");

        if (SubmarineVoyagePolicy.Ready(0, 0, 100) || SubmarineVoyagePolicy.Ready(1, 101, 100)
            || !SubmarineVoyagePolicy.Ready(1, 100, 100) || !SubmarineVoyagePolicy.Ready(1, 0, 100))
            throw new Exception("Voyage readiness must require a registered, available vessel.");

        if (!SubmarineVoyagePolicy.Fits(" 3 / 3 ") || SubmarineVoyagePolicy.Fits("4/3")
            || SubmarineVoyagePolicy.Fits("0/3") || SubmarineVoyagePolicy.Fits("Loading…"))
            throw new Exception("Departure requires positive, readable fuel and range within budget.");
    }
}
