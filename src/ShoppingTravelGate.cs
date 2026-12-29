namespace EquinoxCompanion;
// World ID can change before the game is ready to accept another teleport.
// Keep the original shopping request and require a stable ready interval.
public sealed class ShoppingTravelGate
{
    private DateTimeOffset? readySince;private DateTimeOffset nextRequest;
    public void Reset(){readySince=null;nextRequest=default;}
    public bool Ready(DateTimeOffset now,bool ready){if(!ready){readySince=null;return false;}readySince??=now;return now-readySince.Value>=TimeSpan.FromSeconds(2);}
    public bool MayRequest(DateTimeOffset now){if(now<nextRequest)return false;nextRequest=now.AddSeconds(2);return true;}
}

internal enum ShoppingBoardStep { Ready, Confirmation, Retainer, Busy, Close, Settle, Blocked }
internal readonly record struct ShoppingBoardDecision(ShoppingBoardStep Step, string? Addon = null);

// Only the shopping departure owns these windows. Retainer price comparisons use
// the same results and history windows, and must keep their interaction intact.
internal sealed class ShoppingBoardDeparture
{
    private static readonly string[] Windows =
        ["ItemHistory", "ItemSearchHistory", "ItemSearchFilter", "ItemSearchSetting", "ItemSearchResult", "ItemSearch"];
    private string? closing;
    private DateTimeOffset next;
    private int attempts;

    internal ShoppingBoardDecision Check(DateTimeOffset now, Func<string, bool> visible,
        bool retainerBusy, bool inventoryBusy, bool occupied)
    {
        if (retainerBusy || visible("RetainerSell") || visible("RetainerSellList") || visible("RetainerList"))
            return new(ShoppingBoardStep.Retainer);
        if (visible("SelectYesno") || visible("SelectOk") || visible("Request") || visible("InputNumeric"))
            return new(ShoppingBoardStep.Confirmation);
        if (inventoryBusy) return new(ShoppingBoardStep.Busy);

        // The board itself can set OccupiedInEvent. Close one layer per tick before
        // requiring that flag to clear, and allow the client to release the menu.
        foreach (var window in Windows)
        {
            if (!visible(window)) continue;
            if (closing != window) { closing = window; attempts = 0; }
            else if (now < next) return new(ShoppingBoardStep.Settle, window);
            if (attempts >= 3) return new(ShoppingBoardStep.Blocked, window);
            attempts++;
            next = now.AddSeconds(1);
            return new(ShoppingBoardStep.Close, window);
        }
        if (occupied || now < next) return new(ShoppingBoardStep.Settle);
        return new(ShoppingBoardStep.Ready);
    }
}
