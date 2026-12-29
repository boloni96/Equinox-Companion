using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface.ImGuiNotification;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    // Duplicate exclusions already take precedence over Organizer. Only the
    // manual Items / Send picker gets bag shortcuts, never a delivery manifest.
    private bool TradeInventoryPickerOpen => config.EnableGilTrader && gilTraderWindow.IsOpen &&
        !minimizedLaunchers.Contains("Gil Trader") && gilItemsMode && !gilReceive &&
        !itemTrade.DeliveryOwned && !duplicateExclusionsOpen;

    private void TickItemTradeInventoryHover()
    {
        if (!TradeInventoryPickerOpen || itemTradeBagOwner == 0 || TraderRunning) return;
        var action = NativeInventoryHoverAction(respectMouseCapture: true);
        if (action == 0 || Conditions[ConditionFlag.TradeOpen] || ImGui.IsMouseDown(ImGuiMouseButton.Left) ||
            ImGui.IsMouseDown(ImGuiMouseButton.Right)) return;

        var key = HoveredTradeBagItem();
        if (key.Item <= 1 || itemTradeSelection.ContainsKey(key) == (action > 0)) return;
        var available = action > 0 ? TradeInventoryHover.Available(itemTradeBags, key) : 0;
        if (!TradeInventoryHover.Apply(itemTradeSelection, key, action, available)) return;
        var name = itemTradeNames.GetValueOrDefault(key.Item, key.Item.ToString()) + (key.Hq ? " HQ" : "");
        var message = action > 0 ? $"Selected {available:N0} × {name}" : $"Removed {name}";
        RetrievalNotifications.AddNotification(new Notification {
            Title = "Item Trader", Content = message, MinimizedText = message, Type = NotificationType.Info,
            InitialDuration = TimeSpan.FromSeconds(1.5), HardExpiry = DateTime.UtcNow.AddSeconds(2)
        });
    }

    private static unsafe TradeItemKey HoveredTradeBagItem()
    {
        var stage = AtkStage.Instance();
        var hit = stage == null ? null : stage->AtkCollisionManager;
        if (hit == null || hit->IntersectingCollisionNode == null) return default;
        var addon = hit->IntersectingAddon;
        if (addon == null || !addon->IsVisible || !addon->IsReady) return default;
        var name = addon->NameString;
        var raw = GameGui.HoveredItem;
        var hovered = TradeInventoryHover.FromHoveredItem(raw);
        if (name is "InventoryCrystalGrid" or "InventoryGridCrystal")
            return CrystalStorage.IsItem(hovered.Item) && !hovered.Hq ? hovered : default;

        var tab = -1;
        if (name == "InventoryGrid") {
            var inventory = (AddonInventory*)SellerAddon("Inventory");
            if (inventory != null) tab = inventory->TabIndex;
        } else if (name is "InventoryGrid0" or "InventoryGrid1") {
            var inventory = (AddonInventoryLarge*)SellerAddon("InventoryLarge");
            if (inventory != null) tab = inventory->TabIndex;
        }
        var page = TradeInventoryHover.BagPage(name, tab);
        if (page < 0) return default;

        // Alt can hide ItemDetail. Resolve the actual drag/drop slot through the
        // current sort order instead of retaining a previously hovered item ID.
        var order = ItemOrderModule.Instance();
        var sorter = order == null ? null : order->InventorySorter;
        if (sorter == null || sorter->SortFunctionIndex != -1 || sorter->ItemsPerPage != 35) return default;
        var slots = ((AddonInventoryGrid*)addon)->Slots;
        var collision = hit->IntersectingCollisionNode;
        for (var i = 0; i < slots.Length; i++) {
            var slot = slots[i].Value;
            if (slot == null || slot->OwnerNode == null) continue;
            if (collision->LinkedComponent != (AtkComponentBase*)slot) {
                var parent = collision->ParentNode;
                var owner = (AtkResNode*)slot->OwnerNode;
                for (var depth = 0; depth < 5 && parent != null && parent != owner; depth++)
                    parent = parent->ParentNode;
                if (parent != owner) continue;
            }
            var index = page * sorter->ItemsPerPage + i;
            if (index >= sorter->Items.LongCount) return default;
            var entry = sorter->Items[index].Value;
            var manager = InventoryManager.Instance();
            if (entry == null || entry->Page > 3 || entry->Slot >= 35 || manager == null) return default;
            var type = (InventoryType)entry->Page;
            var bag = manager->GetInventoryContainer(type);
            if (!TradeItemShortcutNative.ContainerSlotAvailable(bag, type, entry->Slot)) return default;
            var item = bag->Items[entry->Slot];
            if (item.ItemId <= 1 || item.Quantity <= 0 || item.SpiritbondOrCollectability != 0 ||
                (item.Flags & InventoryItem.ItemFlags.Collectable) != 0) return default;
            var key = new TradeItemKey(item.ItemId, (item.Flags & InventoryItem.ItemFlags.HighQuality) != 0);
            // A tab change can update the grid and tooltip on different frames.
            return raw == 0 || hovered == key ? key : default;
        }

        // Some UI layouts report the icon's child instead of its drag/drop
        // component. Only accept a current normal/HQ ID over a verified bag grid.
        return hovered;
    }
}
