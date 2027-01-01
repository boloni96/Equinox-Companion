using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private static bool escapePopupWasOpen,escapeWasDown,escapeRequested;
    private static int escapeMinimizedFrame = -1;
    private string? draggedLauncher;
    private readonly HashSet<string> minimizedLaunchers = [];
    private string? pendingLauncher;
    private double launcherClickAt;
    // PostDraw runs after ImGui.End, including collapsed windows. Query this
    // window explicitly: IsWindowCollapsed() here would read the parent window.
    private static void HandleNativeCollapse(Window window, Action? minimize)
    {
        if (!window.IsOpen || minimize is null) return;
        var native = ImGuiP.FindWindowByName(window.WindowName);
        var escape=window.IsFocused && escapeRequested &&
            escapeMinimizedFrame!=ImGui.GetFrameCount() && !escapePopupWasOpen &&
            !ImGui.IsPopupOpen("",ImGuiPopupFlags.AnyPopupId|ImGuiPopupFlags.AnyPopupLevel);
        if((native.IsNull || !native.Collapsed) && !escape)return;
        if(escape){escapeMinimizedFrame=ImGui.GetFrameCount();Keys[Dalamud.Game.ClientState.Keys.VirtualKey.ESCAPE]=false;}
        ImGui.SetWindowCollapsed(window.WindowName, false, ImGuiCond.Always);
        minimize();
    }
    private void MinimizeLauncher(string name)
    {
        if (!OptionalToolAvailable(name)) { ForgetOptionalLauncher(name); return; }
        minimizedLaunchers.Add(name);
        if(name == "Companion") { mainWindow.IsOpen=false; visible=false; }
        else if(name == "Where is it cheapest?") marketWindow.IsOpen=false;
        else if(name=="Equinox Market")equinoxMarketWindow.IsOpen=false;
        else if(name=="Equinox Seller")sellerWindow.IsOpen=false;
        else if(name=="Equinox Organizer")retrieverWindow.IsOpen=false;
        else if(name=="Gil Trader")gilTraderWindow.IsOpen=false;
        else if(name=="Item Delivery" && deliveryWindow!=null)deliveryWindow.IsOpen=false;
        else if(name == "Do I already have it?") itemSearchWindow.IsOpen=false;
        else if(name == "Fashion Report") fashionWindow.IsOpen=false;
        else if(name=="Planting")plantingWindow.IsOpen=false;
        else if(name=="Testing")testingWindow.IsOpen=false;
        else if(name=="Adventure")adventureWindow.IsOpen=false;
        else if(name=="Auto Ventures")ventureWindow.IsOpen=false;
        else if(name=="Submarines")submarineWindow.IsOpen=false;
        else if(name=="Helper")companionHelperWindow.IsOpen=false;
        else if(name=="Housing bids")bidWindow.IsOpen=false;
        else if(name=="Welcome")welcomeWindow.IsOpen=false;
        else if(name=="New Character"){registrationDeferred=true;registrationWindow.IsOpen=false;}
    }
    private void LauncherClick(string name)
    {
        var now=ImGui.GetTime();
        if(pendingLauncher==name && now-launcherClickAt<=ImGui.GetIO().MouseDoubleClickTime)
        { pendingLauncher=null; minimizedLaunchers.Remove(name); if(name=="Gil Trader")CloseGilTraderPanel(); }
        else { pendingLauncher=name; launcherClickAt=now; }
    }
    private readonly FloatingLauncherLayout floatingLayout = new();
    private void DrawFloatingLaunchers()
    {
        if(companionHelperWindow.IsOpen)minimizedLaunchers.Remove("Helper");
        if(submarineWindow.IsOpen)minimizedLaunchers.Remove("Submarines");
        if(ventureWindow.IsOpen)minimizedLaunchers.Remove("Auto Ventures");
        if(equinoxMarketWindow.IsOpen)minimizedLaunchers.Remove("Equinox Market");
        if(sellerWindow.IsOpen)minimizedLaunchers.Remove("Equinox Seller");
        if(gilTraderWindow.IsOpen)minimizedLaunchers.Remove("Gil Trader");
        if(retrieverWindow.IsOpen)minimizedLaunchers.Remove("Equinox Organizer");
        if(deliveryWindow?.IsOpen==true)minimizedLaunchers.Remove("Item Delivery");
        if(mainWindow.IsOpen) minimizedLaunchers.Remove("Companion");
        if(fashionWindow.IsOpen) minimizedLaunchers.Remove("Fashion Report");
        if(plantingWindow.IsOpen) minimizedLaunchers.Remove("Planting");
        if(itemSearchWindow.IsOpen)minimizedLaunchers.Remove("Do I already have it?");
        if(marketWindow.IsOpen)minimizedLaunchers.Remove("Where is it cheapest?");
        if(testingWindow.IsOpen)minimizedLaunchers.Remove("Testing");
        if(adventureWindow.IsOpen)minimizedLaunchers.Remove("Adventure");
        if(bidWindow.IsOpen)minimizedLaunchers.Remove("Housing bids");
        if(welcomeWindow.IsOpen)minimizedLaunchers.Remove("Welcome");
        if(registrationWindow.IsOpen || !Player.IsLoaded || registrationSnapshot==null)minimizedLaunchers.Remove("New Character");
        if (minimizedLaunchers.Count > 0)
        {
            var viewport = ImGui.GetMainViewport();
            var scale = HelperInCutscene() ? .5f : 1f;
            floatingLayout.Arrange(minimizedLaunchers, config.FloatingLaunchers, viewport.Size, scale, draggedLauncher);
            DrawLauncher("Auto Ventures", null, scale);
            DrawLauncher("Submarines", "garden-art/assets/category-icons/submarines.png", scale);
            DrawLauncher("Helper", "icon.png", scale);
            DrawLauncher("Equinox Organizer", GoddessAppearance?"garden-art/assets/category-icons/retriever-goddess.png":"garden-art/assets/category-icons/retriever.png", scale);
            DrawLauncher("Item Delivery", "garden-art/assets/category-icons/sharing.png", scale);
            DrawLauncher("Gil Trader", "garden-art/assets/category-icons/gil-trader.png", scale);
            DrawLauncher("Equinox Market", "garden-art/assets/category-icons/market.png", scale);
            DrawLauncher("Equinox Seller", "garden-art/assets/category-icons/seller.png", scale);
            DrawLauncher("Testing", "garden-art/assets/category-icons/adventure.png", scale);
            DrawLauncher("Adventure", "garden-art/assets/category-icons/adventure.png", scale);
            DrawLauncher("Housing bids", "garden-art/assets/category-icons/housing-bids.png", scale);
            DrawLauncher("Where is it cheapest?", "garden-art/assets/category-icons/market-search.png", scale);
            DrawLauncher("Do I already have it?", "garden-art/assets/category-icons/item-search.png", scale);
            DrawLauncher("Companion", "icon.png", scale);
            DrawLauncher("Fashion Report", "garden-art/assets/category-icons/fashion-report.png", scale);
            DrawLauncher("Planting", "garden-art/assets/category-icons/gardening.png", scale);
            DrawLauncher("Welcome", "icon.png", scale);
            DrawLauncher("New Character", "icon.png", scale);
        }
        if(pendingLauncher is {} pending && ImGui.GetTime()-launcherClickAt>ImGui.GetIO().MouseDoubleClickTime && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            pendingLauncher=null;
            if(minimizedLaunchers.Contains(pending))
            {
                if(pending=="Where is it cheapest?")marketWindow.IsOpen=true;
                else if(pending=="Equinox Market")OpenEquinoxMarket();
                else if(pending=="Equinox Seller")OpenEquinoxSeller();
                else if(pending=="Equinox Organizer")OpenRetriever();
                else if(pending=="Item Delivery")OpenItemDelivery();
                else if(pending=="Gil Trader")OpenGilTrader();
                else if(pending=="Do I already have it?")itemSearchWindow.IsOpen=true;
                else if(pending=="Testing")OpenTesting();
                else if(pending=="Adventure")OpenAdventure();
                else if(pending=="Auto Ventures")OpenVentures();
                else if(pending=="Submarines")OpenSubmarines();
                else if(pending=="Helper")companionHelperWindow.IsOpen=true;
                else if(pending=="Housing bids")bidWindow.IsOpen=true;
                else if(pending=="Companion") Open();
                else if(pending=="Fashion Report") fashionWindow.OpenReport();
                else if(pending=="Planting")OnPlantingCommand("/gardening", "");
                else if(pending=="Welcome")welcomeWindow.IsOpen=true;
                else if(pending=="New Character")registrationWindow.IsOpen=true;
                if(pending!="Planting" || plantingWindow.IsOpen) minimizedLaunchers.Remove(pending);
            }
        }
    }
    private void DrawLauncher(string name, string? artwork, float scale)
    {
        if (!OptionalToolAvailable(name)) { ForgetOptionalLauncher(name); return; }
        if (!minimizedLaunchers.Contains(name)) return;
        var slot = FloatingLauncherSlot.All[name];
        var o = slot.Options(config.FloatingLaunchers);
        Vector2 Size(float x, float y) => new(x*scale, y*scale);
        var viewport = ImGui.GetMainViewport();
        var position = viewport.Pos + floatingLayout[name];
        ImGui.SetNextWindowPos(position, ImGuiCond.Always);
        ImGui.SetNextWindowSize(Size(68, 68), ImGuiCond.Always);
        ImGui.SetNextWindowBgAlpha(0);
        var flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoScrollWithMouse;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        if (ImGui.Begin(slot.WindowId, flags))
        {
            var p = ImGui.GetWindowPos(); var draw = ImGui.GetWindowDrawList();
            if (o.Blur) ImGuiHelpers.PrependBlurBehind(draw, p, p + Size(64,64), 12, 10, Vector4.Zero, Vector4.Zero, 0);
            var tint = ImGui.ColorConvertFloat4ToU32(new Vector4(1, 1, 1, o.Opacity));
            if (artwork is not null)
            {
                var tex = Textures.GetFromFile(Path.Combine(Pi.AssemblyLocation.DirectoryName!, artwork)).GetWrapOrDefault();
                if (tex is not null) draw.AddImage(tex.Handle, p + Size(2,2), p + Size(62,62), Vector2.Zero, Vector2.One, tint);
                else if (name == "Item Delivery") DrawDeliveryFallback(p, scale, o.Opacity);
            }
            else if(name=="Auto Ventures")DrawVentureIcon(p+Size(2,2),Size(60,60),tint);
            else if(name=="Where is it cheapest?")DrawMarketSearchIcon(p,Size(64,64),o.Opacity);
            else if(name=="Do I already have it?")DrawItemSearchIcon(p,Size(64,64),o.Opacity);
            else
            {
                // A clear hanger silhouette; it stays crisp at every UI scale.
                var gold = ImGui.ColorConvertFloat4ToU32(new Vector4(1, .79f, .43f, o.Opacity));
                draw.AddCircleFilled(p + Size(32,32), 29*scale, ImGui.ColorConvertFloat4ToU32(new Vector4(.24f, .12f, .29f, o.Opacity)), 32);
                draw.AddBezierCubic(p + Size(25, 22), p + Size(25, 10), p + Size(44, 12), p + Size(32, 29), gold, 3*scale);
                draw.AddLine(p + Size(32, 29), p + Size(12, 45), gold, 3*scale);
                draw.AddLine(p + Size(12, 45), p + Size(52, 45), gold, 3*scale);
                draw.AddLine(p + Size(52, 45), p + Size(32, 29), gold, 3*scale);
            }
            var fashionComplete=name=="Fashion Report"&&CurrentFashionComplete();
            if(fashionComplete){DrawFashionCheck(p,64*scale,o.Opacity);}
            ImGui.SetCursorPos(Size(0, 20));
            ImGui.InvisibleButton("Open", Size(64, 44));
            var hovered = ImGui.IsItemHovered();
            if(hovered && pendingLauncher==name && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
            { pendingLauncher=null; minimizedLaunchers.Remove(name); }
            if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            {
                draggedLauncher = name;
                if (!o.Locked)
                {
                    var moved = FloatingLauncherSlot.Constrain(position - viewport.Pos + ImGui.GetIO().MouseDelta, viewport.Size, scale);
                    o.X = moved.X; o.Y = moved.Y;
                }
            }
            if (ImGui.IsItemDeactivated())
            {
                if (draggedLauncher == name) { draggedLauncher = null; SaveConfiguration(); }
                else if (hovered && minimizedLaunchers.Contains(name)) LauncherClick(name);
            }
            ImGui.SetCursorPos(Vector2.Zero);
            if (ImGui.InvisibleButton("Open top", Size(48, 20))) LauncherClick(name);
            hovered |= ImGui.IsItemHovered();
            ImGui.SetCursorPos(Size(48, 0));
            ImGui.PushStyleVar(ImGuiStyleVar.Alpha,ImGui.GetStyle().Alpha*.75f);
            if (scale == 1f) {
                if (ImGui.SmallButton("...")) ImGui.OpenPopup("Icon settings");
            } else {
                if (ImGui.InvisibleButton("Icon options",Size(20,20))) ImGui.OpenPopup("Icon settings");
                for (int dot=0;dot<3;dot++) draw.AddCircleFilled(p+Size(51+dot*5,9),scale*1.6f,tint);
            }
            ImGui.PopStyleVar();
            if (hovered) ImGui.SetTooltip(EquinoxWindowLabel(name) + " · Click to open · Double-click to close · Drag to move"+(name=="Fashion Report"?"\n"+CurrentFashionTooltip():""));
            if (ImGui.BeginPopup("Icon settings")) { DrawLauncherOptions(slot, o); ImGui.EndPopup(); }
        }
        ImGui.End(); ImGui.PopStyleVar();
    }
    private static void DrawDeliveryFallback(Vector2 p, float scale, float opacity)
    {
        var draw = ImGui.GetWindowDrawList();
        var navy = ImGui.ColorConvertFloat4ToU32(new Vector4(.02f, .08f, .17f, .95f * opacity));
        var ink = ImGui.ColorConvertFloat4ToU32(new Vector4(.90f, .97f, 1f, opacity));
        Vector2 At(float x, float y) => p + new Vector2(x, y) * scale;
        // Keep the envelope visible until the artwork is ready.
        draw.AddRectFilled(At(9, 16), At(55, 48), navy, 4 * scale);
        draw.AddLine(At(11, 19), At(32, 34), ink, 2 * scale);
        draw.AddLine(At(32, 34), At(53, 19), ink, 2 * scale);
    }
    private void DrawLauncherOptions(FloatingLauncherSlot slot, FloatingLauncherOptions o)
    {
        ImGui.TextUnformatted(EquinoxWindowLabel(slot.Name));
        var opacity = o.Opacity; var blur = o.Blur; var locked = o.Locked;
        var changed = ImGui.SliderFloat("Opacity", ref opacity, .2f, 1, "%.2f");
        changed |= ImGui.Checkbox("Blur background", ref blur);
        changed |= ImGui.Checkbox("Lock position", ref locked);
        if (ImGui.Button("Reset position")) { o.X = slot.Home.X; o.Y = slot.Home.Y; changed = true; }
        if (changed) { o.Opacity = opacity; o.Blur = blur; o.Locked = locked; SaveConfiguration(); }
    }
    private static readonly string[] sizeLockChoices=["During active runs","Always","Never"];
    private void DrawFloatingLauncherSettings()
    {
        int mode=config.WindowSizeLock is >=0 and <=2 ? config.WindowSizeLock : WindowSizePolicy.DuringWork;
        ImGui.SetNextItemWidth(Math.Min(220,Math.Max(100,ImGui.GetContentRegionAvail().X-130)));
        if(ImGui.Combo("Lock window sizes",ref mode,sizeLockChoices,sizeLockChoices.Length))
        {
            config.WindowSizeLock=mode;
            SaveConfiguration();
        }
        SettingsHelp("Prevents accidental edge and corner drags across Companion windows. Moving, scrolling, tabs and Stop remain available. Waiting for an Always ON timer leaves resizing available during idle time.");
        ImGui.Separator();
        SettingsHelp("Use the native title-bar collapse triangle or double-click the title bar to minimize to an icon. Single-click reopens its window; double-click closes both. Esc minimizes the focused window to its icon. X closes without an icon. Commands reopen windows. Drag icons to move them.",false);
        foreach (var slot in FloatingLauncherSlot.All.Values)
        {
            if (!OptionalToolAvailable(slot.Name)) continue;
            ImGui.PushID(slot.Name);
            if (ImGui.CollapsingHeader(EquinoxWindowLabel(slot.Name))) DrawLauncherOptions(slot, slot.Options(config.FloatingLaunchers));
            ImGui.PopID();
        }
    }
}


