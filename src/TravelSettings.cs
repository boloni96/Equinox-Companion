using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private void DrawTravelSettings()
    {
        DrawTravelExclusions();
        var mapTravel=config.MapAethernetTravel;
        if(ImGui.Checkbox("Click map shards to travel",ref mapTravel)){config.MapAethernetTravel=mapTravel;SaveConfiguration();}
        SameLineIfFits(32);
        WorkshopInfoHint("Choose a residential shard in this ward or an attuned city shard on the area map or minimap. Companion uses a nearby aetheryte when possible. For another city, it teleports to the main crystal first. Long-distance aetheryte clicks keep the game’s teleport prompt. This option starts off.");
        ImGui.TextWrapped("Enable map clicks in only one travel plugin.");
        if(mapTravel)ImGui.TextWrapped("Last map click: "+mapTravelLastResult);
        var nearby=config.NearbyTravelMenu;
        if(ImGui.Checkbox("Nearby travel menu",ref nearby)){config.NearbyTravelMenu=nearby;SaveConfiguration();}
        SameLineIfFits(32);
        WorkshopInfoHint("Show shortcuts near usable aetherytes, shards and transport NPCs. This option starts off.");
        var position=Math.Clamp(config.NearbyTravelMenuPosition,0,4);
        ImGui.SetNextItemWidth(180);
        if(ImGui.Combo("Menu position",ref position,"Top\0Bottom\0Left\0Right\0Free position\0")){config.NearbyTravelMenuPosition=position;SaveConfiguration();}
        var suggestions=config.TravelCommandSuggestions;
        if(ImGui.Checkbox("Show /et command suggestions",ref suggestions)){config.TravelCommandSuggestions=suggestions;SaveConfiguration();}
        SameLineIfFits(32);
        WorkshopInfoHint("Click a suggestion or use Ctrl+1–9 to fill the command. Press Enter to travel. This option starts off.");
        ImGui.Separator();
        ImGui.TextUnformatted("Ordinary travel");
        var city=Math.Clamp(config.TravelCity,0,3);
        ImGui.SetNextItemWidth(220);
        if(ImGui.Combo("Travel city",ref city,"Automatic\0Limsa Lominsa\0Gridania\0Ul'dah\0")){config.TravelCity=city;SaveConfiguration();}
        SameLineIfFits(32);
        WorkshopInfoHint("Gridania is the default World Visit city for house visits, gardening and ordinary travel. Companion reuses nearby main aetherytes and picks an unlocked city if your preference is locked. Direct estate teleports still go straight to the estate.");
        ImGui.Separator();ImGui.TextUnformatted("Shopping travel");
        SameLineIfFits(32);
        WorkshopInfoHint("Shopping lists use their own city and arrival point. The default city is Limsa Lominsa.");
        DrawShoppingDestination();
    }
}
