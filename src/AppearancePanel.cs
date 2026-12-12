using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private bool GoddessAppearance => config.Appearance?.GoddessBlue == true;
    private bool TestingInCompanion => GoddessAppearance && mainWindow is { IsOpen: true } && config.CompanionSection == "testing";
    private void SetAppearance(bool goddessBlue)
    {
        config.Appearance = AppearancePolicy.Choose(goddessBlue);
        SaveConfiguration();
    }
    private void DrawAppearanceSettings()
    {
        ImGui.TextUnformatted("Window design");
        if (ImGui.RadioButton("Goddess blue · compact menu", GoddessAppearance)) SetAppearance(true);
        if (ImGui.RadioButton("Classic Dalamud · tabs", !GoddessAppearance)) SetAppearance(false);
        var collapsed=config.CompanionMenuCollapsed;
        if(ImGui.Checkbox("Icons-only menu",ref collapsed)){config.CompanionMenuCollapsed=collapsed;SaveConfiguration();}
        SettingsHelp("Applies to Equinox windows on this installation. Both designs use the same features and updates. Pairing, window positions, minimised icons and gameplay settings are kept. Resize windows by dragging their edges. Your choice stays saved after updates.", false);
        if (ImGui.Button("Open welcome & choose design")) welcomeWindow.IsOpen = true;
        ImGui.Separator();
        ImGui.TextUnformatted("Menu order");
        SettingsHelp("Move sections up or down here. The same order is used by classic tabs. Settings stays at the end.");
        var tabs = CompanionTabs();
        var order = CompanionTabOrder(tabs);
        var shown = tabs.Where(t => t.Id != "settings").OrderBy(t => order.IndexOf(t.Id)).ToArray();
        for (var i = 0; i < shown.Length; i++)
        {
            var tab = shown[i]; ImGui.PushID(tab.Id);
            ImGui.BeginDisabled(i == 0);
            if (ImGui.SmallButton("Up")) MoveSection(tab.Id, shown[i - 1].Id);
            ImGui.EndDisabled(); ImGui.SameLine(); ImGui.BeginDisabled(i == shown.Length - 1);
            if (ImGui.SmallButton("Down")) MoveSection(tab.Id, shown[i + 1].Id);
            ImGui.EndDisabled(); ImGui.SameLine(); ImGui.TextUnformatted(tab.Label.Split("###")[0]); ImGui.PopID();
        }
        void MoveSection(string first, string second)
        {
            var a = order.IndexOf(first); var b = order.IndexOf(second);
            (order[a], order[b]) = (order[b], order[a]); config.TabOrder = order; SaveConfiguration();
        }
    }
    private static void SameLineIfFits(float width)
    {
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        if (ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X + width <= right) ImGui.SameLine();
    }
    private static float ButtonWidth(string label) => ImGui.CalcTextSize(label).X + 2 * ImGui.GetStyle().FramePadding.X;
    private void SelectCompanionSection(string id)
    {
        if (config.CompanionSection == id) return;
        config.CompanionSection = id;
        if (id == "testing") testingNext = default;
        SaveConfiguration();
    }
    private void DrawGoddessCompanion()
    {
        if (configurationError.Length > 0) ImGui.TextWrapped(configurationError);
        var font = ImGui.GetFontSize();
        var iconsOnly = config.CompanionMenuCollapsed;
        var menuWidth = font * (iconsOnly ? 2.25f : 7.75f);
        var iconSize = MathF.Round(font * 1.65f);
        if (ImGui.BeginTable("CompactCompanionHeader", 2, ImGuiTableFlags.SizingStretchProp))
        {
            var houses = CurrentHouseShortcuts();
            ImGui.TableSetupColumn("Status",ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Shortcuts", ImGuiTableColumnFlags.WidthFixed, (houses.Length + 2) * iconSize + (houses.Length + 1) * ImGui.GetStyle().ItemSpacing.X);
            ImGui.TableNextColumn();
            var emblem = Textures.GetFromFile(Path.Combine(Pi.AssemblyLocation.DirectoryName!, "icon.png")).GetWrapOrDefault();
            if (emblem is not null)
            {
                if (iconsOnly) ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Floor((menuWidth - iconSize) / 2));
                ImGui.Image(emblem.Handle, new Vector2(iconSize));
            }
            else ImGui.TextColored(new Vector4(.57f, .79f, 1, 1), "EQUINOX");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Equinox Companion " + CompanionVersion);
            ImGui.SameLine();
            if (emblem is not null) ImGui.SetCursorPosY(ImGui.GetCursorPosY() + MathF.Floor((iconSize - ImGui.GetTextLineHeight()) / 2));
            DrawSharedStatus();
            ImGui.TableNextColumn();
            foreach (var house in houses) { DrawHouseShortcut(house, iconSize); ImGui.SameLine(); }
            DrawHeaderShortcut(false, iconSize); ImGui.SameLine(); DrawHeaderShortcut(true, iconSize);
            ImGui.EndTable();
        }
        ImGui.Separator();
        var tabs = CompanionTabs();
        var order = CompanionTabOrder(tabs);
        if (settingsSelectTab) { SelectCompanionSection("settings"); settingsSelectTab = false; }
        if (quickLootSelectTab) { SelectCompanionSection("quickloot"); quickLootSelectTab = false; }
        if (followThemSelectTab) { SelectCompanionSection("followthem"); followThemSelectTab = false; }
        var selected = AppearancePolicy.SelectSection(config.CompanionSection, tabs.Select(t => t.Id).Append("testing"));
        var rowHeight = iconsOnly ? iconSize + 2 : font + 6;
        ImGui.BeginChild("CompanionMenu", new Vector2(menuWidth, 0), false);
        var menuHeight = Math.Max(1, ImGui.GetContentRegionAvail().Y - rowHeight - ImGui.GetStyle().ItemSpacing.Y * 2);
        if (ImGui.BeginChild("CompanionMenuRows", new Vector2(0, menuHeight), false))
        {
            foreach (var tab in tabs.Where(t => t.Id != "settings").OrderBy(t => order.IndexOf(t.Id)))
            {
                var category = tab.Id == "planting" ? "gardening" : tab.Id == "submarines" ? "submarines" : tab.Id=="ventures"?"retriever-goddess":"characters";
                MenuRow(tab.Id, tab.Label.Split("###")[0], category, () => SelectCompanionSection(tab.Id));
            }
            ImGui.Separator();
            MenuRow("adventure", "Adventure", "adventure", OpenAdventure);
            MenuRow("bids", "Housing bids", "housing-bids", OpenBidSearch);
            MenuRow("testing", "Testing", "adventure", () => SelectCompanionSection("testing"));
        }
        ImGui.EndChild();
        MenuRow("settings", "Settings", "options", OpenSettings);
        ImGui.EndChild(); ImGui.SameLine(0,font*.18f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,Vector2.Zero);
        if(ImGui.BeginChild("CompanionMenuDivider",new Vector2(font*.9f,0),false,ImGuiWindowFlags.NoScrollbar|ImGuiWindowFlags.NoScrollWithMouse))
        {
            var width=ImGui.GetContentRegionAvail().X;var height=font*2.6f;
            ImGui.SetCursorPosY(ImGui.GetCursorPosY()+Math.Max(0,(ImGui.GetContentRegionAvail().Y-height)/2));
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,Vector2.Zero);
            if(ImGui.Button((iconsOnly?">":"<")+"###ToggleCompanionMenu",new Vector2(width,height)))
            {config.CompanionMenuCollapsed=!iconsOnly;SaveConfiguration();}
            ImGui.PopStyleVar();
            if(ImGui.IsItemHovered())ImGui.SetTooltip(iconsOnly?"Expand menu · show icons and names":"Collapse menu · keep only icons. This choice stays saved when resizing.");
        }
        ImGui.EndChild();ImGui.PopStyleVar();ImGui.SameLine(0,font*.18f);
        if (ImGui.BeginChild("CompanionSection##" + selected, Vector2.Zero, false))
        {
            var draw = selected == "testing" ? (Action)DrawTesting : tabs.First(t => t.Id == selected).Draw;
            DrawWindowWithLauncher(draw, selected);
        }
        ImGui.EndChild();
        void MenuRow(string id, string label, string category, Action action)
        {
            var at = ImGui.GetCursorScreenPos();
            var width = ImGui.GetContentRegionAvail().X;
            if (ImGui.Selectable("##menu-" + id, selected == id, ImGuiSelectableFlags.None, new Vector2(width, rowHeight))) action();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(label);
            var list = ImGui.GetWindowDrawList();
            list.PushClipRect(at, at + new Vector2(width, rowHeight), true);
            // A scrollbar can reduce the available width in short windows.
            var side = iconsOnly ? Math.Clamp(width, 1, iconSize) : rowHeight - 2;
            var corner = at + (iconsOnly
                ? new Vector2(MathF.Floor((width - side) / 2), MathF.Floor((rowHeight - side) / 2))
                : new Vector2(2, 1));
            if (id == "ventures") DrawVentureIcon(corner, new Vector2(side));
            else GardenImage("assets/category-icons/" + category + ".png", corner, new Vector2(side));
            if (!iconsOnly) list.AddText(at + new Vector2(rowHeight + 4, 3), ImGui.GetColorU32(ImGuiCol.Text), label);
            list.PopClipRect();
        }
    }
}
