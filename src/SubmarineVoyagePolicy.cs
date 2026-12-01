namespace EquinoxCompanion;

internal static class SubmarineVoyagePolicy
{
    internal static bool Ready(long registered, long returns, long now) =>
        registered > 0 && returns <= now;

    internal static bool Fits(string summary)
    {
        var parts = summary.Split('/');
        return parts.Length == 2 && int.TryParse(parts[0], out var needed)
            && int.TryParse(parts[1], out var available) && needed > 0 && needed <= available;
    }
}
