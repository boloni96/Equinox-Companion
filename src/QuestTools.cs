using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using FFXIVClientStructs.FFXIV.Client.Game;
namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private QuestToolsWindow questToolsWindow=null!;
    private bool questToolsCommand,companionHelperCommand,companionFollowCommand;
    private CompanionHelperWindow companionHelperWindow=null!;
    private Task<QuestCatalogueRow[]>? questCatalogueTask;
    private QuestCatalogueRow[] questCatalogue=[];
    private string questSearch="",questToolsStatus="Choose a quest, or record one manually.";
    private void InitializeQuestTools()
    {
        questToolsWindow=new(this);windows.AddWindow(questToolsWindow);
        navigationSystemWindow=new(this);windows.AddWindow(navigationSystemWindow);
        companionHelperWindow=new(this);windows.AddWindow(companionHelperWindow);
        companionHelperCommand=Commands.AddHandler("/eqhelper",new CommandInfo((_,_)=>companionHelperWindow.IsOpen=true){HelpMessage="Open Helper: FollowThem, quest assistance, quest library and recorder."});
        companionFollowCommand=Commands.AddHandler("/eqfollow",new CommandInfo((_,_)=>companionHelperWindow.IsOpen=true){HelpMessage="Open the standalone FollowThem / Helper window."});
        questToolsCommand=Commands.AddHandler("/eqquests",new CommandInfo((_,_)=>questToolsWindow.IsOpen=true){HelpMessage="Independent quest runner, library and recorder."});
        // Dalamud can load assemblies from bytes: Assembly.Location is then empty.
        // Resolve assets from its installation path, and isolate I/O failures from startup.
        var directory=Pi.AssemblyLocation.DirectoryName;
        questCatalogueTask=Task.Run(()=>{
            if(string.IsNullOrWhiteSpace(directory))
                throw new InvalidOperationException("The plugin installation directory is unavailable.");
            var path=Path.Combine(directory,"questionable-quests.json");
            return JsonSerializer.Deserialize<QuestCatalogueRow[]>(File.ReadAllText(path))??[];
        });
        questLeveling=config.QuestLeveling;questLevelingIncludeMsq=config.QuestLevelingIncludeMsq;
        InitializeIndependentQuests(directory);
        InitializeQuestRecorder();
    }
    private void DisposeQuestTools()
    {
        eventCalendarHttp.Dispose();
        StopNativeEventQuest("Plugin unloaded");
        StopQuestChain("Plugin unloaded");
        StopEventAccount("Plugin unloaded");
        StopIndependentQuest("Plugin unloaded");
        StopQuestRecording("Plugin unloaded");
        DisposeQuestRecorder();DisposeIndependentWalk();RemoveWorkBar();
        if(questToolsCommand)Commands.RemoveHandler("/eqquests");
        windows.RemoveWindow(questToolsWindow);windows.RemoveWindow(companionHelperWindow);windows.RemoveWindow(navigationSystemWindow);
        if(companionHelperCommand)Commands.RemoveHandler("/eqhelper");
        if(companionFollowCommand)Commands.RemoveHandler("/eqfollow");
    }
    private bool QuestToolsOtherOperation()=>QuestToolsOtherOperation(false);
    private bool QuestToolsOtherOperation(bool ventureHelper)=>!ventureHelper && ventureRun?.Request.Unlock==true ||
        NativeGardenWalking||nativeHousingTrip!=null||followSession.Armed||TraderRunning||gardenCareRun?.Running==true||
        gearRouting||armoireRunning||retrievalRun.Running||organizeRunning||sellerRun.Running||keyboundBuying||keyboundEnabled;
    private string QuestTitle(uint id)=>DataManager.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRowOrDefault(65536+QuestToolsPolicy.ShortId(id))?.Name.ToString()??
        questCatalogue.FirstOrDefault(x=>x.Id==QuestToolsPolicy.ShortId(id))?.Name??id.ToString();
    private unsafe void UpdateQuestTools(DateTimeOffset now)
    {
        if(questCatalogueTask?.IsCompleted==true){
            if(questCatalogueTask.IsCompletedSuccessfully){questCatalogue=questCatalogueTask.Result;eventRouteIds.UnionWith(questCatalogue.Select(q=>q.Id));IndexQuestLibrary();}
            else{_ = questCatalogueTask.Exception;questToolsStatus="Quest catalogue could not load; recorder remains available.";}
            questCatalogueTask=null;
        }
        UpdateQuestRecorder(now);
        UpdateLevelingGoal(now);
        var navigationStarted=System.Diagnostics.Stopwatch.GetTimestamp();UpdateIndependentWalk(now);RecordPerformanceElapsed("Navigation: walking and recovery",navigationStarted);
        UpdateIndependentQuest(now);
        UpdateNativeEventQuest(now);
        UpdateQuestChain(now);
        UpdateEventAccount(now);
        UpdateEventRewards(now);
        UpdateWorkBar(now);
    }
    private void DrawQuestTools(bool includeEvents=true)
    {
        if(ImGui.BeginTabBar("QuestToolsTabs")){
            if(includeEvents && ImGui.BeginTabItem("Events")){DrawQuestEvents();ImGui.EndTabItem();}
            if(ImGui.BeginTabItem("Quest library",includeEvents && selectQuestLibrary?ImGuiTabItemFlags.SetSelected:ImGuiTabItemFlags.None)){
                if(includeEvents)selectQuestLibrary=false;
                DrawQuestLibrary();
                ImGui.EndTabItem();
            }
            if(ImGui.BeginTabItem("Recorder")){DrawQuestRecorder();ImGui.EndTabItem();}
            ImGui.EndTabBar();
        }
    }
    private sealed class CompanionHelperWindow:Window
    {
        private readonly Plugin p;
        internal CompanionHelperWindow(Plugin p):base("Helper · Equinox###EquinoxStandaloneHelper"){
            this.p=p;Size=new(560,480);SizeCondition=ImGuiCond.FirstUseEver;RespectCloseHotkey=false;
            SizeConstraints=new(){MinimumSize=new(360,245),MaximumSize=new(float.MaxValue)};
        }
        public override void Draw()=>p.MeasureWindow(WindowName,DrawMeasuredContent);
        private void DrawMeasuredContent()=>p.DrawHelperWindowBody();
        public override void PostDraw()=>p.MeasureWindow(WindowName,PostDrawMeasured,"PostDraw");
        private void PostDrawMeasured()=>HandleNativeCollapse(this,()=>p.MinimizeLauncher("Helper"));
    }
    private sealed class QuestToolsWindow:Window
    {
        private readonly Plugin p;
        internal QuestToolsWindow(Plugin p):base("Quest tools · Equinox"){this.p=p;Size=new(560,480);SizeCondition=ImGuiCond.FirstUseEver;RespectCloseHotkey=false;SizeConstraints=new(){MinimumSize=new(360,245),MaximumSize=new(float.MaxValue)};}
        public override void Draw()=>p.MeasureWindow(WindowName,DrawMeasuredContent);
        private void DrawMeasuredContent()=>p.DrawQuestTools();
    }
}

