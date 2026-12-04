using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private FleetAccess KnownFleetAccess(SharedCharacter c) =>
        config.FleetAccessRecords.GetValueOrDefault(c.FcId + "/" + c.Id) ?? new();

    private void RecordFleetAccess(string fc, bool? launch = null, int? chestMask = null)
    {
        var c = CurrentSharedCharacter();
        if (c == null || c.FcId != fc || c.FcMember == false) return;
        var previous = KnownFleetAccess(c);
        var next = new FleetAccess(launch ?? previous.Launch, chestMask ?? previous.ChestMask);
        if (next == previous) return;
        config.FleetAccessRecords[fc + "/" + c.Id] = next;
        voyageBudgetText.Clear();
        SaveConfiguration();
    }

    private static unsafe bool? FleetChoiceEnabled(AtkUnitBase* menu, int index)
    {
        if (menu == null || !menu->IsReady || index < 0) return null;
        var list = ((AddonSelectString*)menu)->PopupMenu.PopupMenu.List;
        if (list == null || !list->IsItemInteractionEnabled || index >= list->ListLength) return null;
        return !list->GetItemDisabledState(index);
    }
}
