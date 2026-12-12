using System.Numerics;
using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private readonly UiProjectionCache<SharedHouse[]> houseShortcutCache = new(1000);
    private SharedHouse[] CurrentHouseShortcuts() => houseShortcutCache.Get(config.SharedRoster,
        Player.IsLoaded ? Player.ContentId.ToString() : "", Environment.TickCount64,
        () => HouseShortcutSelection.For(Player.IsLoaded ? ReadActor() : null, config.SharedRoster?.People ?? []));
    private void DrawHouseShortcut(SharedHouse house,float size)
    {
        if(HouseShortcutSelection.TravelCommand(house) is not {} command)return;
        var now=DateTimeOffset.UtcNow;var fc=command=="fc";var at=ImGui.GetCursorScreenPos();
        var switching=!Player.IsLoaded||now<characterSwitchUntil||assignedLogin!=null;
        ImGui.BeginDisabled(switching);
        var clicked=ImGui.InvisibleButton((fc?"FC house":"Private house")+"###house-shortcut-"+house.Id,new Vector2(size));
        var hovered=ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        ImGui.EndDisabled();
        var band=house.Paused?HousingBand.Unknown:HousingStatus.Band(house.LastEntry,now);var draw=ImGui.GetWindowDrawList();
        draw.AddRectFilled(at,at+new Vector2(size),hovered?0xff534735:0x99312720,5);
        GardenImage("assets/category-icons/"+(fc?"fc-house":"private-house")+".png",at+new Vector2(2),new Vector2(size-4));
        if(HouseShortcutSelection.Checked(house,now))DrawFashionCheck(at,size);
        draw.AddRect(at,at+new Vector2(size),ImGui.ColorConvertFloat4ToU32(BandColour(band)),5,ImDrawFlags.None,2);
        if(hovered){ImGui.BeginTooltip();ImGui.PushTextWrapPos(ImGui.GetFontSize()*28);
            ImGui.TextUnformatted(fc?"FC House · "+house.FcName:"Private House · "+house.OwnerName);
            ImGui.TextWrapped(house.Name+" · "+house.World+" · "+house.District+$" W{house.Ward} P{house.Plot}");
            ImGui.TextColored(BandColour(band),house.Paused?"Demolition marked suspended":BandLabel(band));
            ImGui.TextWrapped(HouseShortcutSelection.Checked(house,now)?"Checked · qualifying interior visit within the last 7 days":"Unchecked · no qualifying interior visit in the last 7 days");
            ImGui.TextWrapped(house.LastEntry is {} last?$"Last qualifying entry: {DisplayTime.Local(last)}\n45-day estimate: {DisplayTime.Local(last.AddDays(45))}":"No qualifying entry recorded.");
            ImGui.TextWrapped(house.Paused?"Demolition marked suspended in Journal.":fc?"A linked FC member must enter the interior. Touching the placard does not reset the timer.":"The private owner must enter the interior. Touching the placard does not reset the timer.");
            ImGui.TextDisabled(switching?"Wait for character login to finish.":$"Click to travel to the plot with /et {command}.");ImGui.PopTextWrapPos();ImGui.EndTooltip();}
        // The header is cached. Recheck the active character before using a personal estate shortcut.
        if(clicked&&!switching&&EstateTravelCommand.Parse(command) is {} destination&&
            HouseShortcutSelection.For(ReadActor(),config.SharedRoster?.People??[]).Any(h=>h.Id==house.Id&&h.Type==house.Type))
            StartEstateTravelCommand(destination);
    }
}
