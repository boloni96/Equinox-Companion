using System.Numerics;
using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class FloatingLauncher945Tests
{
    [ModuleInitializer] internal static void Run()
    {
        static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("Launcher layout · " + message);
        }

        var layout = new FloatingLauncherLayout();
        var settings = new Dictionary<string, FloatingLauncherOptions>();
        var visible = new HashSet<string>(FloatingLauncherSlot.All.Keys);
        void CheckAll(Vector2 size, float scale)
        {
            layout.Arrange(visible, settings, size, scale, null);
            var side = 68 * scale;
            foreach (var name in visible)
            {
                var position = layout[name];
                Check(position.X >= 0 && position.X + side <= size.X && position.Y >= 0 && position.Y + side <= size.Y, "outside game " + name);
                foreach (var other in visible)
                {
                    if (other == name) continue;
                    var gap = Vector2.Abs(position - layout[other]);
                    Check(gap.X >= side || gap.Y >= side, "overlap " + name + " and " + other);
                }
            }
        }
        foreach (var size in new[] { new Vector2(1920, 1080), new Vector2(1280, 720), new Vector2(800, 600) })
        {
            CheckAll(size, 1);
            CheckAll(size, .5f);
        }

        const string delivery = "Item Delivery", ventures = "Auto Ventures";
        visible = [delivery, ventures, "Equinox Organizer", "Gil Trader"];
        settings[delivery] = new() { X = 450, Y = 139 };
        settings[ventures] = new() { X = 426, Y = 105, Locked = true };
        settings["Equinox Organizer"] = new() { X = 466, Y = 32 };
        settings["Gil Trader"] = new() { X = 370, Y = 45 };
        var screen = new Vector2(1920, 1080);
        CheckAll(screen, 1);
        Check(layout[ventures] == new Vector2(426, 105), "locked chest stays put");
        Check(layout[delivery] != new Vector2(450, 139), "envelope moved away");
        Check(settings[delivery].X == 450 && settings[delivery].Y == 139, "offset must not become a preference");
        for (var i = 0; i < 3000; i++)
            Check(!layout.Arrange(visible, settings, screen, 1, null), "unnecessary layout work");

        layout.Arrange(visible, settings, screen, 1, delivery);
        Check(layout[delivery] == new Vector2(450, 139), "do not fight a drag");
        CheckAll(screen, 1);
        visible.Remove(ventures);
        CheckAll(screen, 1);
        Check(layout[delivery] == new Vector2(450, 139), "restore preferred spot once free");

        visible = new HashSet<string>(FloatingLauncherSlot.All.Keys);
        foreach (var name in visible) settings[name] = new() { X = 1919, Y = 1079 };
        CheckAll(screen, 1);
        CheckAll(new(800, 600), 1);
        Console.WriteLine("PASS 945 · overlapping Delivery and Ventures, all launchers at screen edges, locks, drag, restore, 3000 unchanged frames");
    }
}
