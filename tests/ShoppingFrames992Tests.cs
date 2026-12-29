using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class ShoppingFrames992Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new InvalidOperationException("Shopping frames · " + why);
            checks++;
        }

        // Synthetic mapping for the twenty English game-data rows. The four
        // real names and amounts reproduce the mixed FC workshop shopping list.
        string[] names = ["Coelacanth-class Bridge Frame", "Shark-class Stern Frame",
            "Unkiu-class Bow Frame", "Whale-class Pressure Hull Frame"];
        string Lookup(uint id) => id is >= 26508 and < 26512 ? names[(int)id - 26508] : $"Fixture frame {id}";
        var ids = Enumerable.Range(26508, 20).Select(i => (uint)i).ToArray();
        Check(ids.All(WorkshopFrames.IsFrame) && !WorkshopFrames.IsFrame(26507) &&
            !WorkshopFrames.IsFrame(26528), "identify just the twenty frame tokens");
        var wing = new MarketShoppingRequest("Wyvern Wing", 175);
        var plan = new PreparationPlan([], [], [], [
            new(ids[0], names[0], 6), new(ids[1], names[1], 6), new(ids[2], names[2], 8),
            new(9001, wing.Name, wing.Quantity), new(ids[3], names[3], 8)]);
        var mixed = plan.Missing.Select(i => new MarketShoppingRequest(i.Name, i.Quantity)).ToArray();
        var all = MarketShopping.MissingMaterials(plan);
        var visited = new List<uint>();
        var buy = MarketShopping.MissingMaterials(plan, id => { visited.Add(id); return false; });
        Check(all.SequenceEqual([wing]) && buy.SequenceEqual([wing]) && visited.SequenceEqual([9001u]),
            "both shopping modes retain 175 Wyvern Wing and skip frame gatherability checks");
        Check(plan.Missing.Length == 5 && plan.Missing.Sum(i => i.Quantity) == 203,
            "the original workshop still requires all 28 frames");
        var framesOnly = plan with { Missing = ids.Select(id => new RetrievalEntry(id, Lookup(id), 1)).ToArray() };
        Check(MarketShopping.MissingMaterials(framesOnly).Length == 0 &&
            MarketShopping.MissingMaterials(framesOnly, _ => false).Length == 0, "frames alone are not a shortage to shop for");

        const string main = "11111111111111111111111111111111", other = "22222222222222222222222222222222";
        MarketShoppingList Project(string id, params MarketShoppingRequest[] rows) => new()
            { Id = id, Name = "Main · Non-gatherable only", Items = [.. rows] };
        MarketShoppingBook Open(MarketShoppingState state)
        {
            var book = new MarketShoppingBook();
            book.UseFrameNames(Lookup);
            book.Connect(state, "test-installation");
            return book;
        }
        var local = Open(new());
        Check(ids.All(id => local.IsFrameName(Lookup(id))) && local.IsFrameName("  SHARK-class stern frame  ") &&
            !local.IsFrameName("Shark-class Stern") && !local.IsFrameName("Picture Frame") &&
            !local.IsFrameName("Replica " + names[0]), "match game-data names without hiding unrelated frames or parts");
        local.Add("Shopping", mixed);
        Check(local.Active!.Items.SequenceEqual([wing]) && local.Request().Changes.Single().Items!.SequenceEqual([wing]),
            "the paired creation includes only the real shopping request");

        var paste = string.Join("\n", mixed.Select(i => $"{i.Quantity}x {i.Name}"));
        var shopping = MarketShopping.Parse(paste, local.IsFrameName);
        Check(shopping.Errors.Length == 0 && shopping.Items.SequenceEqual([wing]) &&
            MarketShopping.Parse(paste).Items.SequenceEqual(mixed), "Organizer import keeps frames while shopping import skips them");
        Check(MarketShopping.Parse($"6x {names[1]}", local.IsFrameName).Errors.Length != 0,
            "a frame-only shopping paste cannot create an empty list");
        var fullPaste = $"6x {names[1]}\n" + string.Join("\n", Enumerable.Range(1, MarketShopping.MaxItems).Select(i => $"1x Item {i}"));
        var full = MarketShopping.Parse(fullPaste, local.IsFrameName);
        Check(full.Errors.Length == 0 && full.Items.Length == MarketShopping.MaxItems, "excluded rows do not consume list capacity");

        var saved = Open(new() { Lists = [Project(main, mixed)] });
        var cleanup = saved.Request();
        Check(saved.Active!.Id == main && saved.Active.Items.SequenceEqual([wing]) &&
            cleanup.Changes.Length == 4 && cleanup.Changes.All(c => c.ListId == main && c.Action == "remove") &&
            names.ToHashSet().SetEquals(cleanup.Changes.Select(c => c.Name)), "clean existing shared rows without replacing the list");
        var persisted = new MarketShoppingState();
        saved.SaveTo(persisted);
        var retry = Open(persisted);
        var resent = retry.Request();
        Check(resent.Changes.SequenceEqual(cleanup.Changes), "a restart retries the same frame removals");
        Check(retry.Accept(resent, new(1, 10, resent.Changes.Select(c => c.OpId).ToArray(), [Project(main, wing)])) &&
            retry.PendingCount == 0 && retry.Active!.Items.SequenceEqual([wing]), "confirmed cleanup leaves no echo");

        var remote = Open(new());
        var pull = remote.Request();
        Check(remote.Accept(pull, new(1, 20, [], [Project(main, mixed), Project(other, mixed[0], wing with { Quantity = 0 })])) &&
            remote.Lists.Count == 1 && remote.Active!.Id == main && remote.Active.Items.SequenceEqual([wing]),
            "a paired client discards a list whose only unfinished row was a frame");
        Check(remote.PendingCount > 0 && remote.Request().Changes.All(c => c.Action == "remove" && remote.IsFrameName(c.Name)),
            "remote cleanup never marks real items purchased or deletes another shopper's list");

        // More than 32 row removals require two uploads. A snapshot between them
        // still contains the second batch, which is already queued locally.
        var rows = ids.Select(id => new MarketShoppingRequest(Lookup(id), 1)).Append(wing).ToArray();
        var batch = Open(new() { Lists = [Project(main, rows), Project(other, rows)] });
        var sent = batch.Request();
        MarketShoppingList AfterFirst(string id) => Project(id, rows.Where(row =>
            !sent.Changes.Any(c => c.ListId == id && c.Name == row.Name)).ToArray());
        Check(sent.Changes.Length == 32 && batch.Accept(sent, new(1, 42, sent.Changes.Select(c => c.OpId).ToArray(),
            [AfterFirst(main), AfterFirst(other)])) && batch.PendingCount == 8 &&
            batch.Lists.Count == 2 && batch.Lists.All(x => x.Items.SequenceEqual([wing])),
            "replaying unsent removals prevents stale rows and duplicate cleanup");
        Console.WriteLine($"PASS 992 · {checks} shopping frame checks");
    }
}
