using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class ShoppingInventory989Tests
{
    [ModuleInitializer]
    internal static void Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok) throw new InvalidOperationException("Shopping inventory · " + why);
            checks++;
        }

        const uint flesh = 1001, ore = 1002, fire = 8;
        string Name(uint item) => item switch
        {
            flesh => "Gelato Flesh", ore => "Peacock Ore", fire => "Fire Crystal", _ => "Unlisted item"
        };
        int Need(MarketShoppingList list, uint id) => list.Items.Single(x => x.Name == Name(id)).Quantity;
        var book = new MarketShoppingBook();
        var tracker = new MarketInventoryTracker();
        ulong character = 11;
        bool Sample(params (uint Item, int Quantity)[] slots)
        {
            tracker.Begin();
            foreach (var slot in slots) tracker.Add(slot.Item, slot.Quantity);
            return tracker.Finish(character, book, Name);
        }

        book.Add("Another project", [new(Name(flesh), 15), new(Name(ore), 50)]);
        var other = book.Active!;
        book.Add("Main", [new(Name(flesh), 357), new(Name(fire), 20)]);
        var main = book.Active!;
        Check(!Sample((flesh, 25), (fire, 100)) && Need(main, flesh) == 357 && Need(main, fire) == 20,
            "existing stock was already deducted when creating the shopping list");
        Check(Sample((flesh, 25), (flesh, 200), (fire, 100)) && Need(main, flesh) == 157,
            "a trade for 200 leaves 157 Gelato Flesh");
        Check(!Sample((flesh, 225), (fire, 100)) &&
            !Sample((fire, 100), (flesh, 125), (flesh, 100), (flesh, -1), (fire, 0)) &&
            Need(main, flesh) == 157, "merging, moving and splitting stacks do not count as gains");
        Check(!Sample((flesh, 225), (fire, 100), (ore, 4), (9999, 20)) && Need(other, ore) == 50,
            "an unrelated gain cannot affect a parked list");
        Check(Sample((flesh, 245), (fire, 100), (ore, 4)) && Need(main, flesh) == 137,
            "vendor purchases credit only the increase");
        Check(Sample((flesh, 285), (fire, 100), (ore, 4)) &&
            !Sample((flesh, 285), (fire, 100), (ore, 4)) && Need(main, flesh) == 97,
            "a market board stack is counted once even across repeated observations");
        Check(Sample((flesh, 285), (fire, 109), (ore, 4)) && Need(main, fire) == 11,
            "newly gathered crystals reduce their own requirement");
        Check(!Sample((flesh, 250), (ore, 4)) && Need(main, flesh) == 97 && Need(main, fire) == 11,
            "consumption and an emptied crystal stack cannot raise requirements");
        Check(Sample((flesh, 253), (fire, 2), (ore, 4)) && Need(main, flesh) == 94 && Need(main, fire) == 9,
            "loot and replacement crystals count from the lower baseline");

        tracker.Begin();
        tracker.Add(flesh, 900);
        Check(!Sample((flesh, 253), (fire, 2), (ore, 4)) && Need(main, flesh) == 94,
            "an interrupted sample cannot contaminate the next complete one");
        Check(Sample((flesh, 400), (fire, 11), (ore, 10)) && book.Active == other && book.Lists.Count == 1 &&
            Need(other, flesh) == 15 && Need(other, ore) == 50,
            "one batch retires its list without applying excess or later gains to the successor");
        Check(Sample((flesh, 402), (fire, 11), (ore, 13)) && Need(other, flesh) == 13 && Need(other, ore) == 47,
            "the next batch immediately counts new gains on the automatically selected list");

        book.Add("Temporary", [new(Name(flesh), 30)]);
        var temporary = book.Active!;
        Check(!Sample((flesh, 600)) && Need(temporary, flesh) == 30, "a new list takes a fresh baseline");
        Check(Sample((flesh, 605)) && Need(temporary, flesh) == 25, "new list counts its own gains");
        book.Select(other);
        Check(!Sample((flesh, 700), (ore, 80)) && Need(other, flesh) == 13 && Need(other, ore) == 47,
            "manual list selection does not inherit changes from another project");
        character = 22;
        Check(!Sample((flesh, 800), (ore, 120)) && Need(other, flesh) == 13 && Need(other, ore) == 47,
            "changing characters does not count inventory differences");
        Check(Sample((flesh, 801), (ore, 120)) && Need(other, flesh) == 12, "count new gains on the new character");
        tracker.Reset();
        Check(!Sample((flesh, 950), (ore, 200)) && Need(other, flesh) == 12 && Need(other, ore) == 47,
            "reloading bags establishes a new baseline");
        Check(Sample((flesh, 951), (ore, 201)) && Need(other, flesh) == 11 && Need(other, ore) == 46 &&
            Need(temporary, flesh) == 25, "resume tracking without changing the parked list");
        Console.WriteLine($"PASS 989 · {checks} shopping inventory checks");
    }
}
