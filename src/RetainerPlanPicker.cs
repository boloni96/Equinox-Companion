using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.IoC;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    [PluginService] internal static INotificationManager RetrievalNotifications { get; private set; }=null!;
    private bool retrievalPickItems;private uint retrievalPickLast;private int retrievalPickAction;
    private bool OrganizerSelectionBusy=>gearRouting||armoireRunning||craftingWithdrawalPending||retrievalRun.Running||organizeRunning||chestRunning||sellerRun.Running||TraderRunning||retainerGilRunning;
    private int OrganizerHoverSelectionAction(uint item,bool protectedItem)
    {
        if(protectedItem||OrganizerSelectionBusy||duplicateExclusionsOpen||!ImGui.IsItemHovered()||ImGui.GetIO().WantTextInput||ImGui.IsAnyItemActive())return 0;
        var io=ImGui.GetIO();
        if(io.KeyCtrl || io.KeyShift==io.KeyAlt)return 0;
        return RouteInventoryHover(item,io.KeyShift?1:-1);
    }

    // Consume the gesture even when the plan already matches it. Only a
    // nonzero return value may change the current view's temporary selection.
    private int RouteInventoryHover(uint item,int action)
    {
        if (linkedPending != null || (linkedSelected != null && editingPlanItems)) return 0;
        var pick=organizerPlanRows.InventoryHover(editingPlanItems,retrievalItems,item,action);
        if(pick==PlanHoverAction.SelectInventory)return action;
        if(pick==PlanHoverAction.Ignore)return 0;
        var name=MyInventoryName(item);
        retrievalError="";
        if(pick==PlanHoverAction.Remove)RemovePlanItem(item);
        else if(removedPlanItem?.Item.ItemId!=item || !UndoPlanRemoval()){
            retrievalItems=[..retrievalItems,OrganizerPlanRows.InventoryEntry(item,name,retrievalQuantity,retrievalEntrust)];
            retrievalSelected.Add(item);
            removedPlanItem=null;
            SavePlanItemChanges();
        }
        if(retrievalError.Length==0){
            var plan=retrievalEditingPreset??"Unsaved list";
            var message=(action>0?"Added to ":"Removed from ")+plan+" · "+name;
            RetrievalNotifications.AddNotification(new Notification{Title=plan,Content=message,MinimizedText=message,Type=NotificationType.Info,InitialDuration=TimeSpan.FromSeconds(1.5),HardExpiry=DateTime.UtcNow.AddSeconds(2)});
        }
        return 0;
    }
    private void PickOrganizerRow(uint item,string name,uint recipe=0)
    {
        if(!ImGui.IsItemHovered()||ImGui.GetIO().WantTextInput||craftingWithdrawalPending||retrievalRun.Running||organizeRunning||chestRunning)return;
        if(duplicateExclusionsOpen||linkedSelected!=null||linkedPending!=null)return;
        var io=ImGui.GetIO();var exists=retrievalItems.Any(x=>x.ItemId==item);string message;
        if(io.KeyShift&&!io.KeyAlt&&!exists){AddRetrieval([new(item,name,retrievalQuantity,recipe)]);message="Added "+name;}
        else if(io.KeyAlt&&!io.KeyShift&&exists){RemovePlanItem(item);message="Removed "+name;}
        else return;
        RetrievalNotifications.AddNotification(new Notification{Title=retrievalName,Content=message,MinimizedText=message,Type=NotificationType.Info,InitialDuration=TimeSpan.FromSeconds(1.5),HardExpiry=DateTime.UtcNow.AddSeconds(2)});
    }
    private unsafe void DrawRetrievalPicker()
    {
        if(linkedSelected != null || linkedPending != null){ImGui.TextDisabled("Shared plans update from their original client.");return;}
        if(TradeInventoryPickerOpen)ImGui.TextDisabled("Inventory shortcuts go to Gil & Item Trader");
        else if(retrieverWindow.IsOpen)ImGui.TextDisabled("Inventory shortcuts active · Shift add / Alt remove");
        else ImGui.Checkbox("Pick inventory items · Shift add / Alt remove",ref retrievalPickItems);
        if(ImGui.IsItemHovered())ImGui.SetTooltip(TradeInventoryPickerOpen
            ? "Close or minimize the Trader to use bag shortcuts in Organizer."
            : editingPlanItems
            ? "Shift-hover adds an item to the open plan. Alt-hover removes it. Done editing restores temporary selection."
            : "Shift-hover selects the available bag quantity. Alt-hover removes it from Temporary. Choose Edit plan to change a plan instead. Shortcuts pause during transfers and text entry.");
    }
    private unsafe int NativeInventoryHoverAction(bool respectMouseCapture)
    {
        var io = ImGui.GetIO();
        if (!Player.IsLoaded || OrganizerSelectionBusy || io.WantTextInput || ImGui.IsAnyItemActive() ||
            (respectMouseCapture && io.WantCaptureMouse)) return 0;
        var focused = ShortcutKeyboard.OwnGameFocused();
        if (!focused) return 0;
        var action = TradeInventoryHover.Action(ShortcutKeyboard.Down(0x10, focused),
            ShortcutKeyboard.Down(0x12, focused), ShortcutKeyboard.Down(0x11, focused));
        if (action == 0) return 0;
        var ui = RaptureAtkModule.Instance();
        return ui == null || ui->IsTextInputActive() ? 0 : action;
    }
    private void TickRetrievalPicker()
    {
        // One owner for native hovers, regardless of the order the windows draw in.
        var blocked=TradeInventoryPickerOpen||(!duplicateExclusionsOpen&&!retrieverWindow.IsOpen&&!retrievalPickItems);
        var action=blocked?0:NativeInventoryHoverAction(editingPlanItems&&!duplicateExclusionsOpen);
        var item=ItemContextPolicy.Normalize(GameGui.HoveredItem);
        if(action==0||item==0){retrievalPickLast=0;retrievalPickAction=0;return;}
        if(item==retrievalPickLast&&action==retrievalPickAction)return;
        retrievalPickLast=item;retrievalPickAction=action;
        if(retrievalCatalog==null||!retrievalCatalog.Names.TryGetValue(item,out var name))return;
        if(duplicateExclusionsOpen){
            var changed=action>0?config.DuplicateDepositExclusions.Add(item):config.DuplicateDepositExclusions.Remove(item);
            if(changed){
                SaveConfiguration();var notice=(action>0?"Excluded ":"Allowed duplicates for ")+name;
                RetrievalNotifications.AddNotification(new Notification{Title="Duplicate exclusions",Content=notice,MinimizedText=notice,Type=NotificationType.Info,InitialDuration=TimeSpan.FromSeconds(1.5),HardExpiry=DateTime.UtcNow.AddSeconds(2)});
            }
            return;
        }
        EnsureMyInventoryCharacter();
        RefreshGearSetProtection();
        if(action>0&&OrganizerGearProtected(item)){retrievalError=OrganizerGearProtectionLabel(item);return;}
        if(RouteInventoryHover(item,action)==0)return;
        var stock=action>0?OrganizerInventory(false,false).Concat(OrganizerInventory(false,true)):Array.Empty<ChestStack>();
        if(!TemporaryInventorySelection.Pick(myInventorySelected,item,action,stock))return;
        myInventoryRefresh=default;
        var message=(action>0?"Selected ":"Removed ")+name;
        RetrievalNotifications.AddNotification(new Notification{Title="Temporary inventory selection",Content=message,MinimizedText=message,Type=NotificationType.Info,InitialDuration=TimeSpan.FromSeconds(1.5),HardExpiry=DateTime.UtcNow.AddSeconds(2)});
    }
}
