namespace EquinoxCompanion;

public readonly record struct PartService(int Kits, int Interval, int? Remaining, int Samples = 0)
{
    public long Cost(long launches) =>
        ((Math.Max(0, launches - (Remaining ?? 0)) + Interval - 1) / Interval) * Kits;
}

public sealed record VesselBudget(int Fuel, PartService[] Parts);

public sealed record WearReading(string Build, string Route, long Due, int[] Condition, int[]? Start, long At);
public sealed record WearProfile(long LastReturn, int[][] Drops);

// Local to this installation. Never include the operator in the vessel identity:
// a different character may collect a voyage for the same FC.
public sealed class SubmarineWear
{
    public const int Full = 30000;
    public Dictionary<string, WearReading> Readings { get; set; } = new();
    public Dictionary<string, WearProfile> Profiles { get; set; } = new();
    private readonly Dictionary<string, long> idleSeen = new();

    // Records and their arrays are replaced wholesale when a reading changes.
    public SubmarineWear Snapshot() => new() { Readings = new(Readings), Profiles = new(Profiles) };

    private static string Vessel(string fc, int slot, uint registered) => $"{fc}/{slot}/{registered}";
    private static string Route(IEnumerable<uint> sectors) => string.Join(",", sectors.Where(id => id != 0));

    public bool Observe(string fc, int slot, uint registered, ushort[] parts, uint[] sectors,
        long due, int[] condition, long now, long collected = 0, bool launching = false)
    {
        if (string.IsNullOrWhiteSpace(fc) || registered == 0 || slot is < 0 or > 3 || due < 0 ||
            parts.Length != 4 || parts.Contains((ushort)0) || condition.Length != 4 ||
            condition.Any(x => x is < 0 or > Full) || sectors.Length > 5 || sectors.Any(x => x > 255)) return false;
        var vessel = Vessel(fc, slot, registered);
        var build = string.Join(",", parts);
        var route = Route(sectors);
        var previous = Readings.GetValueOrDefault(vessel);
        if (previous != null && now < previous.At) return false;
        if (previous?.Build != build) previous = null;

        // Some reports clear the timer and points before the inventory refresh.
        // Only accept an empty route with the exact report receipt for this vessel.
        if (launching) due = 0;
        if (collected > 0 && previous is { Start: not null } && previous.Due != collected) return false;
        if (!launching && due == 0 && previous is { Start: not null } && previous.Due <= now &&
            (collected == previous.Due || (route.Length > 0 && previous.Route == route)))
        {
            due = previous.Due;
            if (route.Length == 0) route = previous.Route;
        }
        if (!launching && due == 0 && previous is { Start: not null } &&
            (previous.Due > now || route.Length == 0)) return false;
        if (due > 0 && route.Length == 0) return false;
        if (previous is { Due: > 0 } && due > 0 && due < previous.Due) return false;
        bool sameTrip = previous != null && previous.Due == due && previous.Route == route;
        int[]? start = null;
        if (due > now)
        {
            // A launch witnessed from idle also captures wear applied on departure.
            // Joining mid-voyage can only teach us a drop we actually observe.
            if (sameTrip) start = previous!.Start;
            else if (previous is { Due: 0 } && idleSeen.TryGetValue(vessel, out long idle) &&
                     now - idle is >= 0 and <= 120 && previous.Condition.Zip(condition).All(p => p.First >= p.Second))
                start = previous.Condition;
            else start = condition.ToArray();
        }
        else if (due > 0 && sameTrip && previous!.Start is { Length: 4 } before)
        {
            var key = $"{vessel}/{build}/{route}";
            var profile = Profiles.GetValueOrDefault(key);
            var loss = before.Zip(condition, (a, b) => a - b).ToArray();
            // Retry after collection when the timer expires before wear is visible.
            if (loss.All(x => x == 0)) start = before;
            else if (loss.All(x => x >= 0) && (profile == null || profile.LastReturn < due))
            {
                var samples = new int[4][];
                for (int i = 0; i < 4; i++)
                {
                    var old = profile?.Drops[i] ?? [];
                    // A broken part hides the true loss unless it began at 100%.
                    samples[i] = loss[i] > 0 && (condition[i] > 0 || before[i] == Full)
                        ? old.TakeLast(7).Append(loss[i]).ToArray() : old;
                }
                if (samples.Any(s => s.Length > 0))
                {
                    Profiles[key] = new(due, samples);
                    if (Profiles.Count > 1024) Profiles.Remove(Profiles.MinBy(p => p.Value.LastReturn).Key);
                }
            }
        }
        if (due == 0) idleSeen[vessel] = now;
        else idleSeen.Remove(vessel);
        if (sameTrip && previous!.Condition.SequenceEqual(condition) && previous.Start == start) return false;
        Readings[vessel] = new(build, route, due, condition.ToArray(), start, now);
        if (Readings.Count > 512)
        {
            var oldest = Readings.MinBy(p => p.Value.At).Key;
            Readings.Remove(oldest);
            idleSeen.Remove(oldest);
        }
        return true;
    }

    public PartService[] Forecast(string fc, int slot, uint registered, ushort[] parts, uint[] sectors,
        long due, int[]? kitCosts = null)
    {
        var vessel = Vessel(fc, slot, registered);
        var build = string.Join(",", parts);
        var profile = Profiles.GetValueOrDefault($"{vessel}/{build}/{Route(sectors)}");
        var latest = Readings.GetValueOrDefault(vessel);
        if (latest?.Build != build || latest.Due != due) latest = null;
        var result = new PartService[4];
        for (int i = 0; i < result.Length; i++)
        {
            int kits = kitCosts?[i] ?? 1;
            var samples = profile?.Drops[i];
            if (samples == null || samples.Length == 0)
            {
                result[i] = new(kits, 1, null);
                continue;
            }
            int Launches(int condition) => (int)Math.Ceiling((double)condition * samples.Length / samples.Sum());
            int? remaining = null;
            if (latest != null)
            {
                int health = latest.Condition[i];
                // The active voyage can differ from the next planned route. Allow
                // for its outstanding wear once, only if no drop is visible yet.
                if (latest.Start is { } start && health == start[i])
                {
                    var active = Profiles.GetValueOrDefault($"{vessel}/{build}/{latest.Route}")?.Drops[i];
                    if (active is not { Length: > 0 })
                    {
                        result[i] = new(kits, Launches(Full), null, samples.Length);
                        continue;
                    }
                    health = Math.Max(0, health - (int)Math.Ceiling(active.Average()));
                }
                remaining = Launches(health);
            }
            result[i] = new(kits, Launches(Full), remaining, samples.Length);
        }
        return result;
    }
}
