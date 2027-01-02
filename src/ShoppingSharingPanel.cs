using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record ShoppingFlight(ShoppingRequest Batch, Task<ShoppingExchange> Task);
    private ShoppingFlight? shoppingFlight;
    private MarketShoppingList? newSharedShoppingList;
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
        newSharedShoppingList = null;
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
        if (changed || shoppingBook.PendingCount != (state.Pending?.Count ?? 0)) SaveShoppingBook();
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
                // A new request should be easy to find, but it must never
                // redirect a shopper's existing selection while they collect.
                var newest = shoppingBook.NewestShared;
                if (activeShoppingList != null && newest != null) newSharedShoppingList = newest;
                if (newSharedShoppingList == shoppingBook.Active ||
                    (newSharedShoppingList != null && !shoppingBook.Lists.Contains(newSharedShoppingList)))
                    newSharedShoppingList = null;
                SyncShoppingQuantities(fromJournal: true);
            }
        }

        if (now < shoppingRetryAfter || now < shoppingLastSync.AddSeconds(1)) return;
        if (shoppingBook.PendingCount == 0 && (now < shoppingPollAt || (!marketWindow.IsOpen && activeShoppingList == null && !LibraryVisible(now)))) return;
        var batch = shoppingBook.Request();
        var key = config.PairingKey;
        shoppingFlight = new(batch, Task.Run(() => sync.ShareShoppingLists(key, batch)));
    }

    private void DrawShoppingCounter()
    {
        bool enabled = shoppingState.CountReceivedItems;
        if (ImGui.Checkbox("Count my items", ref enabled))
        {
            UpdateShoppingInventory(DateTimeOffset.UtcNow, force: true);
            shoppingState.CountReceivedItems = enabled;
            shoppingInventory.Reset();
            UpdateShoppingInventory(DateTimeOffset.UtcNow, force: true);
            SaveShoppingBook();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("On by default. New items reduce Needed on the selected list.\nBig Split already counts your existing stock when it creates the list.\nTurn off before accepting items another client already counted.");
    }

    private void DrawShoppingSharing()
    {
        SameLineIfFits(ButtonWidth("Shared lists…"));DrawPlanLibraryButton("shop");
        SameLineIfFits(ButtonWidth("Sync now"));
        if (!ShoppingPaired)
        {
            ImGui.TextDisabled(shoppingScope == "local" ? "Local" : "Sync off");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Pair with Journal and enable sync to share your lists.");
            return;
        }
        string label = shoppingSyncError.Length != 0 ? "Retry sync" : shoppingBook.PendingCount > 0
            ? $"Sync ({shoppingBook.PendingCount})" : shoppingLastSync == default ? "Syncing…" : "Sync now";
        if (ImGui.SmallButton(label + "###ShoppingSync")) shoppingPollAt = shoppingRetryAfter = default;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip((shoppingSyncError.Length > 0 ? shoppingSyncError + " · saved locally" :
                shoppingLastSync == default ? "Checking for shared lists" :
                $"Paired with Journal · synced at {shoppingLastSync.LocalDateTime:HH:mm:ss}") + "\nClick to sync now.");
    }

    private void DrawNewSharedList()
    {
        if (newSharedShoppingList is not { } list || list == activeShoppingList) return;
        if (ImGui.SmallButton($"Open new list · {list.Name}##SharedShopping")) SelectShoppingList(list);
        ImGui.SameLine();
        if (ImGui.SmallButton("X##DismissShopping")) newSharedShoppingList = null;
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Dismiss this notice. The list stays in the menu.");
    }

    private void SelectShoppingList(MarketShoppingList list)
    {
        UpdateShoppingInventory(DateTimeOffset.UtcNow, force: true);
        shoppingBook.Select(list);
        LoadSelectedShoppingList(captureStock: true);
        SaveShoppingBook();
    }
}
