using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private readonly Dictionary<string,string> tabPerformanceLabels=[];
    // Shared by both designs. Add feature sections here, never to one skin only.
    private List<(string Id, string Label, Action Draw)> CompanionTabs()
    {
        var tabs = new List<(string Id, string Label, Action Draw)>
        {
            ("housing", "My Empire###equinox-housing", DrawHousing),
        };
        foreach (var profile in config.SharedRoster?.People ?? [])
            tabs.Add(("person:" + profile.Id, profile.Name.Replace("##", "") + "###person-" + profile.Id, () => DrawSharedPerson(profile)));
        tabs.Add(("planting", "Gardening###equinox-planting", DrawPlantingOverview));
        tabs.Add(("submarines", "Submarines###equinox-submarines", DrawSubmarinesTab));
        tabs.Add(("ventures", "Auto Ventures###equinox-ventures", DrawVentureTab));
        if(config.EnableQuickLoot)tabs.Add(("quickloot", "QuickLoot###equinox-quickloot", DrawQuickLoot));
        if(config.EnableFollowThem)tabs.Add(("followthem", "Helper###equinox-followthem", DrawHelperPanel));
        tabs.Add(("settings", "Settings###equinox-settings", DrawSettings));
        return tabs;
    }
    private List<string> CompanionTabOrder(List<(string Id, string Label, Action Draw)> tabs)
    {
        config.TabOrder ??= [];
        // Repair the old person-at-end layout once; retain subsequent user ordering.
        var order = TabOrderPolicy.Reconcile(config.TabOrder,tabs.Select(t=>t.Id),config.TabOrderVersion<1);
        if(config.TabOrderVersion<1){config.TabOrderVersion=1;config.TabOrder=order;SaveConfiguration();}
        return order;
    }
    // Identical feature execution and performance reporting in blue and classic.
    private void DrawCompanionSection(string id, Action draw)
    {
        if(!tabPerformanceLabels.TryGetValue(id,out var stage))tabPerformanceLabels[id]=stage="Section: "+id;
        var started=System.Diagnostics.Stopwatch.GetTimestamp();
        try{draw();}finally{RecordPerformanceElapsed(stage,started);}
    }
    private void DrawOrderedTabs()
    {
        var tabs = CompanionTabs();
        var order = CompanionTabOrder(tabs);
        // ImGui appends late-arriving tabs regardless of submission order. Recreate the
        // bar when the roster's tab membership changes, then restore the saved order.
        var tabBarId="CompanionSections-v2-"+string.Join("|",tabs.Select(t=>t.Id));
        if (!ImGui.BeginTabBar(tabBarId, ImGuiTabBarFlags.Reorderable)) return;
        var ids = new Dictionary<uint, string>();
        foreach (var tab in tabs.OrderBy(t => order.IndexOf(t.Id)))
        {
            var category=tab.Id=="housing"||tab.Id.StartsWith("person:")?"characters":tab.Id=="planting"?"gardening":tab.Id=="submarines"?"submarines":tab.Id=="ventures"?"retriever-goddess":null;
            var label=category is null?tab.Label:new string(' ',(int)Math.Ceiling((ImGui.GetFontSize()+5)/Math.Max(1,ImGui.CalcTextSize(" ").X)))+tab.Label;
            ids[ImGui.GetID(label)] = tab.Id;
            var flags=tab.Id=="settings"?ImGuiTabItemFlags.Trailing|ImGuiTabItemFlags.NoReorder:ImGuiTabItemFlags.None;
            if(tab.Id=="quickloot"&&quickLootSelectTab){flags|=ImGuiTabItemFlags.SetSelected;quickLootSelectTab=false;}
            if(tab.Id=="followthem"&&followThemSelectTab){flags|=ImGuiTabItemFlags.SetSelected;followThemSelectTab=false;}
            if(tab.Id=="settings"&&settingsSelectTab)flags|=ImGuiTabItemFlags.SetSelected;
            var active=ImGui.BeginTabItem(label,flags);
            if(active&&tab.Id=="settings")settingsSelectTab=false;
            if(category is not null){var at=ImGui.GetItemRectMin();var max=ImGui.GetItemRectMax();var size=Math.Min(ImGui.GetFontSize()+2,max.Y-at.Y-2);var draw=ImGui.GetWindowDrawList();draw.PushClipRect(at,max,true);var corner=at+new Vector2(ImGui.GetStyle().FramePadding.X,(max.Y-at.Y-size)/2);if(tab.Id=="ventures")DrawVentureIcon(corner,new Vector2(size));else GardenImage("assets/category-icons/"+category+".png",corner,new Vector2(size));draw.PopClipRect();}
            if(!active)continue;
            if(ImGui.BeginChild("TabContent##"+tab.Id,Vector2.Zero,false))
            {
                DrawCompanionSection(tab.Id, tab.Draw);
            }
            ImGui.EndChild();
            ImGui.EndTabItem();
        }
        // ImGui reordering is transient: persist its actual visual order in plugin config.
        var bar = ImGui.GetCurrentContext().CurrentTabBar;
        var visible = new List<string>();
        for (var i = 0; i < bar.Tabs.Size; i++)
            if (ids.TryGetValue(bar.Tabs[i].ID, out var id)) visible.Add(id);
        if (visible.Count == tabs.Count && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            var index = 0;
            var persisted = order.Select(id => visible.Contains(id) ? visible[index++] : id).ToList();
            if (!config.TabOrder.SequenceEqual(persisted))
            {
                config.TabOrder = persisted;
                SaveConfiguration();
            }
        }
        ImGui.EndTabBar();
    }
}



