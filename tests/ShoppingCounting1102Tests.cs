using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;

internal static class ShoppingCounting1102Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new InvalidOperationException("Shopping counting · " + why);
            checks++;
        }

        const ulong crafter = 44;
        const uint fire = 2, ore = 5119;
        string Name(uint id) => id == fire ? "Fire Shard" : "Peacock Ore";
        var state = new MarketShoppingState();
        Check(state.CountReceivedItems, "new local client defaults on");
        foreach (string value in new[] { "false", "true" })
        {
            var legacy = "{\"CountInventory\":" + value + "}";
            Check(JsonSerializer.Deserialize<MarketShoppingState>(legacy)!.CountReceivedItems &&
                Newtonsoft.Json.JsonConvert.DeserializeObject<MarketShoppingState>(legacy)!.CountReceivedItems,
                "legacy list-controlled value does not override the new preference");
        }
        var book = new MarketShoppingBook();
        var tracker = new MarketInventoryTracker();
        void Connect(MarketShoppingState settings) => book.Connect(settings, "paired-client");
        MarketShoppingList Incoming(int id) => new()
        {
            Id = id.ToString("x32"), Name = "Kits 1–30",
            Items = [new(Name(fire), 6000), new(Name(ore), 40)]
        };
        int Need(uint id) => book.Active!.Items.Single(x => x.Name == Name(id)).Quantity;
        bool Read(int shards, int ores)
        {
            tracker.Begin();
            tracker.Add(fire, shards);
            tracker.Add(ore, ores);
            return tracker.Finish(crafter, book, Name);
        }
        Connect(state);
        Check(book.Accept(book.Request(), new(1, 1, [], [Incoming(1)])) &&
            book.Active == book.NewestShared && state.CountReceivedItems, "first shared list enabled");
        Check(!Read(0, 100) && Need(ore) == 40, "pre-existing stock not subtracted twice");
        tracker.AccountForWorkshopWithdrawal(crafter, book, fire, 1);
        Check(!Read(1, 100) && Need(fire) == 6000, "one remaining shard already priced");
        tracker.AccountForWorkshopWithdrawal(crafter, book, fire, 5507);
        tracker.AccountForWorkshopWithdrawal(crafter, book, ore, 25);
        Check(!Read(5508, 125) && book.PendingCount == 0, "multiple storage receipts create no shopping gain");
        tracker.AwaitWorkshopWithdrawal(ore);
        tracker.AccountForWorkshopWithdrawal(crafter, book, ore, 10);
        Check(Read(5511, 142) && Need(ore) == 33 && Need(fire) == 5997,
            "credit 7 purchased ore alongside 10 stored ore and 3 new shards");
        Check(book.PendingCount == 2 && book.Request().Changes.Sum(c => c.Quantity) == 10,
            "share only the real increase");
        Check(!Read(5511, 142), "stable inventory never sends twice");
        tracker.AccountForWorkshopWithdrawal(99, book, ore, 5);
        Check(Read(5511, 147) && Need(ore) == 28, "other crafter cannot cancel a purchase");
        Check(!Read(4000, 10), "consumption does not increase Needed");
        Check(Read(4000, 11) && Need(ore) == 27, "new receipt after crafting");
        tracker.AwaitWorkshopWithdrawal(ore);
        Check(Read(4001, 20) && Need(ore) == 27 && Need(fire) == 5996,
            "interruption after bag update only rechecks the uncertain item");
        Check(Read(4001, 22) && Need(ore) == 25, "next purchase after interruption counts");
        tracker.AwaitWorkshopWithdrawal(fire);
        Check(!Read(4001, 22) && Read(4002, 22) && Need(fire) == 5995,
            "canceled withdrawal with no inventory change does not mask the next gain");

        state.CountReceivedItems = false;
        book.SaveTo(state);
        var snapshot = JsonSerializer.Deserialize<MarketShoppingState>(JsonSerializer.Serialize(state))!;
        var saved = Newtonsoft.Json.JsonConvert.DeserializeObject<MarketShoppingState>(
            Newtonsoft.Json.JsonConvert.SerializeObject(snapshot))!;
        Check(!saved.CountReceivedItems && saved.Pending.Count == book.PendingCount,
            "manual opt-out and unacknowledged edits survive save and reload");
        Connect(saved);
        var request = book.Request();
        Check(book.Accept(request, new(1, 2, request.Changes.Select(c => c.OpId).ToArray(), [Incoming(1), Incoming(2)]))
            && !saved.CountReceivedItems && book.Active != book.NewestShared, "sync preserves manual choice");
        book.Add("Another batch", [new(Name(ore), 20)]);
        book.SaveTo(saved);
        Check(!saved.CountReceivedItems && new MarketShoppingState().CountReceivedItems,
            "preference belongs to this pairing");
        saved.CountReceivedItems = true;
        tracker.Reset();
        tracker.AccountForWorkshopWithdrawal(crafter, book, ore, 9);
        Check(!Read(0, 20) && Need(ore) == 20, "resume at current inventory");
        Check(Read(0, 21) && Need(ore) == 19, "next unit counted after enabling");
        Check(!JsonSerializer.Serialize(book.Request()).Contains("CountReceivedItems"),
            "local preference is never sent to Journal");
        Console.WriteLine($"PASS 1102 · {checks} shopping counter checks");
    }
}
