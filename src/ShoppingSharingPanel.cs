using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record ShoppingFlight(ShoppingRequest Batch, Task<ShoppingExchange> Task);
    private ShoppingFlight? shoppingFlight;
    private MarketShoppingState shoppingState = new();
    private string shoppingScope = "", shoppingSyncError = "";
    private DateTimeOffset shoppingPollAt, shoppingRetryAfter, shoppingLastSync;
    private string ShoppingScope => config.PairingKey.Length == 64 ? RegistrationScope : "local";
    private bool ShoppingPaired => shoppingScope != "local" && config.SyncEnabled;

    private void RestoreMarketShopping()
    {
        // Never apply an old response or forward another pairing's pending edits.
        shoppingFlight = null;
        shoppingLastSync = shoppingPollAt = shoppingRetryAfter = default;
        shoppingSyncError = "";
        shoppingScope = ShoppingScope;
        var saved = config.ShoppingByPairing ??= [];
        var changed = false;
        if (!saved.TryGetValue(shoppingScope, out var state))
        {
            changed = true;
            if (shoppingScope != "local" && saved.Count == 1 && saved.Remove("local", out var local))
                state = local;
            else
            {
                state = new();
                if (saved.Count == 0)
                {
                    shoppingBook.Restore(config.MarketShoppingLists, config.MarketShoppingItems);
                    state.Lists = [.. shoppingBook.Lists];
                    config.MarketShoppingLists = [];
                    config.MarketShoppingItems = [];
                }
            }
            saved[shoppingScope] = state;
        }
        shoppingState = state;
        shoppingBook.Connect(state, config.InstallationId);
        shoppingInventory.Reset();
        shoppingInventoryOwner = 0;
        LoadSelectedShoppingList();
        if (changed) SaveShoppingBook();
    }

    private void UpdateShoppingLists(DateTimeOffset now)
    {
        if (ShoppingScope != shoppingScope) RestoreMarketShopping();
        if (activeShoppingList != null || shoppingInventoryOwner != 0) UpdateShoppingInventory(now);
        if (!ShoppingPaired)
        {
            shoppingFlight = null;
            shoppingPollAt = shoppingRetryAfter = default;
            shoppingSyncError = "";
            return;
        }

        if (shoppingFlight is { } flight)
        {
            if (!flight.Task.IsCompleted) return;
            shoppingFlight = null;
            var result = flight.Task.IsCompletedSuccessfully ? flight.Task.Result : null;
            _ = flight.Task.Exception;
            if (result?.Reply is not { } reply || !shoppingBook.Accept(flight.Batch, reply))
            {
                shoppingSyncError = !string.IsNullOrEmpty(result?.Error) ? result.Error : "Invalid shopping response";
                shoppingRetryAfter = now.AddSeconds(30);
                return;
            }
            shoppingLastSync = now;
            shoppingSyncError = "";
            shoppingPollAt = now.AddSeconds(marketWindow.IsOpen ? 5 : 30);
            if (reply.Lists != null)
            {
                // A newly discovered list can be viewed by a second client
                // without silently spending that client's inventory gains.
                if (activeShoppingList == null && shoppingBook.Active != null)
                    shoppingState.CountInventory = false;
                SyncShoppingQuantities(fromJournal: true);
            }
        }

        if (now < shoppingRetryAfter || now < shoppingLastSync.AddSeconds(1)) return;
        if (shoppingBook.PendingCount == 0 && (now < shoppingPollAt || (!marketWindow.IsOpen && activeShoppingList == null))) return;
        var batch = shoppingBook.Request();
        var key = config.PairingKey;
        shoppingFlight = new(batch, Task.Run(() => sync.ShareShoppingLists(key, batch)));
    }

    private void DrawShoppingSharing()
    {
        if (activeShoppingList != null)
        {
            bool enabled = shoppingState.CountInventory;
            if (ImGui.Checkbox("Count my items", ref enabled))
            {
                UpdateShoppingInventory(DateTimeOffset.UtcNow, force: true);
                shoppingState.CountInventory = enabled;
                shoppingInventory.Reset();
                UpdateShoppingInventory(DateTimeOffset.UtcNow, force: true);
                SaveShoppingBook();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Count items received on this client toward the selected list.\nTurn this off before accepting a handoff that another client already counted.");
            ImGui.SameLine();
        }
        if (!ShoppingPaired)
        {
            ImGui.TextDisabled(shoppingScope == "local" ? "Local lists" : "Sync off · saved locally");
            return;
        }
        if (ImGui.SmallButton("Sync now")) shoppingPollAt = shoppingRetryAfter = default;
        ImGui.SameLine();
        string status = shoppingSyncError.Length != 0 ? shoppingSyncError + " · saved locally" :
            shoppingBook.PendingCount > 0 ? $"Paired · {shoppingBook.PendingCount} pending" :
            shoppingLastSync == default ? "Checking paired lists…" : $"Paired · synced {shoppingLastSync.LocalDateTime:HH:mm:ss}";
        ImGui.TextWrapped(status);
    }
}
