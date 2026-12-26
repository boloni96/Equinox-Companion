using System.Numerics;
using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class FloatingLauncher944Tests
{
    [ModuleInitializer] internal static void Run()
    {
        static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("Minimized windows · " + message);
        }

        var slots = FloatingLauncherSlot.All;
        var delivery = slots["Item Delivery"];
        var ventures = slots["Auto Ventures"];
        Check(delivery.WindowId != ventures.WindowId, "Item Delivery and Auto Ventures must be independent");
        Check(slots.Values.Select(s => s.WindowId).Distinct().Count() == slots.Count, "unique launcher IDs");
        Check(delivery.Home == new Vector2(100, 180), "preserve the envelope's default position");
        var size = new Vector2(1920, 1080);
        var options = new FloatingLauncherOptions { X = delivery.Home.X, Y = delivery.Home.Y };
        foreach (var origin in new[] { Vector2.Zero, new Vector2(-1920, 50), new Vector2(2100, -250) })
        {
            var pos = delivery.ScreenPosition(options, origin, size, 1);
            Check(pos == origin + delivery.Home, "game window offset");
            foreach (var slot in slots.Values.Where(s => s != delivery))
            {
                var other = new FloatingLauncherOptions { X = slot.Home.X, Y = slot.Home.Y };
                var distance = Vector2.Abs(slot.ScreenPosition(other, origin, size, 1) - pos);
                Check(distance.X >= 68 || distance.Y >= 68, "default envelope covered by " + slot.Name);
            }
        }

        options.X = 1715; options.Y = 980;
        Check(delivery.ScreenPosition(options, Vector2.Zero, new(800, 600), 1) == new Vector2(732, 532), "smaller game");
        Check(delivery.ScreenPosition(options, Vector2.Zero, new(800, 600), .5f) == new Vector2(766, 566), "cutscene");
        Check(delivery.ScreenPosition(options, Vector2.Zero, size, 1) == new Vector2(1715, 980), "temporary resize keeps saved position");
        Check(FloatingLauncherSlot.Constrain(new(-5, 2000), size, 1) == new Vector2(0, 1012), "drag stops at game edges");
        Check(FloatingLauncherSlot.Constrain(new(500, 800), Vector2.Zero, 1) == Vector2.Zero, "hidden game");
        options.X = float.NaN;
        Check(delivery.ScreenPosition(options, Vector2.Zero, size, 1) == delivery.Home, "recover invalid position");
        Console.WriteLine($"PASS 944 · {slots.Count} distinct launchers, Delivery defaults, multi-monitor positions, resize and drag bounds");
    }
}
