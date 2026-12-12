using EquinoxCompanion;

internal static class HousingShortcutAndLayoutTests
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Run()
    {
        static void Check(bool ok, string why)
        {
            if (!ok) throw new Exception("Housing · " + why);
        }
        var actor = new Actor("123", "Test Character", 21, 22, "Rafflesia", "Raiden");
        var home = new SharedHouse("home", "123", "Private house", "Estate", "Rafflesia", "Shirogane",
            15, 9, "Small", actor.Name, "", "", null, false);
        var fc = home with { Id = "fc", Type = "Free Company house", FcId = "42", OwnerName = "FC Master" };
        var other = home with { Id = "other", Type = "Shared house" };
        var character = new SharedCharacter("char", actor.Name, "Rafflesia", "Dynamis", "NA", "Main",
            [home, fc, other], FcMember: true, FcId: "42");
        SharedPerson[] people = [new("person", "Owner", [character])];
        var shortcuts = HouseShortcutSelection.For(actor, people);
        Check(shortcuts.Length == 2, "travel shortcuts use home world even when visiting");
        Check(HouseShortcutSelection.TravelCommand(other) == null, "no accidental private fallback");
        Check(HouseShortcutSelection.For(actor with { Name = "Another" }, people).Length == 0, "recheck after switching");
        foreach (var house in shortcuts)
        {
            var command = HouseShortcutSelection.TravelCommand(house);
            var route = EstateTravelCommand.Parse(command ?? "");
            Check(route is { Mode: 0 } && route.Value.Property == (house == home ? 1 : 2), "correct /et plot destination");
        }
        Console.WriteLine("PASS Housing shortcuts use the current character's private and FC plots");

        foreach (var scale in new[] { 0.8f, 1f, 1.5f, 2f })
        {
            var layout = BidTableLayout.Measure(16 * scale, 22 * scale, 2 * scale, 14 * scale, 4 * scale);
            var one = layout.Height(1, 330 * scale, false);
            Check(one >= (16 + 4 + 22 + 4 + 14) * scale, "header, refund row and scrollbar fit");
            Check(layout.Height(0, 500, false) == 0, "empty list");
            Check(layout.Height(10, 0, false) == one, "short window keeps a full row");
            Check(layout.Height(10, 1000, false) == one + 5 * layout.RowHeight, "cap at six rows");
            Check(layout.Height(10, layout.ResultsReserve + one + 1.5f * layout.RowHeight, false)
                == one + layout.RowHeight, "leave space for filters and results, no partial rows");
            Check(layout.Height(10, 500, true) == 492, "history uses the remaining space");
        }
        Console.WriteLine("PASS Housing bid table fits one refund, multiple bids and scaled controls");
    }
}
