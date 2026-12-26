using System.Numerics;

namespace EquinoxCompanion;

// Keep automatic offsets out of the user's settings. A hidden window stops
// reserving space, so any neighbor it displaced can go back to its saved spot.
internal sealed class FloatingLauncherLayout
{
    private readonly record struct Request(string Name, Vector2 Position, bool Locked, bool Dragging);
    private readonly Request[] requests = new Request[FloatingLauncherSlot.All.Count];
    private readonly Vector2[] occupied = new Vector2[FloatingLauncherSlot.All.Count];
    private readonly Dictionary<string, Vector2> positions = new(StringComparer.Ordinal);
    private int count, used;
    private Vector2 area;
    private float side;
    internal Vector2 this[string name] => positions[name];

    // Reuse the previous arrangement on ordinary frames. Rebuilding it is only
    // necessary after minimizing, restoring, dragging, locking or resizing.
    internal bool Arrange(HashSet<string> visible, Dictionary<string, FloatingLauncherOptions> settings,
        Vector2 size, float scale, string? dragging)
    {
        var changed = area != size || side != 68 * scale;
        var n = 0;
        foreach (var name in visible)
        {
            if (!FloatingLauncherSlot.All.TryGetValue(name, out var slot)) continue;
            var option = slot.Options(settings);
            var next = new Request(name, slot.ScreenPosition(option, Vector2.Zero, size, scale),
                option.Locked, !option.Locked && dragging == name);
            if (requests[n] != next) { requests[n] = next; changed = true; }
            n++;
        }
        if (!changed && n == count) return false;
        area = size;
        side = 68 * scale;
        count = n;
        used = 0;
        positions.Clear();

        // Reserve locked positions first. Leave clear positions alone before
        // finding space for conflicts. A dragged icon follows the mouse freely.
        for (var pass = 0; pass < 2; pass++)
        for (var i = 0; i < count; i++)
        {
            var request = requests[i];
            if (request.Locked != (pass == 0)) continue;
            if (request.Dragging) positions[request.Name] = request.Position;
            else if (Free(request.Position)) Place(request.Name, request.Position);
        }
        for (var i = 0; i < count; i++)
        {
            var request = requests[i];
            if (!positions.ContainsKey(request.Name)) Place(request.Name, Nearest(request.Position));
        }
        return true;
    }

    private void Place(string name, Vector2 point)
    {
        positions[name] = point;
        occupied[used++] = point;
    }

    private bool Free(Vector2 point)
    {
        for (var i = 0; i < used; i++)
        {
            var gap = Vector2.Abs(point - occupied[i]);
            if (gap.X < side && gap.Y < side) return false;
        }
        return true;
    }

    private Vector2 Nearest(Vector2 preferred)
    {
        var best = preferred;
        var distance = float.PositiveInfinity;
        void Try(Vector2 candidate)
        {
            if (candidate.X < 0 || candidate.Y < 0 || candidate.X + side > area.X || candidate.Y + side > area.Y) return;
            var d = Vector2.DistanceSquared(candidate, preferred);
            if (d >= distance || !Free(candidate)) return;
            best = candidate;
            distance = d;
        }

        // Check the edges of visible icons instead of scanning screen pixels.
        for (var i = 0; i < used; i++)
        {
            var point = occupied[i];
            for (var direction = -1; direction <= 1; direction += 2)
            {
                var x = point.X + direction * side;
                var y = point.Y + direction * side;
                Try(new(x, preferred.Y));
                Try(new(preferred.X, y));
                Try(new(x, point.Y));
                Try(new(point.X, y));
            }
        }
        return best;
    }
}
