using System.Numerics;

namespace EquinoxCompanion;
[Serializable]
public sealed class FloatingLauncherOptions
{
    public bool Enabled { get; set; } = true;
    public float X { get; set; } = 24;
    public float Y { get; set; } = 180;
    public float Opacity { get; set; } = 1;
    public bool Blur { get; set; }
    public bool Locked { get; set; }
}

// Settings, reset and the minimized window use the same name. A position in
// the list must never determine which window receives a click.
internal sealed record FloatingLauncherSlot(string Name, Vector2 Home)
{
    internal string WindowId { get; } = "##EquinoxLauncher/" + Name;

    private static readonly string[] Names =
    [
        "Companion", "Fashion Report", "Planting", "Welcome", "New Character",
        "Do I already have it?", "Where is it cheapest?", "Adventure", "Housing bids",
        "Testing", "Equinox Market", "Equinox Seller", "Gil Trader", "Equinox Organizer",
        "Helper", "Submarines", "Auto Ventures", "Item Delivery"
    ];

    internal static readonly IReadOnlyDictionary<string, FloatingLauncherSlot> All = Names
        .Select((name, index) => new FloatingLauncherSlot(name,
            name == "Item Delivery" ? new Vector2(100, 180) : new Vector2(24, 180 + index * 76)))
        .ToDictionary(slot => slot.Name, StringComparer.Ordinal);

    internal FloatingLauncherOptions Options(Dictionary<string, FloatingLauncherOptions> settings)
    {
        if (!settings.TryGetValue(Name, out var options))
            settings[Name] = options = new() { X = Home.X, Y = Home.Y };
        return options;
    }

    // Saved positions are relative to the game. Clamp for this frame only, so
    // moving the game or resizing it temporarily leaves the user's layout intact.
    internal Vector2 ScreenPosition(FloatingLauncherOptions options, Vector2 origin, Vector2 size, float scale)
    {
        var saved = new Vector2(options.X, options.Y);
        if (!float.IsFinite(saved.X) || !float.IsFinite(saved.Y)) saved = Home;
        return origin + Constrain(saved, size, scale);
    }

    internal static Vector2 Constrain(Vector2 point, Vector2 size, float scale) =>
        Vector2.Clamp(point, Vector2.Zero, Vector2.Max(Vector2.Zero, size - new Vector2(68 * scale)));
}
