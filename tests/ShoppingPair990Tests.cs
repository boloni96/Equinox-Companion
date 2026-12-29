using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;

internal static class ShoppingPair990Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new InvalidOperationException("Paired shopping · " + why);
            checks++;
        }

        const string installation = "11111111111111111111111111111111";
        const string flesh = "Gelato Flesh", ore = "Peacock Ore";
        MarketShoppingBook Open(MarketShoppingState state)
        {
            var book = new MarketShoppingBook();
            book.Connect(state, installation);
            return book;
        }
        MarketShoppingList Project(string id, int count) => new()
        {
            Id = id, Name = "Workshop", Items = [new(flesh, count), new(ore, 20)]
        };
        MarketShoppingBook Migrate() => Open(new() { Lists = [Project("", 357)] });
        int Need(MarketShoppingBook book) => book.Active!.Items.Single(i => i.Name == flesh).Quantity;
        string[] Receipts(ShoppingRequest request) => request.Changes.Select(c => c.OpId).ToArray();
        ShoppingReply Reply(ShoppingRequest request, long revision, params MarketShoppingList[] lists) =>
            new(request.Version, revision, Receipts(request), lists);

        var first = Migrate();
        var second = Migrate();
        var project = first.Active!;
        var id = project.Id;
        var create = first.Request();
        Check(id.Length > 0 && id == second.Active!.Id && create.Changes.Length == 1 &&
            Receipts(create).SequenceEqual(Receipts(second.Request())) &&
            create.Changes[0].Action == "create" && create.Changes[0].ListId == id &&
            create.Changes[0].Items!.SequenceEqual(project.Items),
            "two clients migrating the same installation agree on one list");
        Check(first.Accept(create, Reply(create, 1, Project(id, 357))) &&
            first.Request().Changes.Length == 0 && first.Active == project, "creation receipt keeps the tracked list");
        var duplicate = second.Request();
        Check(second.Accept(duplicate, Reply(duplicate, 1, Project(id, 357))) &&
            second.Lists.Count == 1 && second.Request().Changes.Length == 0, "a duplicate creation converges");
        var unchanged = first.Request();
        Check(first.Accept(unchanged, new(unchanged.Version, unchanged.Revision, [], null)) &&
            first.Active == project && Need(first) == 357, "unchanged poll preserves list and inventory baseline");
        var goddess = Open(new());
        var pull = goddess.Request();
        Check(goddess.Accept(pull, Reply(pull, 1, Project(id, 357))) && goddess.Active?.Id == id &&
            Need(goddess) == 357 && goddess.PendingCount == 0, "a fresh paired client receives a list without echoing it");

        var tracker = new MarketInventoryTracker();
        bool Receive(int total)
        {
            tracker.Begin();
            tracker.Add(1001, total);
            return tracker.Finish(21, first, _ => flesh);
        }
        Check(!Receive(10) && Receive(210) && second.Purchase(second.Active!, flesh, 50),
            "two clients receive items for one project");
        var sent = first.Request();
        var other = second.Request();
        var gain = sent.Changes.Single();
        Check(gain.Action == "gain" && gain.Quantity == 200 && gain.Name == flesh &&
            gain.ListId == id && gain.OpId != other.Changes.Single().OpId &&
            Receipts(sent).SequenceEqual(Receipts(first.Request())), "separate gains have unique, retry-stable IDs");
        Check(!first.Accept(sent, new(sent.Version, 2, [], [Project(id, 157)])) &&
            !first.Accept(sent, new(sent.Version, 2, [gain.OpId, gain.OpId], [Project(id, 157)])) &&
            !first.Accept(sent, new(sent.Version, 2, Receipts(other), [Project(id, 157)])) &&
            !first.Accept(sent, new(sent.Version, 2, Receipts(sent), null)) &&
            first.Request().Revision == sent.Revision && Receipts(first.Request()).SequenceEqual(Receipts(sent)) &&
            Need(first) == 157, "missing, repeated, mismatched or incomplete receipts leave the gain retryable");
        Check(!first.Accept(sent, Reply(sent, 2, Project(id, 157), Project(id, 157))) &&
            !first.Accept(sent, Reply(sent, 2, Project(id, -1))) &&
            Need(first) == 157 && first.Request().Changes.Single().OpId == gain.OpId,
            "invalid lists cannot acknowledge a valid operation");
        Check(Receive(217) && Need(first) == 150, "another seven arrive while an upload is in flight");
        Check(second.Accept(other, Reply(other, 3, Project(id, 107))) && Need(second) == 107 &&
            first.Accept(sent, Reply(sent, 3, Project(id, 107))) && Need(first) == 100 &&
            first.Active == project, "both gains merge and the later seven are replayed once on the same object");
        var later = first.Request();
        Check(later.Changes.Length == 1 && later.Changes[0].Quantity == 7 && later.Changes[0].OpId != gain.OpId,
            "only the unsent gain remains queued");
        Check(first.Accept(later, Reply(later, 4, Project(id, 100))) && Receive(218) && Need(first) == 99,
            "inventory tracking continues across a remote update");

        var state = new MarketShoppingState();
        first.SaveTo(state);
        var restored = Open(JsonSerializer.Deserialize<MarketShoppingState>(JsonSerializer.Serialize(state))!);
        var retry = restored.Request();
        Check(state.Pending.Count == 1 && restored.Active!.Id == id && Need(restored) == 99 &&
            retry.Revision == -1 && Receipts(retry).SequenceEqual(Receipts(first.Request())),
            "a restart keeps IDs, outstanding receipts and progress without subtracting again");
        Check(restored.Accept(retry, Reply(retry, 5, Project(id, 99))) && restored.Request().Changes.Length == 0,
            "an acknowledged retry clears only that gain");

        var original = restored.Active!;
        restored.Add("Other", [new(flesh, 12)]);
        var extra = restored.Active!;
        MarketShoppingList Other() => new() { Id = extra.Id, Name = extra.Name, Items = [new(flesh, 12)] };
        var add = restored.Request();
        restored.Select(original);
        Check(extra.Id != id && restored.Accept(add, Reply(add, 6, Other(), Project(id, 99))) &&
            restored.Active == original && restored.Request().Changes.Length == 0,
            "a remote ordering cannot override a local selection made during upload");
        Check(!restored.UpdateActive([new(flesh, 40), new(ore, 20)]) &&
            !restored.UpdateActive([new(flesh, 40)]), "edit quantity then remove a different row");
        var edits = restored.Request();
        Check(edits.Changes.Length == 2 &&
            edits.Changes.Any(c => c.Action == "set" && c.Name == flesh && c.Quantity == 40) &&
            edits.Changes.Any(c => c.Action == "remove" && c.Name == ore),
            "quantity edits and row removals are distinct from inventory gains");
        var single = new MarketShoppingList { Id = id, Name = original.Name, Items = [new(flesh, 40)] };
        Check(restored.Accept(edits, Reply(edits, 8, Other(), single)) && restored.Active == original &&
            original.Items.Count == 1 && Need(restored) == 40, "the edited selection survives a response");
        Check(restored.Purchase(original, flesh, 40) && restored.Active!.Id == extra.Id,
            "completion advances to the next local list");
        var done = restored.Request();
        Check(restored.Accept(done, Reply(done, 9, Other())) && restored.Lists.Count == 1 &&
            Need(restored) == 12, "completion leaves the unrelated list intact");
        var poll = restored.Request();
        Check(!restored.Accept(poll, Reply(poll, 8, single, Other())) && restored.Lists.Count == 1 &&
            restored.Request().Revision == 9, "a stale response cannot resurrect a completed project");
        Check(restored.UpdateActive([]) && restored.Request().Changes.Single().Action == "delete",
            "explicit list deletion is shared");
        var delete = restored.Request();
        Check(restored.Accept(delete, Reply(delete, 10)) && restored.Active == null &&
            restored.Request().Changes.Length == 0, "an empty shared collection stays empty");
        var stale = goddess.Request();
        Check(goddess.Purchase(goddess.Active!, flesh, 5) && goddess.Accept(stale, Reply(stale, 10)) &&
            goddess.Active == null, "a queued gain cannot restore an already completed remote list");
        var orphan = goddess.Request();
        Check(goddess.Accept(orphan, Reply(orphan, 11)) && goddess.Active == null && goddess.PendingCount == 0,
            "retiring an obsolete operation leaves no phantom list");
        Console.WriteLine($"PASS 990 · {checks} paired shopping checks");
    }
}
