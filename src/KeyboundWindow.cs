using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private KeyboundToolWindow keyboundWindow=null!;
    private bool keyboundCommandRegistered, eventCommandRegistered;
    private string? selectEventTab;
    private void OpenQuestEvents(){selectEventTab="Events";keyboundWindow.IsOpen=true;}
    private void InitializeKeybound(){
        InitializeKeyboundRunHistory();
        if(!config.KeyboundGoalDefaultsApplied){config.KeyboundUseJournalWishlist=true;config.KeyboundGoalDefaultsApplied=true;SaveConfiguration();}
        config.KeyboundRunInBackground=true;
        keyboundWindow=new KeyboundToolWindow(this);windows.AddWindow(keyboundWindow);adventureCutsceneWindows.AddWindow(keyboundWindow);
        Framework.Update+=UpdateKeyboundBuying;
        eventCommandRegistered=Commands.AddHandler("/eqevents",new CommandInfo((_,_)=>OpenQuestEvents()){HelpMessage="Open active and upcoming events."});
        keyboundCommandRegistered=Commands.AddHandler("/eqkeybound",new CommandInfo((_,_)=>OpenKeybound()){HelpMessage="Open the optional Keybound Brawler typing tool."});
    }
    private void DisposeKeybound(){if(adventureCutsceneWindows.Windows.Contains(keyboundWindow))adventureCutsceneWindows.RemoveWindow(keyboundWindow);Framework.Update-=UpdateKeyboundBuying;StopKeyboundBuying("Plugin unloaded","plugin-unload");StopKeybound("Plugin unloaded");TraceKeyboundRun("","plugin-unloaded","Plugin unloaded");FlushKeyboundRunHistory();if(eventCommandRegistered)Commands.RemoveHandler("/eqevents");if(keyboundCommandRegistered)Commands.RemoveHandler("/eqkeybound");}
    private void OpenKeybound(){if(RequireOptionalTool("Keybound Brawler")){selectEventTab="Keybound Brawler";keyboundWindow.IsOpen=true;}}
    private sealed class KeyboundToolWindow:Window
    {
        private readonly Plugin plugin;
        public KeyboundToolWindow(Plugin plugin):base("Events · Equinox###Keybound Brawler · Equinox"){
            this.plugin=plugin;
            Size=new Vector2(360,320);SizeCondition=ImGuiCond.FirstUseEver;
            SizeConstraints=new WindowSizeConstraints{MinimumSize=new Vector2(360,260),MaximumSize=new Vector2(float.MaxValue,float.MaxValue)};
            RespectCloseHotkey=false;
        }
        public override void Draw()=>plugin.MeasureWindow(WindowName,DrawMeasuredContent);
        private void DrawMeasuredContent(){
            if(!ImGui.BeginTabBar("EventTools"))return;
            if(ImGui.BeginTabItem("Events",plugin.selectEventTab=="Events"?ImGuiTabItemFlags.SetSelected:ImGuiTabItemFlags.None)){
                plugin.DrawQuestEvents();ImGui.EndTabItem();
            }
            if(plugin.config.EnableKeyboundBrawler && ImGui.BeginTabItem("Keybound Brawler",plugin.selectEventTab=="Keybound Brawler"?ImGuiTabItemFlags.SetSelected:ImGuiTabItemFlags.None)){
                plugin.DrawKeyboundHelper();ImGui.EndTabItem();
            }
            plugin.selectEventTab=null;ImGui.EndTabBar();
        }
    }
}



