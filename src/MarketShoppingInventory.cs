using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Track carried stock together so equipping gear or moving it between
    // inventory and the Armoury Chest never creates a second receipt.
    private readonly InventoryType[] shoppingContainers = [.. ArmoireContainers, InventoryType.Crystals];
    private readonly MarketInventoryTracker shoppingInventory = new();
    private ulong shoppingInventoryOwner;
    private int shoppingSeenRevision;
    private DateTimeOffset shoppingNextCheck, shoppingRetryAt;

    private bool WorkshopRetainerPull(ulong owner) =>
        workshopWithdrawalPending && workshopWithdrawalCharacter == owner;
    private bool WorkshopChestPull(ulong owner) =>
        workshopCombinedStage == 5 && !workshopChestDeposit && workshopWithdrawalCharacter == owner &&
        chestRunning && chestOwner == owner && chestMode == 0 && !fleetChestTransfer;

    private void UpdateShoppingInventory(DateTimeOffset now, bool force = false)
    {
        var owner = shoppingState.CountReceivedItems && activeShoppingList != null && Player.IsLoaded && !Conditions[ConditionFlag.LoggingOut]
            ? Player.ContentId : 0;
        if (owner != shoppingInventoryOwner)
        {
            shoppingInventory.Reset();
            shoppingInventoryOwner = owner;
            shoppingNextCheck = shoppingRetryAt = default;
        }
        if (owner == 0 || Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51]) return;

        // The inventory callback can precede the transfer receipt. Keep the
        // previous sample until the matching withdrawal has been verified.
        uint moving = WorkshopRetainerPull(owner) ? retrievalRun.PendingWithdrawalItem :
            WorkshopChestPull(owner) ? chestPending?.Source.Item ?? 0 : 0;
        if (moving != 0)
        {
            shoppingInventory.AwaitWorkshopWithdrawal(moving);
            shoppingNextCheck = default;
            return;
        }

        // The raw inventory callback only bumps a revision. Read the final slots
        // on the framework thread, with a slow fallback for missed notifications.
        int revision = Volatile.Read(ref workshopInventoryRevision);
        if (!force && (now < shoppingRetryAt || (revision == shoppingSeenRevision && now < shoppingNextCheck))) return;
        if (!TryReadShoppingInventory())
        {
            shoppingRetryAt = now.AddMilliseconds(100);
            shoppingNextCheck = default;
            return;
        }

        shoppingSeenRevision = revision;
        shoppingRetryAt = default;
        shoppingNextCheck = now.AddSeconds(2);
        if (shoppingInventory.Finish(owner, shoppingBook, SearchItemName))
            SyncShoppingQuantities();
    }

    private unsafe bool TryReadShoppingInventory()
    {
        var inventory = InventoryManager.Instance();
        if (inventory == null || StorageOperationsPending()) return false;
        shoppingInventory.Begin();
        foreach (var type in shoppingContainers)
        {
            var bag = inventory->GetInventoryContainer(type);
            if (bag == null || !bag->IsLoaded || bag->Items == null || bag->Size is < 1 or > 100 ||
                ((int)type < 4 && bag->Size != 35)) return false;
            for (int i = 0; i < bag->Size; i++)
            {
                var item = &bag->Items[i];
                if (item->IsSymbolic) return false;
                shoppingInventory.Add(item->ItemId % 1_000_000, item->Quantity);
            }
        }
        return true;
    }
}
