using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class LinkedPlans1083Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        var checks = 0;
        void Check(bool success, string reason)
        {
            if (!success) throw new InvalidOperationException("Linked plans · " + reason);
            checks++;
        }

        var index = new LinkedPlanIndex();
        string viewer = PlanLibrary.Hash("viewer"), sir = PlanLibrary.Hash("sir"), goddess = PlanLibrary.Hash("goddess");
        string id = Guid.NewGuid().ToString("N");
        var local = new RetrievalPreset("Ore", [new(1, "Ore", 20)], PlanId: id, DestinationRetainer: 123);
        var payload = OrganizerPlanTemplate.Encode(local);
        var remote = OrganizerPlanTemplate.Decode(payload, new Dictionary<uint, string> { [1] = "Ore" },
            new Dictionary<uint, RetrievalRecipe[]>(), _ => false);
        var source = new LibraryEntry(sir, "plan", id, "Ore", "Sir", PlanLibrary.Hash(payload), 1);
        var other = source with { Owner = goddess, Author = "Goddess" };
        var own = source with { Owner = viewer };
        index.Update([own, source with { Kind = "queue" }, source, source with { Kind = "shop" }, other], viewer);
        Check(index.Rows.Length == 2 && index.Find(viewer + "/" + id) == null, "exclude local, workshop and shopping");
        var first = index.Find(sir + "/" + id)!;
        var second = index.Find(goddess + "/" + id)!;
        Check(index.Needed(null, null, []) == null && index.Needed(null, null, [first.Key]) == first.Read &&
              index.Needed(second.Key, null, [first.Key]) == second.Read, "lazy reads prioritize a direct choice");
        Check(index.LocalLabel("Ore")=="Ore · local" && index.LocalLabel("Wood")=="Wood", "distinguish existing copies in the same list");
        Check(first.Label == "Ore · Sir" && second.Label == "Ore · Goddess" && first.Key != second.Key,
            "same name and ID from two publishers");
        Check(index.Find(id) == null && first.Plan == null && first.Error == "", "no local name or ID fallback");
        Check(!index.Resolve(first.Read with { Kind = "queue" }, remote, "") &&
              !index.Resolve(first.Read with { Owner = viewer }, remote, "") &&
              !index.Resolve(first.Read with { Id = Guid.NewGuid().ToString("N") }, remote, ""), "reject unrelated responses");
        Check(index.Resolve(first.Read, remote, "") && ReferenceEquals(first.Plan, remote) && second.Plan == null,
            "read affects only selected publisher");
        Check(first.Plan!.PlanId == "" && first.Plan.DestinationRetainer == 0 && local.PlanId == id &&
              local.DestinationRetainer == 123 && !ReferenceEquals(first.Plan.Items, local.Items), "no local bindings or mutation");
        Check(index.Needed(first.Key, null, [second.Key]) == second.Read, "skip already cached plans");
        Check(index.Resolve(second.Read, null, "Unavailable") && second.Error == "Unavailable" && second.Plan == null,
            "separate fetch failure");

        Check(index.Needed(second.Key, null, [second.Key]) == null, "no retry loop on invalid payload");
        var selection = new LinkedPlanSelection(first.Key, first.Read.Hash, first.Label);
        var renamed = source with { Name = "Ore reserve", Author = "Haven", Updated = 2 };
        index.Update([other, renamed], viewer);
        var refreshed = index.Find(selection.Key)!;
        Check(refreshed.Entry == renamed && refreshed.Label == "Ore reserve · Haven" && ReferenceEquals(refreshed.Plan, remote),
            "metadata refresh keeps matching payload");
        Check(index.Resolve(second.Read, remote, "") && index.Find(second.Key)!.Error == "", "retry clears error");

        var replacement = remote with { Name = "New recipe", Items = [new(1, "Ore", 50)] };
        var changed = renamed with { Name = replacement.Name, Hash = PlanLibrary.Hash(OrganizerPlanTemplate.Encode(replacement)), Updated = 3 };
        index.Update([changed], viewer);
        var pending = index.Rows.Single();
        Check(index.Find(second.Key) == null && !index.Resolve(second.Read, remote, ""), "deleted plan rejects late response");
        Check(index.Needed(null, selection, []) == pending.Read, "follow selected plan edit without reselecting");
        Check(pending.Key == selection.Key && pending.Read.Hash != selection.Hash && selection.Label == "Ore · Sir" &&
              pending.Plan == null && pending.Error == "", "new content invalidates cached plan only");
        Check(!index.Resolve(first.Read, remote, "") && !index.Resolve(first.Read, null, "Old failure") &&
              pending.Plan == null && pending.Error == "", "ignore stale success and failure");
        Check(index.Resolve(pending.Read, replacement, "") && !index.Resolve(first.Read, remote, "") &&
              ReferenceEquals(pending.Plan, replacement) && local.Items[0].Quantity == 20, "no stale overwrite");
        index.Update([changed, other], sir);
        Check(index.Find(first.Key) == null && index.Rows.Single().Plan == null, "changed viewer and re-added plan");
        index.Clear();
        Check(index.LocalLabel("Ore")=="Ore", "reset local display labels");
        Check(index.Rows.Length == 0 && index.Find(second.Key) == null && !index.Resolve(second.Read, remote, ""),
            "pairing reset removes all cached entries");
        Console.WriteLine($"Linked Organizer plans · {checks} checks passed");
    }
}
