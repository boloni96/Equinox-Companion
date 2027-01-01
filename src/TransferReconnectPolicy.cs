namespace EquinoxCompanion;

internal static class TransferReconnectPolicy
{
    // A single balance can also change because of another activity.
    internal static bool ConfirmedGil(uint before, uint source, uint amount, uint wallet, uint remaining) =>
        amount > 0 && amount <= source && (ulong)before + amount == wallet && source - amount == remaining;

    internal static bool ActiveDelivery(bool paired, bool stopped, bool paused, string status, bool returning) =>
        paired && !stopped && !paused && status is not ("paused" or "stopped") &&
        (status != "complete" || returning);

    internal static bool ReviewTrade(bool trading, bool started, int receipts, bool pendingMove) =>
        trading || started || receipts != 0 || pendingMove;
}
