namespace EquinoxCompanion;

internal enum LoginSurface { None, Blocked, Queue, NetworkOk, Title, DataCenter, Account, List }
internal enum LoginRecoveryAction { Continue, Wait, PressOk, Retry, Review }

// One tracker per verified switch or final travel login. No background callbacks:
// stopping the owner discards its pending retry, even in the middle of a delay.
internal sealed class LoginNetworkRecovery
{
    private static readonly int[] Delays = [5, 15, 30];
    internal static int Limit => Delays.Length;
    internal int Attempts { get; private set; }
    internal DateTimeOffset RetryAt { get; private set; }
    internal bool Pending => RetryAt != default;
    private bool sawClose;
    private int graceUsed;
    private LoginSurface previous;
    private DateTimeOffset first, last;

    // A new route can visit the same character. Never transfer a pending
    // switch or its queue allowance to an equal-looking replacement route.
    internal object? AdventureOwner { get; init; }
    internal bool OwnsAdventure(object? owner) => owner != null && ReferenceEquals(AdventureOwner, owner);
    internal static bool OwnsDeliverySwitch(string requested, string active, string loginPairing,
        string activePairing, bool switching, string target, string? assigned) =>
        switching && requested.Length > 0 && requested == active && loginPairing.Length > 0 &&
        loginPairing == activePairing && target.Length > 0 && target == assigned;

    private static string Compact(string text) =>
        string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // Error rows 13001, 13006, 16000. A code alone never identifies a safe action.
    internal static bool IsNetworkOk(string prompt, string label)
    {
        if (!label.Trim().Equals("OK", StringComparison.OrdinalIgnoreCase)) return false;
        var message = Compact(prompt);
        foreach (var expected in Errors)
        {
            if (!message.StartsWith(expected, StringComparison.OrdinalIgnoreCase)) continue;
            var suffix = message[expected.Length..].Trim();
            if (suffix.Length == 0) return true;
            if ((suffix.StartsWith('(') && suffix.EndsWith(')')) ||
                (suffix.StartsWith('[') && suffix.EndsWith(']')))
                suffix = suffix[1..^1].Trim();
            return suffix.Length is 4 or 5 && suffix.All(char.IsAsciiDigit);
        }
        return false;
    }

    private static readonly string[] Errors =
    [
        "The lobby server connection has encountered an error.",
        "The lobby server has encountered a problem.",
        "Connection with the server was lost."
    ];

    internal static bool IsQueue(string prompt) =>
        Compact(prompt).StartsWith("The server is currently congested. Players in queue:", StringComparison.OrdinalIgnoreCase);

    internal void Acknowledged(DateTimeOffset now)
    {
        if (Pending || Attempts >= Limit) return;
        sawClose = false;
        RetryAt = now.AddSeconds(Delays[Attempts++]);
    }

    // Longer queues can outlive the ordinary switch timeout. Apart from a
    // verified queue or actual retry, grant at most one extension per failure.
    internal bool RenewWindow(DateTimeOffset now, DateTimeOffset deadline, bool confirmed, LoginRecoveryAction action)
    {
        if (action == LoginRecoveryAction.Retry) return true;
        if (confirmed && previous == LoginSurface.Queue) return deadline - now < TimeSpan.FromMinutes(4);
        if (deadline - now >= TimeSpan.FromMinutes(1)) return false;
        if (!Pending && (!confirmed || previous != LoginSurface.Title)) return false;
        int attempt = Pending ? Attempts : Attempts + 1;
        if (attempt > Limit || graceUsed >= attempt) return false;
        graceUsed = attempt;
        return true;
    }

    internal LoginRecoveryAction Observe(DateTimeOffset now, bool confirmed, LoginSurface screen)
    {
        if (screen != previous || now < last || now - last > TimeSpan.FromSeconds(2)) first = now;
        previous = screen;
        last = now;
        if (screen is LoginSurface.Queue or LoginSurface.Blocked) return LoginRecoveryAction.Wait;
        if (screen == LoginSurface.NetworkOk)
        {
            // Only a distinct error after a visible close and the full
            // backoff can consume another attempt before we reach a menu.
            if (Pending && (!sawClose || now < RetryAt)) return LoginRecoveryAction.Wait;
            RetryAt = default;
            return Attempts < Limit ? LoginRecoveryAction.PressOk : LoginRecoveryAction.Review;
        }

        if (Pending)
        {
            sawClose = true;
            // A closing dialog can briefly expose the old list, or no UI at all.
            if (screen == LoginSurface.None || now < RetryAt || now - first < TimeSpan.FromSeconds(2))
                return LoginRecoveryAction.Wait;
            RetryAt = default;
            return LoginRecoveryAction.Retry;
        }

        // Without an observed error, only a continuous return to the enabled
        // title screen after confirmation proves the accepted login ended.
        if (!confirmed || screen != LoginSurface.Title) return LoginRecoveryAction.Continue;
        if (now - first < TimeSpan.FromSeconds(2)) return LoginRecoveryAction.Wait;
        if (Attempts >= Limit) return LoginRecoveryAction.Review;
        if (now - first < TimeSpan.FromSeconds(Delays[Attempts])) return LoginRecoveryAction.Wait;
        Attempts++;
        return LoginRecoveryAction.Retry;
    }
}
