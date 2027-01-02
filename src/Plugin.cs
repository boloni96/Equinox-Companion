using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Hooking;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Client.Game.Network;
using FFXIVClientStructs.FFXIV.Component.GUI;
using NativeEventObject = FFXIVClientStructs.FFXIV.Client.Game.Object.EventObject;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Game.Command;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace EquinoxCompanion;

public sealed partial class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface Pi { get; private set; } = null!;
    [PluginService] internal static ISeStringEvaluator VoyageText { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IGameInventory WorkshopInventory { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IObjectTable Objects { get; private set; } = null!;
    [PluginService] internal static IPlayerState Player { get; private set; } = null!;
    [PluginService] internal static IClientState Client { get; private set; } = null!;
    [PluginService] internal static ICondition Conditions { get; private set; } = null!;
    [PluginService] internal static ICommandManager Commands { get; private set; } = null!;
    [PluginService] internal static ITargetManager Targets { get; private set; } = null!;
    [PluginService] internal static IKeyState Keys { get; private set; } = null!;
    [PluginService] internal static IContextMenu ContextMenu { get; private set; } = null!;
    [PluginService] internal static IChatGui Chat { get; private set; } = null!;
    [PluginService] internal static IGameInteropProvider Interop { get; private set; } = null!;
    [PluginService] internal static IAddonLifecycle Addons { get; private set; } = null!;
    [PluginService] internal static ITextureProvider Textures { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    private static readonly string[] GardenMenus = ["HousingGardening", "SelectString", "SelectIconString", "ContextMenu", "SelectYesno"];
    private static readonly AddonEvent[] MenuEvents = [AddonEvent.PostSetup, AddonEvent.PostRefresh, AddonEvent.PreReceiveEvent, AddonEvent.PreFinalize];
    private int menuObservations;
    private GardenMenu? activeGardenMenu;
    private TendIntent? pendingTend;
    private RemoveIntent? pendingRemove;
    private HarvestIntent? pendingHarvest;
    private readonly Dictionary<uint, HarvestReceipt> harvestReceipts = [];
    private readonly ConcurrentQueue<CropChat> harvestInspections = new();
    private readonly ConcurrentQueue<(TendingRecord Record, GardenSnapshot Target, uint Item)> harvestedChats = new();
    private PlantIntent? pendingPlant;
    private unsafe delegate void ConfirmPlantDelegate(AgentHousingPlant* agent);
    private Hook<ConfirmPlantDelegate>? plantHook;
    private unsafe delegate void SignboardDelegate(AgentHousingSignboard* agent, HousingSignboardPacket* packet);
    private Hook<SignboardDelegate>? signboardHook;
    private readonly ConcurrentQueue<PlacardDetails> placards = new();
    private readonly Dictionary<string, PlacardDetails> estateNames = [];
    private DateTimeOffset nextDiscovery;
    private DateTimeOffset nextCharacterRefresh;
    private string discoveryStatus = "Open your FC member list once if its name is not loaded.";
    private Address? currentAddress;
    private bool ObservingGardens => !faulted && (recording || config.TrackGardens);
    private unsafe delegate byte FireCallbackDelegate(AtkUnitBase* addon, uint count, AtkValue* values, byte close);
    private Hook<FireCallbackDelegate>? callbackHook;
    private unsafe delegate byte FireCallbackIntDelegate(AtkUnitBase* addon, int value);
    private Hook<FireCallbackIntDelegate>? callbackIntHook;
    private string callbackStatus = "Not initialized";
    private string lastSubmittedOption = "None recorded";
    private readonly Configuration config;
    private readonly ObservationGate gate = new();
    private readonly List<Diagnostic> diagnostics = [];
    private readonly ConcurrentQueue<Diagnostic> menuMessages = new();
    private readonly ConcurrentQueue<(DateTimeOffset At, uint Id, int?[] Parameters, GardenContext? Context, TendIntent? Intent, PlantIntent? Plant, RemoveIntent? Remove, HarvestIntent? Harvest, uint? ReceivedItem)> messages = new();
    private readonly JsonSerializerOptions json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private bool visible;
    private volatile bool recording;
    private DateTimeOffset recordingUntil;
    private DateTimeOffset nextSample;
    private ulong character;
    private readonly ConcurrentQueue<GardenMenu> readyMenus = new();
    private readonly ConcurrentQueue<CropChat> cropChats = new();
    private readonly CropChatMatcher cropMatcher = new();
    private readonly Dictionary<string, uint> knownCropItems = new(StringComparer.Ordinal);
    private string cropChatStatus = "Waiting for a mature-bed system message.";
    private GardenSnapshot? snapshot;
    private GardenContext? capturedContext;
    private readonly List<string> recentSignals = [];
    private string lastSnapshotKey = "";
    private string status = "Waiting for your character.";
    private string? exportPath;
    private Task<DiagnosticExportResult>? diagnosticExportTask;
    private string diagnosticExportError="";
    private bool DiagnosticExportBusy=>exportReadyBy!=0 || diagnosticExportTask is {IsCompleted:false};
    private bool faulted;
    private readonly CompanionSync sync = new();
    private Task<SyncResult>? syncTask;
    private DateTimeOffset nextSync, lastSyncAttempt;
    private string syncStatus = "Not paired. Local records only.";
    private string pairingInput = "";
    private int syncFailures;
    private int heldSyncRecords;
    private int historicalHeldSyncRecords;
    private int unsupportedSyncRecords;
    private bool syncHistoryFirst;
    private int pendingSyncRecords, readySyncRecords, lastSyncBatchSize;
    private DateTimeOffset? lastSyncReceiptAt, lastSyncBatchOldest, lastSyncBatchNewest;
    private string SyncQueueStatus => $"Queue: {readySyncRecords} ready to upload · {SyncValidation.ActionableHeld(heldSyncRecords,historicalHeldSyncRecords)} held · {historicalHeldSyncRecords} historical held"+(unsupportedSyncRecords>0?$" · {unsupportedSyncRecords} need a server update":"")+$". Last receipt: {lastSyncReceiptAt?.ToLocalTime().ToString("HH:mm:ss") ?? "none this session"}.";
    private ErrorJournal errorJournal = null!;
    private CallbackStallMonitor callbackMonitor=null!;
    private string callbackStage="";
    private string StallContext()
    {
        // Names here are fixed UI and timing labels. No game calls, item
        // names, account data or vendor/transaction data on the timer thread.
        string window=Volatile.Read(ref measuredWindow),stage=Volatile.Read(ref callbackStage);
        return (window.Length==0?"":" · "+window)+(stage.Length==0?"":" · "+stage);
    }
    private GardenMessageJournal gardenMessageJournal = null!;

    private readonly HashSet<string> reportedHeldRecords = [];
    private readonly SyncIdleQueueCache idleSyncQueue = new();
    private string syncTaskKey="";
    private readonly ObservationIndex observations = new();
    private void RefreshObservationIndex()=>observations.Refresh(config.Houses,config.Tending,config.Planting,config.Discoveries,config.SentEvents,config.PairingKey);
    private void UpdateSync(DateTimeOffset now)
    {
        if (syncTask?.IsCompleted == true && syncTaskKey!=config.PairingKey)
        {
            _=syncTask.Exception;syncTask=null;nextSync=now;syncFailures=0;
            syncStatus="Pairing changed; previous upload receipt was kept separate.";
        }
        if (syncTask?.IsCompleted == true)
        {
            if (syncTask.IsCompletedSuccessfully)
            {
                var result = syncTask.Result;
                RefreshObservationIndex();
                foreach (var id in result.Accepted.Distinct()) if (!config.MarketJournal.Acknowledge(id) && !observations.Acknowledged(id)) config.SentEvents.Add(id);
                RefreshObservationIndex();
                lastUploadedCursor=Math.Max(lastUploadedCursor,result.UploadedCursor??0);
                SaveConfiguration();
                syncStatus = result.Status;
                if (!result.Retry) lastSyncReceiptAt = now;
                pendingSyncRecords = Math.Max(0, pendingSyncRecords - result.Accepted.Length);
                readySyncRecords = Math.Max(0, readySyncRecords - result.Accepted.Length);
                if (result.Retry) errorJournal.Record("upload", result.Status);
                syncFailures = result.Retry ? Math.Min(syncFailures + 1, 5) : 0;
                nextSync = now.AddSeconds(result.Retry ? Math.Min(600, 30 * (1 << syncFailures)) : FastGardenSync ? 2 : 5);
            }
            else { syncFailures = Math.Min(syncFailures + 1, 5); errorJournal.Record("upload", "Upload task failed; records kept.", exceptionType: syncTask.Exception?.GetBaseException().GetType().Name); syncStatus = "Sync paused after a connection error; local records are kept."; nextSync = now.AddMinutes(2); }
            syncTask = null;
        }
        if(CompleteUploadPreparation(now))return;
        if (!config.SyncEnabled || config.PairingKey.Length != 64 || syncTask is not null || now < nextSync || now < lastSyncAttempt.AddSeconds(2)) return;
        var idleStamp=new SyncIdleQueueStamp(configurationRevision,config.Houses.Count,config.Tending.Count,config.Planting.Count,config.Discoveries.Count,config.SentEvents.Count,config.SharedRoster?.ProtocolVersion??1,config.PairingKey,RegistrationScope,config.TrackGardens,config.SyncCharacterDetails,config.SyncCollections,config.SyncAutoRetainer,config.SyncActivities,config.SyncHouseDetails);
        if(idleSyncQueue.Unchanged(idleStamp,now)){nextSync=now.AddSeconds(FastGardenSync?1:30);return;}
        idleSyncQueue.Invalidate();
        RefreshObservationIndex();
        var pending = observations.Pending.Concat(config.Seller.Enabled && config.Seller.SyncToJournal ? config.MarketJournal.Pending : [])
            .Where(e => e.Kind is "house.entered" or "garden.tended" or "garden.planted" ||
                (e.Kind == "market.retainers" ? config.Seller.Enabled && config.Seller.SyncToJournal : e.Kind is "garden.ready" or "garden.observed" or "garden.unmapped" or "garden.empty.unmapped" or "garden.status" or "garden.status.unmapped" or "garden.mapped" or "garden.empty" or "garden.dead" or "garden.fertilized" ? config.TrackGardens : e.Kind == "character.registered" ? config.SyncCharacterDetails && e.Registration?.PairingScope == RegistrationScope : e.Kind == "character.updated" ? config.SyncCharacterDetails : e.Kind is "collection.observed" or "storage.observed" ? config.SyncCollections : e.Kind == "submarines.cached" ? config.SyncAutoRetainer : e.Kind is "fashion.observed" or "submarines.observed" or "submarines.supplies" ? config.SyncActivities : config.SyncHouseDetails))
            .Select(e=>e.Kind is "house.entered" or "garden.tended" or "garden.planted" ? e with {Actor=WithWorldNames(e.Actor),Address=WithAddressNames(e.Address!)} : e)
            .ToArray();
        PrepareUpload(pending,idleStamp,now);
    }

    public unsafe Plugin()
    {
        errorJournal = new ErrorJournal(Pi.GetPluginConfigDirectory());
        gardenMessageJournal = new GardenMessageJournal(Pi.GetPluginConfigDirectory());
        FollowAddonLifecycle.RegisterListener(Dalamud.Game.Addon.Lifecycle.AddonEvent.PreReceiveEvent,"TeleportHousingFriend",ObserveFriendEstateRow);
        FollowAddonLifecycle.RegisterListener(Dalamud.Game.Addon.Lifecycle.AddonEvent.PostSetup,"Talk",ObserveHelperTalk);
        FollowAddonLifecycle.RegisterListener(Dalamud.Game.Addon.Lifecycle.AddonEvent.PostRefresh,"Talk",ObserveHelperTalk);
        FollowAddonLifecycle.RegisterListener(Dalamud.Game.Addon.Lifecycle.AddonEvent.PreFinalize,"Talk",ObserveHelperTalk);
        FollowAddonLifecycle.RegisterListener(Dalamud.Game.Addon.Lifecycle.AddonEvent.PreReceiveEvent,"DifficultySelectYesNo",ObserveHelperDutyChoice);
        FollowAddonLifecycle.RegisterListener(Dalamud.Game.Addon.Lifecycle.AddonEvent.PreReceiveEvent,"SelectYesno",ObserveHelperDutyChoice);
        try
        {
            var logSheet = DataManager.GetExcelSheet<Lumina.Excel.Sheets.LogMessage>(Dalamud.Game.ClientLanguage.English);
            foreach (uint id in new uint[] {750,751})
                if (logSheet.GetRowOrDefault(id) is {} row && HarvestReceipt.FromTemplate(id, row.Text.ToMacroString()) is {} receipt)
                    harvestReceipts[id] = receipt;
            if (harvestReceipts.Count != 2) errorJournal.Record("garden-harvest", "Some native item receipt templates could not be mapped; original obtain-chat item links remain available.");
        }
        catch (Exception ex) { errorJournal.Record("garden-harvest", "Native harvest receipt templates unavailable; original obtain-chat item links remain available.", exceptionType:ex.GetType().Name); }
        try
        {
            callbackHook = Interop.HookFromAddress<FireCallbackDelegate>(
                AtkUnitBase.MemberFunctionPointers.FireCallback, ObserveCallback);
            callbackStatus = "Ready";
        }
        catch (Exception ex) { callbackStatus = "Unavailable; see /xllog"; errorJournal.Record("plugin", "Garden callback observer unavailable", exceptionType: ex.GetType().Name); Log.Error(ex, "Garden callback observer unavailable"); }
        try
        {
            callbackIntHook = Interop.HookFromAddress<FireCallbackIntDelegate>(
                AtkUnitBase.MemberFunctionPointers.FireCallbackInt, ObserveCallbackInt);
        }
        catch (Exception ex) { errorJournal.Record("plugin", "Garden integer callback observer unavailable", exceptionType:ex.GetType().Name); Log.Error(ex, "Garden integer callback observer unavailable"); }
        config = ConfigurationFile.Load(Pi.ConfigFile.FullName) ?? Pi.GetPluginConfig() as Configuration ?? new();
        var configurationPath=Pi.ConfigFile.FullName;
        configurationWriter = new(snapshot => WriteConfiguration(configurationPath,snapshot),retainFailedSnapshot:false);
        BeginConfigurationWarmup();
        if(WorkshopQueueBook.ReleaseDisabledDeposits(config))SaveConfiguration();
        if(SubmarineLedger.Import(config,DateTimeOffset.UtcNow))SaveConfiguration();
        if (OptionalToolAvailability.InitializeCamera(config)) SaveConfiguration();
        config.FollowThem ??= new();
        config.PairingKey = config.PairingKey.Trim().ToLowerInvariant();
        if(!System.Text.RegularExpressions.Regex.IsMatch(config.InstallationId??"", "^[a-f0-9]{32}$")){config.InstallationId=Guid.NewGuid().ToString("N");SaveConfiguration();}
        sync.InstallationId=config.InstallationId!;
        syncStatus = config.PairingKey.Length == 64 ? "Saved pairing key loaded. Waiting to sync." : "Not paired. Local records only.";
        if (config.Version < 5) { config.RefreshSharedInBackground = true; config.Version = 5; SaveConfiguration(); }
        try { plantHook = Interop.HookFromAddress<ConfirmPlantDelegate>(AgentHousingPlant.MemberFunctionPointers.ConfirmSeedAndSoilSelection, ObservePlantSelection); }
        catch (Exception ex) { errorJournal.Record("plugin", "Plant selection observer unavailable", exceptionType: ex.GetType().Name); Log.Error(ex, "Plant selection observer unavailable"); }
        try { signboardHook = Interop.HookFromAddress<SignboardDelegate>(AgentHousingSignboard.MemberFunctionPointers.ReadPacket, ObserveSignboard); signboardHook.Enable(); }
        catch (Exception ex) { errorJournal.Record("plugin", "Estate placard observer unavailable", exceptionType: ex.GetType().Name); Log.Error(ex, "Estate placard observer unavailable"); }
        try { fashionHook = Interop.HookFromAddress<FFXIVClientStructs.FFXIV.Client.Game.Event.EventFramework.Delegates.ProcessEventPlay>(FFXIVClientStructs.FFXIV.Client.Game.Event.EventFramework.MemberFunctionPointers.ProcessEventPlay, ObserveNpcEvent); fashionHook.Enable(); }
        catch (Exception ex) { errorJournal.Record("plugin", "Fashion observer unavailable", exceptionType: ex.GetType().Name); }
        callbackHook?.Enable(); callbackIntHook?.Enable();
        if (config.TrackGardens) plantHook?.Enable();
        ContextMenu.OnMenuOpened += OnItemSearchMenu;
        itemSearchCommandRegistered=Commands.AddHandler("/doihaveit",new CommandInfo((_,args)=>OpenItemSearch(args)){HelpMessage="Search recorded item locations across paired characters."});
        InitializeCameraCommand();
        ventureWindow=new(this);
        windows.AddWindow(ventureWindow);
        var ventureCommand=new CommandInfo((_,_)=>OpenVentures()){HelpMessage="Open Auto Ventures, shared plans and retainer timers."};
        ventureCommandLong=Commands.AddHandler("/ventures",ventureCommand);
        ventureCommandShort=Commands.AddHandler("/venture",ventureCommand);
        submarineWindow = new(this);
        windows.AddWindow(submarineWindow);
        var submarineCommand = new CommandInfo((_, _) => OpenSubmarines()) { HelpMessage = "Open fleets, automatic submarine runs and voyage history." };
        submarineCommandRegistered = Commands.AddHandler("/submarine", submarineCommand);
        pluralSubmarineCommandRegistered = Commands.AddHandler("/submarines", submarineCommand);
        shortSubmarineCommandRegistered = Commands.AddHandler("/sub", submarineCommand);
        Commands.AddHandler("/emotebar",new CommandInfo((_,_)=>OpenEmoteBar()){HelpMessage="Open the customizable emote shortcut bar."});
        Commands.AddHandler("/equinox", new CommandInfo(OnCommand) { HelpMessage = "Open Equinox Companion, shared profiles, housing and settings." });
        shortTravelCommandRegistered = Commands.AddHandler("/et", new CommandInfo((command,args)=>StartSharedWorldTravel(args)) { HelpMessage = "Travel: /et <partial aetheryte/map/world name> (e.g. saucer). /et tp <name>, world <name> or w <name> selects the type. Estates: fc, priv/private, efc, epriv/eprivate, workshop." });
        InitializeTravelPromptRecorder();
        InitializeMapAethernetTravel();
        shortWorldTravelCommandRegistered=Commands.AddHandler("/etw",new CommandInfo((_,args)=>StartSharedWorldTravel(args.Trim().Equals("stop",StringComparison.OrdinalIgnoreCase)?"stop":"world "+args)){HelpMessage="Native world/DC travel: /etw <world>. /etw shows usage; /etw stop cancels remaining steps."});
        if(!shortTravelCommandRegistered)Log.Warning("/et is already registered; use /eqtravel or /equinox travel.");
        travelCommandRegistered = Commands.AddHandler("/eqtravel", new CommandInfo((command,args)=>StartSharedWorldTravel(args)) { HelpMessage = "Travel: World name/prefix, fc, priv/private, efc, epriv/eprivate, workshop." });
        gardeningCommandRegistered = Commands.AddHandler("/gardening", new CommandInfo(OnPlantingCommand) { HelpMessage = "Open this house’s Gardening guide; follows selected synced beds." });
        if (!gardeningCommandRegistered) Log.Warning("/gardening is already registered. Use /equinox gardening instead.");
        plantingCommandRegistered = Commands.AddHandler("/planting", new CommandInfo(OnPlantingCommand) { HelpMessage = "Alias for /gardening." });
        if (!plantingCommandRegistered) Log.Warning("/planting is already registered. Use /equinox planting instead.");
        fashionBrowserLink = Chat.AddChatLinkHandler(10513, (_, _) => OpenFashionBrowser());
        fashionCommandRegistered = Commands.AddHandler("/fashionr", new CommandInfo(OnFashionCommand) { HelpMessage = "Open the current Fashion Report V1 picture in game." });
        if (!fashionCommandRegistered) Log.Warning("/fashionr is already registered by another plugin. Use /equinox fashion instead.");
        InitializeMarketSearch();
        InitializeEquinoxMarket();
        InitializeGilTrader();
        config.RetrievalPresets??=[];
        InitializeRetriever();
        InitializeTradeItemShortcut();
        InitializeBidSearch();
        InitializeAdventures();
        InitializeTesting();
        InitializeQuestTools();
        InitializeKeybound();
        itemSearchWindow=new ItemSearchWindow(this);windows.AddWindow(itemSearchWindow);
        mainWindow = new CompanionWindow(this); windows.AddWindow(mainWindow);
        welcomeWindow = new WelcomeWindow(this); welcomeWindows.AddWindow(welcomeWindow);
        fashionWindow = new FashionReportWindow(this,OpenFashionBrowser); windows.AddWindow(fashionWindow); fashionWindow.Minimize = () => MinimizeLauncher("Fashion Report");
        plantingWindow = new PlantingGuideWindow(this); windows.AddWindow(plantingWindow);
        registrationWindow = new NewCharacterWindow(this); windows.AddWindow(registrationWindow);
        missingWindow = new MissingCharacterWindow(this); windows.AddWindow(missingWindow);
        callbackMonitor=new CallbackStallMonitor(
            kind=>errorJournal.Record("callback-stall","Callback still active after five seconds.",kind:kind),StallContext);
        Pi.UiBuilder.Draw += Draw;
        Pi.UiBuilder.OpenMainUi += Open;
        Pi.UiBuilder.OpenConfigUi += OpenSettings;
        WorkshopInventory.InventoryChangedRaw += WorkshopInventoryChanged;
        Framework.Update += Update;
        Framework.Update += UpdateKeyboundBuying;
        Framework.Update += UpdateKeyboundRewards;
        Framework.Update += UpdateKeybound;
        Framework.Update += UpdateActivityKeepAlive;
        Client.Login += OnGardenNoticeLogin;
        InitializeLottery();InitializeSaddleTracking();
        Client.Login += ResetMaintenanceLogin;
        maintenanceLogout=(_,_)=>ResetMaintenanceLogin();
        Client.Logout += maintenanceLogout;
        Client.TerritoryChanged += OnCofferTerritoryChanged;
        Chat.LogMessage += OnLog;
        Chat.ChatMessage += OnGardenChat;
        QuickLootToasts.ErrorToast += OnWorkflowErrorToast;
        foreach (var menuEvent in MenuEvents) Addons.RegisterListener(menuEvent, GardenMenus, OnGardenMenu);
    }

    private void Open() => visible = true;
    private bool settingsSelectTab;
    private void OpenSettings()
    {
        settingsSelectTab = true;
        visible = true;
        mainWindow.IsOpen = true;
        minimizedLaunchers.Remove("Companion");
    }
    private readonly bool shortTravelCommandRegistered;
    private readonly bool shortWorldTravelCommandRegistered;
    private readonly bool travelCommandRegistered;
    private readonly bool fashionCommandRegistered;
    private readonly bool plantingCommandRegistered;
    private readonly bool gardeningCommandRegistered;
    private readonly Dalamud.Game.Text.SeStringHandling.Payloads.DalamudLinkPayload fashionBrowserLink;
    private void OnCommand(string command, string args)
    {
        if(args.Trim().Equals("tests",StringComparison.OrdinalIgnoreCase)){OpenTesting();return;}
        if(args.Trim().Equals("market",StringComparison.OrdinalIgnoreCase)){OpenEquinoxMarket();return;}
        if(args.Trim().Equals("retrieve",StringComparison.OrdinalIgnoreCase)){OpenRetriever();return;}
        if(args.Trim().Equals("seller",StringComparison.OrdinalIgnoreCase)){OpenEquinoxSeller();return;}
        if(args.Trim().Equals("adventure",StringComparison.OrdinalIgnoreCase)){OpenAdventure();return;}
        if(args.Trim().Equals("bid",StringComparison.OrdinalIgnoreCase)){OpenBidSearch();return;}
        if(args.Trim().Equals("cheap",StringComparison.OrdinalIgnoreCase) || args.Trim().StartsWith("cheap ",StringComparison.OrdinalIgnoreCase)){OpenMarketSearch(args.Trim()[5..].Trim());return;}
        if(args.Trim().StartsWith("travel ",StringComparison.OrdinalIgnoreCase)){StartSharedWorldTravel(args.Trim()[7..]);return;}
        if(args.Trim().StartsWith("loot",StringComparison.OrdinalIgnoreCase)){OnQuickLootCommand(args.Trim()[4..].Trim());return;}
        if (args.Trim().Equals("fashion", StringComparison.OrdinalIgnoreCase)) OnFashionCommand(command, args);
        else if ((args.Trim().Equals("planting", StringComparison.OrdinalIgnoreCase) || args.Trim().Equals("gardening", StringComparison.OrdinalIgnoreCase))) OnPlantingCommand(command, args);
        else if(args.Trim().Equals("register",StringComparison.OrdinalIgnoreCase))OpenCharacterRegistration();
        else visible = !visible;
    }
    private void OnFashionCommand(string command, string args)
    {
        fashionWindow.OpenReport();
        if(config.NotifyFashionLink) PrintEquinox(new Dalamud.Game.Text.SeStringHandling.SeStringBuilder()
            .AddText("[Equinox] ").Add(fashionBrowserLink).AddUiForeground(45)
            .AddText("Click here to open Fashion Report in your browser")
            .AddUiForegroundOff().Add(Dalamud.Game.Text.SeStringHandling.Payloads.RawPayload.LinkTerminator).Build());
    }
    private void OpenFashionBrowser()
    {
        try { Dalamud.Utility.Util.OpenLink("https://fashionreportxiv.com/hint.png?equinox=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds()); }
        catch (Exception ex) { Log.Error(ex, "Could not open Fashion Report in the browser."); if(config.NotifyBrowserErrors) PrintEquinoxError("[Equinox] Could not open the browser. Visit https://fashionreportxiv.com/hint.png"); }
    }

    private Actor ReadActor() => new(Player.ContentId.ToString(CultureInfo.InvariantCulture),
        Player.CharacterName, Player.HomeWorld.RowId, Player.CurrentWorld.RowId, WorldName(Player.HomeWorld.RowId), WorldName(Player.CurrentWorld.RowId));

    private static string? WorldName(uint id) => DataManager.GetExcelSheet<Lumina.Excel.Sheets.World>().GetRowOrDefault(id)?.Name.ToString();
    private static Actor WithWorldNames(Actor actor) => actor with { HomeWorldName = WorldName(actor.HomeWorldId), CurrentWorldName = WorldName(actor.CurrentWorldId) };

    private static string? DistrictName(uint id) => DataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(id)?.PlaceName.Value.Name.ToString();
    private static Address WithAddressNames(Address address) => address with { WorldName = WorldName(address.WorldId), DistrictName = DistrictName(address.TerritoryTypeId) };

    private static Address? AddressOf(HouseId id)
    {
        if (id.Id == 0 || id.Id == ulong.MaxValue || id.WorldId == 0 || id.TerritoryTypeId == 0) return null;
        if (id.WardIndex >= 60 || (!id.IsApartment && id.PlotIndex >= 60)) return null;
        return new(id.Id.ToString("X16"), id.WorldId, id.TerritoryTypeId,
            id.WardIndex + 1, id.IsApartment ? 0 : id.PlotIndex + 1,
            id.RoomNumber, id.IsApartment, id.IsWorkshop, WorldName(id.WorldId), DistrictName(id.TerritoryTypeId));
    }

    private bool ObserveRoutineCharacter(DateTimeOffset now)
    {
        if (!Player.IsLoaded || Player.ContentId == 0)
        {
            suppliesCharacter=0;suppliesReadyAt=default;
            gardenBedSync=null;sharedEstateGate.Reset();
            companyCandidate = null; character = 0; currentAddress = null; gate.Reset(); snapshot = null; StopRecording();
            status = "Waiting for your character."; return false;
        }
        if (character != Player.ContentId)
        {
            gardenBedSync=null;sharedEstateGate.Reset();
            gate.Reset(); StopRecording(); character = Player.ContentId;
            discoveryStage = 0; nextDiscovery = default; nextCharacterRefresh = default; characterReadyAt = now.AddSeconds(15);
            fashionWindow.Tick(login: true);
        }
        return true;
    }

    private int discoveryStage;
    private unsafe void UpdateCore(IFramework framework)
    {
        using var updateWatch=callbackMonitor.Begin(false);
        if(exportReadyBy!=0)using(TimeStage("Export: prepare"))PrepareDiagnosticExport();
        var now = DateTimeOffset.UtcNow;
        // Login and the disconnect watcher must run even while the owner
        // is suspended. No task may consume a timeout or an empty inventory
        // while the game is returning to the title screen.
        using(TimeStage("Travel: availability"))UpdateTravelAvailability(now);
        if(helperNativeEscapeUntil!=default)ObserveHelperNativeEscape(now);
        if(now>=routineConnectionNext || routineConnection is {Step:ReconnectStep.Live} currentConnection && (!Player.IsLoaded || Player.ContentId==0) && now-currentConnection.Seen<TimeSpan.FromSeconds(8))
            ObserveSafely("Automation reconnect",()=>TickRoutineReconnect(now));
        using(TimeStage("Automation: pauses"))UpdateWorkflowPauses(now);
        if(RoutineReconnectPaused)
        {
            UpdateTravelPromptRecorder(now);
            using(TimeStage("Routine: status"))CaptureRoutineStatus(now);
            // Stop in the original window can happen between the 250 ms
            // disconnect checks. Do not submit another login or move for it.
            if(routineConnection is {} pending)
            {
                if(!SameRoutineOwner(pending)){CancelRoutineReconnect(pending.Owner);return;}
                if(assignedLogin?.Network==pending.Network)UpdateAssignedLogin(now);
            }
            MeasureWork("Login: account observation",()=>UpdateLoginAccount(now));
            if(ObserveRoutineCharacter(now) && routineConnection is {Step:ReconnectStep.Return or ReconnectStep.Recheck} returning)
                TickReconnectApproach(returning,now);
            return;
        }
        using(TimeStage("Gathering: handoff"))UpdateGatheringHandoff(now);
        RestoreArtisan(now);
        UpdateMaintenanceNotices(now);
        UpdateTeleportTicketPrompt(now);
        ObserveSafely("Shopping: lists and inventory", () => UpdateShoppingLists(now));
        ObserveSafely("Shared plans", () => UpdatePlanLibrary(now));
        ObserveSafely("Submarine returns", () => UpdateVoyageReturns(now));
        if(now>=workshopHelpDue)ObserveSafely("Workshop materials",()=>UpdateWorkshopHelp(now));
        if(UpdateLoginBackupReminder(now))return;
        MeasureWork("Quest tools: update",()=>UpdateQuestTools(now));
        UpdateTravelPromptRecorder(now);
        using(TimeStage("Routine: status"))CaptureRoutineStatus(now);
        using(TimeStage("Travel: world"))UpdateNativeWorldTravel(now);
        using(TimeStage("Travel: aethernet"))UpdateNativeAethernet(now);
        using(TimeStage("Travel: housing"))UpdateNativeHousing(now);
        UpdateNearbyTransportGreeting(now);
        var gardenMovementStarted=System.Diagnostics.Stopwatch.GetTimestamp();UpdateNativeGardenMove(now);RecordPerformanceElapsed("Garden: native movement",gardenMovementStarted);
        UpdateAssignedLogin(now);
        SyncHouseRoutes(now);
        SampleHouseRoute(now);
        using(TimeStage("Travel: estates"))UpdateEstateTravel(now);
        var gardenStarted=System.Diagnostics.Stopwatch.GetTimestamp();UpdateGardenCare(now);RecordPerformanceElapsed("garden automation",gardenStarted);
        MeasureWork("Delivery: update",()=>UpdateItemDelivery(now));
        // The login cancellation/deadline runs before account observations and
        // all other optional work, including while logged out or windows closed.
        UpdateCancelledLoginReturn(now);
        MeasureWork("Login: title check",()=>UpdateTitleLoginCheck(now));
        MeasureWork("Login: account observation",()=>UpdateLoginAccount(now));
        RunOptionalTool("Camera",now);
        using(TimeStage("Storage: saddlebags"))UpdateSaddleTracking(now);
        ObserveSafely("retainer inventory capture",()=>UpdateRetainerInventoryCapture(now));
        ObserveSafely("lottery tracking and reminders",()=>UpdateLottery(now));
        RunOptionalTool("QuickLoot",now);
        RunOptionalTool("Coffer markers",now);
        // Give a coffer click a short uncontested turn before other automatic interactions.
        // Movement-stop handling remains responsive during this brief priority window.
        if(now>=cofferPriorityUntil&&sellerRun?.Running!=true&&!TraderRunning&&gardenCareRun?.Running!=true)
        {
            RunOptionalTool("Follow portals",now);
            RunOptionalTool("Quest Helper",now);
            RunOptionalTool("FollowThem",now);
        }
        else RunOptionalTool("Follow movement",now);
        var perf = System.Diagnostics.Stopwatch.GetTimestamp();
        UpdateSync(now);
        TrackPerformance("sync queue", perf);
        perf = System.Diagnostics.Stopwatch.GetTimestamp();
        MeasureWork("Roster: refresh",()=>UpdateSharedRoster(now));
        RunOptionalTool("Equinox Market",now);
        RunOptionalTool("Gil Trader",now);
        RunOptionalTool("Equinox Organizer",now);
        RunOptionalTool("Trade item shortcut",now);
        MeasureWork("Adventure: update",()=>UpdateAdventure());
        MeasureWork("Celebration: update",()=>UpdateCelebrationChecks(now));
        MeasureWork("Testing: update",()=>UpdateTesting(now));
        using(TimeStage("Travel: shopping"))UpdateShoppingTravel(now);
        using(TimeStage("Travel: character"))UpdateBringCharacter(now);
        UpdateBidWorld(now);
        UpdateHousingUpgrades(now);
        UpdateGoSeeHome(now);
        UpdateGoSeeFriend(now);
        ObserveSafely("character registration",()=>UpdateCharacterRegistration(now));
        ObserveSafely("house entry reminders",()=>UpdateHouseNotices(now));
        ObserveSafely("garden care reminders",()=>UpdateGardenCareNotices(now));
        MeasureWork("History: maintenance",()=>MaintainRecords(now));
        TrackPerformance("roster and maintenance", perf);
        if (faulted) return;
        perf = System.Diagnostics.Stopwatch.GetTimestamp();
        using(TimeStage("Submarines: AutoRetainer"))UpdateAutoRetainer(now);
        if(now>=nextFirstSlotCheck)ObserveSafely("FC workshop",()=>ObserveFirstWorkshop(now));
        using(TimeStage("Submarines: tour"))TickFleetTour(now);
        using(TimeStage("Submarines: vessel"))TickFleet(now);
        using(TimeStage("Submarines: chat"))UpdateFleetChat(now);
        if(bellExit.Active)using(TimeStage("Retainer exit"))TickBellExit(now);
        using(TimeStage("Submarines: Always ON"))TickFleetWatch(now);
        using(TimeStage("Ventures: update"))TickVentures(now);
        ObserveSafely("GC supply and provisioning",()=>TickGcRequests(now));
        using(TimeStage("Gathering: storage"))TickGatherStorage(now);
        using(TimeStage("Workshop: estimate"))TickWorkshopEstimate(now);
        if(now>=nextRoutineStoryCheck || routineEscape)
            ObserveSafely("Automation dialogue",()=>TickRoutineStory(DateTimeOffset.UtcNow));
        if(ventureRun?.Clock!=null || fleetRun!=null || fleetTour!=null)
            ObserveSafely("Routine timers",()=>TickRoutineEstimates(now));
        TrackPerformance("submarine cache", perf);

        if(!ObserveRoutineCharacter(now))return;
        fashionWindow.Tick();
        if (recording && now >= recordingUntil) StopRecording();
        if (Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51])
        {
            gardenBedSync=null;sharedEstateGate.Reset();
            companyCandidate = null; snapshot = null; currentAddress = null; Volatile.Write(ref pendingTend, null); Volatile.Write(ref pendingRemove, null); Volatile.Write(ref pendingHarvest, null); Volatile.Write(ref pendingPlant, null); Volatile.Write(ref capturedContext, null); Volatile.Write(ref activeGardenMenu, null); messages.Clear(); menuMessages.Clear(); readyMenus.Clear(); cropChats.Clear(); cropMatcher.Clear(); harvestInspections.Clear(); harvestedChats.Clear(); status = "Waiting for the area to finish loading."; return;
        }
        ObserveSafely("company-profile", () => ObserveCompanyProfile(now));
        ObserveSafely("catalogue", () => PrepareCollectionCatalogue(now));
        if (now >= nextDiscovery)
        {
            // One stage per second instead of five scans in one frame.
            nextDiscovery = now.AddSeconds(1);
            switch(discoveryStage++ % 5)
            {
                case 0: ObserveSafely("details", () => ObserveDetails(now)); break;
                case 1: ObserveSafely("collections", () => ObserveCollections(now)); break;
                case 2: ObserveSafely("storage", () => ObserveStorage(now)); break;
                case 3: ObserveSafely("voyages", () => ObserveActivities(now)); break;
                case 4: ObserveSafely("fashion", DrainFashionObservations); break;
            }
        }
        if (now < nextSample) return;
        nextSample = now.AddMilliseconds(ObservingGardens ? 50 : 250);
        try
        {
            var manager = HousingManager.Instance();
            if (manager == null || manager->CurrentTerritory == null)
            {
                // Ordinary non-housing zone. A transient load must not create a visit.
                snapshot = null; currentAddress = null; Volatile.Write(ref pendingTend, null); Volatile.Write(ref pendingRemove, null); Volatile.Write(ref pendingHarvest, null); Volatile.Write(ref pendingPlant, null); Volatile.Write(ref capturedContext, null); Volatile.Write(ref activeGardenMenu, null);
                if (Client.TerritoryType != 0) gate.Observe("outside", now);
                status = "No housing territory loaded.";
                DrainMessages();
                return;
            }
            if (!manager->CurrentTerritory->IsLoaded()) { currentAddress = null; Volatile.Write(ref pendingTend, null); Volatile.Write(ref pendingRemove, null); Volatile.Write(ref pendingHarvest, null); Volatile.Write(ref pendingPlant, null); Volatile.Write(ref capturedContext, null); Volatile.Write(ref activeGardenMenu, null); messages.Clear(); menuMessages.Clear(); readyMenus.Clear(); cropChats.Clear(); cropMatcher.Clear(); harvestInspections.Clear(); harvestedChats.Clear(); return; }
            var type = manager->GetCurrentHousingTerritoryType();
            var inside = type == HousingTerritoryType.Indoor;
            var address = AddressOf(inside ? manager->GetCurrentIndoorHouseId() : manager->GetCurrentHouseId());
            currentAddress = address;
            atOutdoorEstate = !inside && address is { Plot: > 0, Apartment: false, Workshop: false, Room: 0 };
            var actor = ReadActor();
            if (inside && address is not null)
            {
                var kind = gate.Observe(address.HouseId, now);
                if (kind is not null)
                {
                    var visit = new HouseObservation(Guid.NewGuid().ToString("N"), now, kind, actor, address);
                    config.Houses.Add(visit);
                    WakeObservationSync();
                    if (config.NotifyHouseEntries && kind == "house.entered") pendingHouseNotices.Add(visit);

                    SaveConfiguration();
                }
            }
            else if (type == HousingTerritoryType.Outdoor) gate.Observe("outside", now);
            status = address is null ? "Housing loaded; no complete property address yet." :
                $"World {address.WorldId} · Territory {address.TerritoryTypeId} · Ward {address.Ward} · Plot {address.Plot}";

            if (!ObservingGardens) { snapshot = null; messages.Clear(); menuMessages.Clear(); readyMenus.Clear(); cropChats.Clear(); cropMatcher.Clear(); harvestInspections.Clear(); harvestedChats.Clear(); return; }

            // This is candidate context, never a confirmed bed or successful action.
            uint? objectId = null; short? furnitureIndex = null;
            if (manager->OutdoorTerritory != null && type == HousingTerritoryType.Outdoor)
            {
                var obj = manager->OutdoorTerritory->TargetedHousingObject;
                if (obj != null) { objectId = obj->HousingObjectId.Id; furnitureIndex = obj->HousingFurnitureIndex; }
            }
            var target = Targets.Target;
            if(BedSyncWindowOpen&&atOutdoorEstate&&gardenBedSync is {Complete:false} setup&&target is not null&&
                setup.Matches(actor.ContentId,address,setup.Patch))
                setup.CheckDistance(target.Position.X,target.Position.Y,target.Position.Z);
            uint? eventArgument = null; ushort? timelineState = null;
            if (target is not null && target.ObjectKind == ObjectKind.EventObj && target.BaseId == 2003757 && target.Address != 0)
            {
                var eventObject = (NativeEventObject*)target.Address;
                eventArgument = eventObject->Arg;
                timelineState = eventObject->SharedTimelineState;
            }
            var plant = AgentHousingPlant.Instance();
            var planting = plant != null && plant->IsAgentActive();
            uint[] items = planting ? [plant->SelectedItems[0].ItemId, plant->SelectedItems[1].ItemId] : [];
            snapshot = new(now, actor, address, target?.GameObjectId.ToString("X16"),
                target?.Name.ToString(), objectId, furnitureIndex, planting, items,
                target is null ? null : new(target.BaseId, target.EntityId, target.ObjectKind.ToString(),
                    target.Position.X, target.Position.Y, target.Position.Z, eventArgument, timelineState));
            Volatile.Write(ref capturedContext, GardenContext.Capture(Volatile.Read(ref capturedContext), snapshot));
            if (recording)
            {
                var key = JsonSerializer.Serialize(new { address, snapshot.TargetId, snapshot.TargetDetails, objectId, furnitureIndex, planting, items });
                if (key != lastSnapshotKey) { lastSnapshotKey = key; AddDiagnostic(new(now, "garden.context", snapshot)); }
            }
            DrainMessages();
        }
        catch (Exception ex)
        {
            faulted = true; StopRecording();
            status = "Recorder paused after an error. See /xllog. Reload after checking game/plugin compatibility.";
            errorJournal.Record("plugin", "Equinox observation paused", exceptionType: ex.GetType().Name); Log.Error(ex, "Equinox observation paused");
        }
    }

    private unsafe void OnGardenMenu(AddonEvent type, AddonArgs args)
    {
        // Copy only garden-associated menus. Never modify or dispatch a UI event.
        if (!ObservingGardens || menuMessages.Count >= 128 ||
            !Player.IsLoaded || Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51]) return;
        var now = DateTimeOffset.UtcNow;
        var candidate = Volatile.Read(ref capturedContext)?.CandidateAt(now);
        if (candidate?.TargetDetails?.DataId != 2003757 || candidate.Actor.ContentId != Player.ContentId.ToString(CultureInfo.InvariantCulture)) return;
        var received = args as AddonReceiveEventArgs;
        var eventType = received is null ? (AtkEventType?)null : (AtkEventType)received.AtkEventType;
        // Hover/motion noise isn't evidence of an action.
        if (eventType is AtkEventType.MouseMove or AtkEventType.MouseOver or AtkEventType.MouseOut
            or AtkEventType.ListItemRollOver or AtkEventType.ListItemRollOut) return;
        try
        {
            var addon = (AtkUnitBase*)args.Addon.Address;
            if (addon == null) return;
            if (args.AddonName == "SelectString")
            {
                // Some UI paths finalize before forwarding their selection callback.
                // Retain identity briefly; only an actual callback can create an intent.
                if (type == AddonEvent.PreFinalize)
                {
                    var closing = Volatile.Read(ref activeGardenMenu);
                    if (closing?.AddonAddress == (nint)addon) Volatile.Write(ref activeGardenMenu, closing with {ClosedAt=now});
                }
                else if (type is AddonEvent.PostSetup or AddonEvent.PostRefresh)
                {
                    Volatile.Write(ref activeGardenMenu, null);
                    CaptureGardenMenuBeforeSelection(addon,now,candidate);
                }
            }
            int? index = null;
            if (received is not null && received.AtkEventData != 0 &&
                eventType is AtkEventType.ListItemClick or AtkEventType.ListItemSelect)
                index = ((AtkEventData*)received.AtkEventData)->ListItemData.SelectedIndex;
            var values = new List<object>();
            if (addon->AtkValues != null && type != AddonEvent.PreFinalize)
                for (var i = 0; i < Math.Min((int)addon->AtkValuesCount, 64); i++)
                {
                    var value = addon->AtkValues[i];
                    var valueType = (int)value.Type & 15;
                    object? copied = valueType switch {
                        2 => value.Bool, 3 => value.Int, 5 => value.UInt,
                        8 or 10 => CopyMenuText(value.String.Value), _ => null
                    };
                    if (copied is not null) values.Add(new { index = i, type = value.Type.ToString(), value = copied });
                }
            menuMessages.Enqueue(new(now, "garden.menuObservation", new {
                addon = args.AddonName, lifecycle = type.ToString(), valueCount = addon->AtkValuesCount, resolvedMenu = Volatile.Read(ref activeGardenMenu)?.Title,
                eventType = eventType?.ToString(), eventParam = received?.EventParam,
                selectedIndexCandidate = index, values, candidateTarget = candidate,
                confirmedAction = false, confirmedBed = false
            }));
        }
        catch (Exception ex) { errorJournal.Record("plugin", "Could not copy garden menu diagnostic", exceptionType: ex.GetType().Name); Log.Error(ex, "Could not copy garden menu diagnostic"); }
    }

    private static unsafe string? CopyMenuText(byte* value)
    {
        if (value == null) return null;
        var length = 0;
        while (length < 512 && value[length] != 0) length++;
        return System.Text.Encoding.UTF8.GetString(new ReadOnlySpan<byte>(value, length));
    }

    // Some automation selects inside PostSetup before our listener runs. Capture the
    // exact live menu before forwarding that callback, with the same identity checks.
    private unsafe void CaptureGardenMenuBeforeSelection(AtkUnitBase* addon,DateTimeOffset now,GardenSnapshot? candidate)
    {
        if(!ObservingGardens||!Player.IsLoaded||candidate?.TargetDetails?.DataId!=2003757||candidate.Actor.ContentId!=Player.ContentId.ToString(CultureInfo.InvariantCulture)||
            addon==null||addon!=(AtkUnitBase*)GardenGui.GetAddonByName("SelectString").Address)return;
                    if (addon->AtkValues != null && addon->AtkValuesCount > 7 &&
                        ((int)addon->AtkValues[5].Type & 15) == 3)
                    {
                        string? first = null, second = null;
                        if (addon->AtkValuesCount > 8)
                        {
                            if (((int)addon->AtkValues[7].Type & 15) is 8 or 10) first = CopyMenuText(addon->AtkValues[7].String.Value);
                            if (((int)addon->AtkValues[8].Type & 15) is 8 or 10) second = CopyMenuText(addon->AtkValues[8].String.Value);
                        }
                        var count = GardenMenu.VisibleOptionCount(addon->AtkValues[5].Int, addon->AtkValuesCount - 7, first, second);
                        var titleType = (int)addon->AtkValues[2].Type & 15;
                        if (count is > 0 and <= 16 && 7 + count <= addon->AtkValuesCount && titleType is 8 or 10)
                        {
                            var title = CopyMenuText(addon->AtkValues[2].String.Value) ?? "";
                            var options = new string[count];
                            var valid = true;
                            for (var j = 0; j < count; j++)
                            {
                                var optionType = (int)addon->AtkValues[7 + j].Type & 15;
                                if (optionType is 0 or 1) { options[j] = ""; continue; }
                                if (optionType is not (8 or 10)) { valid = false; break; }
                                options[j] = CopyMenuText(addon->AtkValues[7 + j].String.Value) ?? "";
                            }
                            if (valid)
                            {
                                var menu = new GardenMenu((nint)addon, now, candidate, title, options);
                                Volatile.Write(ref activeGardenMenu, menu);
                                RememberGuidanceBed(menu);
                                if (menu.Options.Any(x=>x is "Plant Seeds" or "Tend Crop" or "Harvest Crop" or "Remove Crop") && readyMenus.Count < 128) readyMenus.Enqueue(menu);
                            }
                        }
                    }
    }
    private unsafe void ObserveGardenSelection(AtkUnitBase* addon, int?[] copied, bool close, string source)
    {
        var menu = Volatile.Read(ref activeGardenMenu);
        var now = DateTimeOffset.UtcNow;
        if (!ObservingGardens || menu is null || menu.AddonAddress != (nint)addon ||
            copied.Length == 0 || menuMessages.Count >= 128 || !Player.IsLoaded ||
            menu.Target.Actor.ContentId != Player.ContentId.ToString(CultureInfo.InvariantCulture) ||
            Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] ||
            !menu.Matches(now, Volatile.Read(ref capturedContext)?.CandidateAt(now))) return;
        // The integer entry point may forward through the general entry point.
        // Consume the menu once, so both paths retain one action/receipt identity.
        if (!ReferenceEquals(Interlocked.CompareExchange(ref activeGardenMenu, null, menu), menu)) return;
        var option = menu.OptionAt(copied[0]);
        Volatile.Write(ref pendingTend, TendIntent.From(menu, option, now,GardenResolver()));
        Volatile.Write(ref pendingRemove, RemoveIntent.From(menu, option, now));
        Volatile.Write(ref pendingHarvest, HarvestIntent.From(menu, option, now, harvestInspections.ToArray(), CropItemId));
        menuMessages.Enqueue(new(now, "garden.callbackObservation", new {
            menuTitle=menu.Title, options=menu.Options, arguments=copied,
            selectedOptionCandidate=option, close, source,
            candidateTarget=menu.Target, confirmedAction=false,
            note="Submitted option is not proof of successful execution."
        }));
        lastSubmittedOption=$"{menu.Title}: {option ?? "unresolved (see export)"}";
    }

    private int gardenCallbackDepth;
    private unsafe byte ObserveCallback(AtkUnitBase* addon, uint count, AtkValue* values, byte close)
    {
        gardenCallbackDepth++;try{
        // Forward each original exactly once with untouched arguments and return value.
        // No game action is initiated; only submitted garden selections are observed.
        try
        {
            if(count==1&&values!=null&&((int)values[0].Type&15) is 3 or 5){CaptureFollowInstanceChoice(addon,values[0].Int);CaptureTransportChoice(addon,values[0].Int);CaptureHelperChoice(addon,values[0].Int);}
            RecordQuestCallback(addon,count,values);
            CaptureHelperPurchase(addon,count,values);
            CaptureHelperQuestCallback(addon,count,values);
            CaptureHelperResultCallback(addon,count,values);
            RecordNativeTravelCallback(addon,count,values);
            ObserveTravelCallbackDiagnostic(addon,count,values);
            CaptureWardMenu(addon,count,values);
            CaptureFollowRoom(addon,count,values);
            ObserveFollowAethernetCallback(addon,count,values);
            if(gardenCallbackDepth==1&&ObservingGardens&&Volatile.Read(ref activeGardenMenu)==null&&count is >0 and <=16)
                CaptureGardenMenuBeforeSelection(addon,DateTimeOffset.UtcNow,Volatile.Read(ref capturedContext)?.CandidateAt(DateTimeOffset.UtcNow));
            if (ObservingGardens && Volatile.Read(ref activeGardenMenu)?.AddonAddress == (nint)addon && count is > 0 and <= 16 && values != null)
            {
                var copied=new int?[(int)count];
                for (var i=0; i<count; i++)
                {
                    var valueType=(int)values[i].Type & 15;
                    if (valueType==3) copied[i]=values[i].Int;
                    else if (valueType==5 && values[i].UInt<=int.MaxValue) copied[i]=(int)values[i].UInt;
                }
                ObserveGardenSelection(addon,copied,close!=0,"FireCallback");
            }
        }
        catch (Exception ex) { errorJournal.Record("plugin", "Could not copy garden callback diagnostic", exceptionType:ex.GetType().Name); Log.Error(ex,"Could not copy garden callback diagnostic"); }
        return callbackHook!.Original(addon,count,values,close);

        }finally{gardenCallbackDepth--;}
    }

    private unsafe byte ObserveCallbackInt(AtkUnitBase* addon, int value)
    {
        gardenCallbackDepth++;try{
        try
        {
            var diagnosticValue=new AtkValue{Type=AtkValueType.Int,Int=value};RecordQuestCallback(addon,1,&diagnosticValue);CaptureHelperQuestCallback(addon,1,&diagnosticValue);RecordNativeTravelCallback(addon,1,&diagnosticValue);ObserveTravelCallbackDiagnostic(addon,1,&diagnosticValue);
            CaptureFollowInstanceChoice(addon,value);
            CaptureTransportChoice(addon,value);
            CaptureHelperChoice(addon,value);
            if(gardenCallbackDepth==1&&ObservingGardens&&Volatile.Read(ref activeGardenMenu)==null)
                CaptureGardenMenuBeforeSelection(addon,DateTimeOffset.UtcNow,Volatile.Read(ref capturedContext)?.CandidateAt(DateTimeOffset.UtcNow));
            if (ObservingGardens && Volatile.Read(ref activeGardenMenu)?.AddonAddress == (nint)addon)
                ObserveGardenSelection(addon,[value],false,"FireCallbackInt");
        }
        catch (Exception ex) { errorJournal.Record("plugin", "Could not copy garden integer callback diagnostic", exceptionType:ex.GetType().Name); Log.Error(ex,"Could not copy garden integer callback diagnostic"); }
        return callbackIntHook!.Original(addon,value);

        }finally{gardenCallbackDepth--;}
    }

    private unsafe void ObservePlantSelection(AgentHousingPlant* agent)
    {
        try
        {
            Volatile.Write(ref pendingPlant, null);
            var now = DateTimeOffset.UtcNow;
            var target = Volatile.Read(ref capturedContext)?.CandidateAt(now);
            if (ObservingGardens && agent != null && Player.IsLoaded && target?.Actor.ContentId == Player.ContentId.ToString(CultureInfo.InvariantCulture) &&
                target.TargetDetails?.DataId == 2003757 && target.Address is not null && !Conditions[ConditionFlag.BetweenAreas] && !Conditions[ConditionFlag.BetweenAreas51])
            {
                var soil = agent->SelectedItems[0].ItemId; var seed = agent->SelectedItems[1].ItemId;
                var sheet = DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>(Dalamud.Game.ClientLanguage.English);
                var seedName = sheet.GetRowOrDefault(seed)?.Name.ToString(); var soilName = sheet.GetRowOrDefault(soil)?.Name.ToString();
                if (seed != 0 && soil != 0 && !string.IsNullOrWhiteSpace(seedName) && !string.IsNullOrWhiteSpace(soilName))
                    Volatile.Write(ref pendingPlant, new(Guid.NewGuid().ToString("N"), now, target, new(seed, seedName, soil, soilName)));
            }
        }
        catch (Exception ex) { errorJournal.Record("plugin", "Could not copy plant selection", exceptionType: ex.GetType().Name); Log.Error(ex, "Could not copy plant selection"); }
        plantHook!.Original(agent);
    }

    private unsafe void ObserveSignboard(AgentHousingSignboard* agent, HousingSignboardPacket* packet)
    {
        try
        {
            if (Player.IsLoaded && packet != null && placards.Count < 32)
            {
                var address = AddressOf(packet->HouseId);
                if (address is not null && !address.Apartment && !address.Workshop && address.Room == 0 && packet->Size <= 2)
                    placards.Enqueue(new(Player.ContentId.ToString(CultureInfo.InvariantCulture), address, packet->NameString,
                        packet->Size switch { 0 => "Small", 1 => "Medium", _ => "Large" }, packet->EstateType,
                        packet->OwnerNameString, packet->FCTagString, DateTimeOffset.UtcNow));
            }
        }
        catch (Exception ex) { errorJournal.Record("plugin", "Could not copy estate placard", exceptionType: ex.GetType().Name); Log.Error(ex, "Could not copy estate placard"); }
        signboardHook!.Original(agent, packet);
    }

    private void ObserveSafely(string source, Action observe)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try { observe(); }
        catch (Exception ex)
        {
            errorJournal.Record(source, "Observation deferred; other tracking continues.", exceptionType: ex.GetType().Name);
            Log.Debug(ex, "{Source} observation deferred", source);
        }
        finally { TrackPerformance(source, started); }
    }

    private void WakeObservationSync()
    {
        idleSyncQueue.Invalidate();
        nextSync = SyncSchedule.Wake(DateTimeOffset.UtcNow, nextSync, lastSyncAttempt, syncFailures);
    }

    private void KeepDiscovery(SyncEvent e, bool force = false, bool save = true)
    {
        if (!SyncValidation.CanSend(e, DateTimeOffset.UtcNow)) return;
        RefreshObservationIndex();
        var last = observations.LastDiscovery(e);
        if (!force && last is not null && !GardenTargetMap.CanRepeatObservation(e.Kind, e.At - last.At) &&
            !(e.GardenTarget is not null && e.At-last.At > TimeSpan.FromDays(30)) &&
            !(e.Kind is "garden.ready" or "garden.observed" or "garden.status" or "garden.empty" or "garden.dead" && observations.PlantedAfter(e,last.At)))
        {
            if (DiscoveryReadIndex.SameProfile(last,e)) return;
            if (JsonSerializer.Serialize(new { last.Actor, last.Address, last.House, last.Character, last.Crop, last.Collection, last.Fashion, last.Voyage, last.GardenTarget, last.Storage, last.Company, last.CachedVoyage, last.Supplies, last.Lottery, last.LotteryResult, last.SharedEstates }) ==
                JsonSerializer.Serialize(new { e.Actor, e.Address, e.House, e.Character, e.Crop, e.Collection, e.Fashion, e.Voyage, e.GardenTarget, e.Storage, e.Company, e.CachedVoyage, e.Supplies, e.Lottery, e.LotteryResult, e.SharedEstates })) return;
        }
        config.Discoveries.Add(e);
        if(e.Kind is "fashion.observed" or "collection.observed" or "storage.observed")RequestCelebrationCheck(e.Kind);
        WakeObservationSync();
        if(collectingStorage)storageChanged=true;else if(save)SaveConfiguration();
    }

    private unsafe void ObserveDetails(DateTimeOffset now)
    {
        var actor = ReadActor();
        if (!SyncValidation.ActorReady(actor) || Player.ClassJob.RowId == 0 || Player.Level == 0) return;
        while (placards.TryDequeue(out var placard)) if (placard.CharacterId == actor.ContentId) estateNames[placard.Address.HouseId] = placard;
        FreeCompanyDetails? fc = null;
        var proxy = InfoProxyFreeCompany.Instance(); var members = InfoProxyFreeCompanyMember.Instance();
        // The general FC proxy can show another FC. Require our character in the matching member list.
        if (proxy != null && members != null && proxy->Id != 0 && proxy->Id == members->FreeCompanyId && proxy->HomeWorldId == actor.HomeWorldId &&
            members->EntryCount is > 0 and <= 512 && members->CharData != null)
        {
            for (var i = 0; i < (int)members->EntryCount; i++)
                if (members->CharData[i].ContentId == Player.ContentId && (members->CharData[i].HomeWorld == 0 || members->CharData[i].HomeWorld == actor.HomeWorldId))
                    fc = new(proxy->Id.ToString(CultureInfo.InvariantCulture), proxy->NameString, members->CharData[i].FCTagString, proxy->HomeWorldId, proxy->MasterString, new(proxy->Rank, proxy->TotalMembers, "member-list", actor.HomeWorldName ?? "", GrandCompany: CompanyGrandName((byte)proxy->GrandCompany)));
        }
        if (fc is not null && SyncValidation.CompleteCompany(fc) is null)
        {
            errorJournal.Record("character-details", "Incomplete optional FC details deferred; character/job/rank observations continue.");
            fc = null;
        }
        RefreshOwnedCompany(actor, fc is not null, now);
        // The company profile may describe a different FC. Use it for that placard only;
        // it never proves that the visiting character is a member.
        foreach (var sign in estateNames.Values.Where(s => s.CharacterId == actor.ContentId && now - s.At < TimeSpan.FromMinutes(2)))
        {
            var isFc = sign.EstateType == (byte)EstateType.FreeCompanyEstate;
            if (!isFc && sign.EstateType != (byte)EstateType.PersonalEstate) continue;
            FreeCompanyDetails? placardFc = null;
            if (isFc && proxy != null && proxy->Id != 0 && proxy->HomeWorldId == sign.Address.WorldId &&
                string.Equals(proxy->NameString.Trim(), sign.OwnerName.Trim(), StringComparison.OrdinalIgnoreCase))
                placardFc = new(proxy->Id.ToString(CultureInfo.InvariantCulture), proxy->NameString, sign.FcTag, proxy->HomeWorldId, proxy->MasterString);
            if (isFc && observedCompany is { } viewed && now - observedCompanyAt < TimeSpan.FromSeconds(10) && CompanyProfileIdentity.MatchesPlacard(viewed, sign)) placardFc = viewed;
            KeepDiscovery(new(Guid.NewGuid().ToString("N"), "house.placard", now, actor, sign.Address,
                House: new(isFc ? "Free Company house" : "Private house", sign.Size, "observed-placard", placardFc, sign.Name, sign.OwnerName)), force: !DiscoveryReads().SawPlacard(actor.ContentId,sign.Address.HouseId,sign.At));
        }
        var jobSheet = DataManager.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>(Dalamud.Game.ClientLanguage.English);
        var jobs = new List<JobDetails>(48);
        int highest=0, highestBattle=0;
        foreach(var job in jobSheet)
        {
            if(job.RowId==0 || job.ExpArrayIndex<0)continue;
            var name=job.Abbreviation.ToString();
            if(string.IsNullOrWhiteSpace(name))continue;
            int level=Player.GetClassJobLevel(job);
            if(level<=0)continue;
            jobs.Add(new(job.RowId,name,level));
            highest=Math.Max(highest,level);
            if(job.RowId<8 || job.RowId>18)highestBattle=Math.Max(highestBattle,level);
        }
        var jobName = jobSheet.GetRowOrDefault(Player.ClassJob.RowId)?.Abbreviation.ToString() ?? "";
        var info = new CharacterDetails(Player.ClassJob.RowId, jobName, Player.Level, jobs.Count==0?Player.Level:highest,
            Player.Race.Value.Masculine.ToString(), Player.Tribe.Value.Masculine.ToString(), (Player.Sex == 0 ? "Male" : "Female"), jobs.ToArray(), fc, highestBattle);
        info = AddIdentityAndProgress(info);
        if (fc != null) info = info with { FcAccess = ReadFcAccess(fc.Id, proxy, members, now) };
        if (SyncValidation.CharacterReady(info))
        {
            KeepDiscovery(new(Guid.NewGuid().ToString("N"), "character.updated", now, actor, null, Character: info), now >= nextCharacterRefresh);
            if (now >= nextCharacterRefresh) nextCharacterRefresh = now.AddHours(1);
        }
        else errorJournal.Record("character-details", "Character observation incomplete (job, level or identity fields); retrying.", kind: "character.updated");
        if (SyncValidation.CompanyReady(fc)) KeepDiscovery(new(Guid.NewGuid().ToString("N"), "company.observed", now, actor, null, Company: fc));
        var manager = HousingManager.Instance();
        if (manager == null) return;
        ObserveSharedEstates(actor,now);
        var loaded = manager->CurrentTerritory != null && manager->CurrentTerritory->IsLoaded();
        foreach (var estate in new[] { EstateType.FreeCompanyEstate, EstateType.PersonalEstate })
        {
            var owned = AddressOf(HousingManager.GetOwnedHouseId(estate));
            if (owned is null || owned.WorldId != actor.HomeWorldId || estate == EstateType.FreeCompanyEstate && fc is null) continue;
            var current = owned;
            var size = "";
            if (loaded && manager->GetCurrentHousingTerritoryType() == HousingTerritoryType.Outdoor && manager->OutdoorTerritory != null && manager->GetCurrentHouseId().TerritoryTypeId == owned.TerritoryTypeId && manager->GetCurrentHouseId().WardIndex + 1 == owned.Ward && manager->GetCurrentHouseId().WorldId == owned.WorldId)
            {
                var plot = manager->OutdoorTerritory->Plots[current.Plot - 1];
                if (plot.State == PlotState.OwnedEstate) size = plot.Size switch { PlotSize.Small => "Small", PlotSize.Medium => "Medium", PlotSize.Large => "Large", _ => "" };
            }
            var history=DiscoveryReads();
            var recorded=history.Last("house.discovered",actor.ContentId,current.HouseId)?.House;
            if (size.Length == 0) size = recorded?.Size ?? "";
            estateNames.TryGetValue(current.HouseId, out var sign);
            if (sign is not null && (sign.CharacterId != actor.ContentId || sign.EstateType != (byte)estate)) sign = null;
            if (sign is not null) size = sign.Size;
            var estateName = sign?.Name ?? recorded?.EstateName ?? "";
            var house = new HouseDetails(estate == EstateType.FreeCompanyEstate ? "Free Company house" : "Private house", size, "owned-estate-id", estate == EstateType.FreeCompanyEstate ? fc : null, estateName);
            if (estate == EstateType.FreeCompanyEstate && fc is not null)
            {
                // Repair only this actor's FC bid at the game-confirmed owned plot.
                // The cloud links the resulting ownership event to the same round.
                foreach (var observation in history.LatestBids(actor.ContentId))
                    if (OwnedLotteryIdentity.Resolve(observation, actor, current, fc, now) is { } bid) RecordLottery(bid, now);
            }
            KeepDiscovery(new(Guid.NewGuid().ToString("N"), "house.discovered", now, actor, current, House: house));
            discoveryStatus = estate == EstateType.FreeCompanyEstate ? $"FC estate detected: {fc!.Name} · W{current.Ward} P{current.Plot}" : $"Private estate detected: W{current.Ward} P{current.Plot}";
        }
    }

    private void OnGardenChat(IHandleableChatMessage message)
    {
        if((ventureRun is {Stage:VStage.Open} || collectionBell is {Step:CollectionBellStep.Open}) &&
           message.LogKind is (XivChatType.SystemMessage or XivChatType.Notice))
            ObserveBellMessage(message.OriginalMessage.ExtractText());
        if(message.LogKind is XivChatType.ErrorMessage or XivChatType.SystemError)
            ObserveWorkflowError(message.OriginalMessage.ExtractText(),"chat");
        if(message.LogKind is XivChatType.SystemMessage or XivChatType.Notice&&message.OriginalMessage.ExtractText().Trim()=="No longer following a target."){
            nativeFollowRequested=false;followStopUnconfirmed=false;
            if(!followSession.Armed&&!followStopPending){followStatus="STOPPED — Game follow cancelled.";RefreshFollowBar();}
            if(config.EnableFollowThem)RecordFollowTravel("Game follow cancelled",new {pendingStop=followStopPending});
        }
        if (config.EnableFollowThem && message.LogKind is XivChatType.ErrorMessage or XivChatType.SystemError &&
            DateTimeOffset.UtcNow-lastFollowCommandAt < TimeSpan.FromSeconds(2) &&
            FollowCommandFeedback.IsRejection(message.OriginalMessage.ExtractText(),lastFollowCommand))
            Interlocked.Exchange(ref followCommandRejected,1);
        if(config.EnableFollowThem&&followSession.Armed&&(pendingTransport!=null||receivedPortal!=null||travelAwaitingArrival!=null)&&message.LogKind is XivChatType.ErrorMessage or XivChatType.SystemError&&message.OriginalMessage.ExtractText().Contains("Unable to execute action from this location",StringComparison.Ordinal))
            TravelDiagnostic("The game rejected the interaction position. Move closer to the doorway on the same floor; the trip is not complete.");
        if(independentQuestId!=0&&independentStepSent&&independentNpc!=0&&
            message.LogKind is (XivChatType.SystemMessage or XivChatType.Notice or XivChatType.ErrorMessage or XivChatType.SystemError)&&
            message.OriginalMessage.ExtractText().Trim() is ("Event canceled." or "Event cancelled."))
            independentCancellationSeen=true;
        if (fleetRun is { Step: FleetStep.Select or FleetStep.Register } run &&
            message.LogKind is (XivChatType.ErrorMessage or XivChatType.SystemError or XivChatType.SystemMessage or XivChatType.Notice) &&
            IsRegistrationDenial(message.OriginalMessage.ExtractText()))
            run.RegistrationDenied = true;
        ObserveHarvestChat(message);
        if (!ObservingGardens || cropChats.Count >= 128 || !Player.IsLoaded ||
            Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] ||
            message.LogKind is not (XivChatType.SystemMessage or XivChatType.GatheringSystemMessage or XivChatType.Notice)) return;
        var now = DateTimeOffset.UtcNow;
        var target = Volatile.Read(ref capturedContext)?.CandidateAt(now);
        if (target?.TargetDetails?.DataId != 2003757 || target.Address is null || target.Actor.ContentId != Player.ContentId.ToString(CultureInfo.InvariantCulture)) return;
        // A newly selected bed must not inherit the previous framework snapshot.
        if (Targets.Target is { } current && current.GameObjectId.ToString("X16") != target.TargetId) return;
        var text = message.OriginalMessage.ExtractText();
        var sender = message.OriginalSender.ExtractText();
        if (text.Length > 512 || sender.Length > 100) return;
        var observation = new CropChat(now, target, text, sender);
        cropChats.Enqueue(observation);
        harvestInspections.Enqueue(observation);
        while (harvestInspections.Count > 64) harvestInspections.TryDequeue(out _);
        // Bounded local history captures garden-only system text even outside a timed recording.
        // No inferred growth stage and no diagnostic text is uploaded.
        if (menuMessages.Count < 128)
            menuMessages.Enqueue(new(now, "garden.chatObservation", new { chatType = message.LogKind.ToString(), text, sender, candidateTarget = target }));
    }

    private void ObserveHarvestChat(IHandleableChatMessage message)
    {
        if(!ObservingGardens||!Player.IsLoaded||harvestedChats.Count>=128||
            Conditions[ConditionFlag.BetweenAreas]||Conditions[ConditionFlag.BetweenAreas51]||
            message.LogKind is not (XivChatType.SystemMessage or XivChatType.GatheringSystemMessage or XivChatType.Notice or XivChatType.LootNotice or XivChatType.Gathering or XivChatType.Item))return;
        var intent=Volatile.Read(ref pendingHarvest);if(intent is null)return;
        var now=DateTimeOffset.UtcNow;
        if(now-intent.At>TimeSpan.FromSeconds(10)){Interlocked.CompareExchange(ref pendingHarvest,null,intent);return;}
        if(intent.Target.Actor.ContentId!=Player.ContentId.ToString(CultureInfo.InvariantCulture))return;
        var text=message.OriginalMessage.ExtractText();
        if(!text.TrimStart().StartsWith("You obtain ",StringComparison.Ordinal))return;
        try
        {
            var item=HarvestReceipt.FromChat(text,message.OriginalSender.ExtractText(),
                SeString.Parse(message.OriginalMessage.Data.Span).Payloads.OfType<ItemPayload>().Select(p=>p.ItemId));
            var current=Volatile.Read(ref capturedContext)?.Current;
            var confirmed=intent.ConfirmChat(item,now,current);
            if(Targets.Target is {} liveTarget&&liveTarget.GameObjectId.ToString("X16")!=intent.Target.TargetId)confirmed=null;
            if(menuMessages.Count<128)menuMessages.Enqueue(new(now,"garden.harvestChatReceipt",new {chatType=message.LogKind.ToString(),receivedItem=item,expectedItem=intent.CropItemId,intent.Patch,intent.Bed,confirmed=confirmed is not null}));
            if(confirmed is not null&&item is {} received&&ReferenceEquals(Interlocked.CompareExchange(ref pendingHarvest,null,intent),intent))
                harvestedChats.Enqueue((confirmed,intent.Target,received));
        }
        catch(Exception ex){errorJournal.Record("garden-harvest","Could not read harvest item link from original chat.",exceptionType:ex.GetType().Name);}
    }

    private bool IsKnownCropItem(string name) => CropItemId(name) > 0;
    private uint CropItemId(string name)
    {
        if (knownCropItems.TryGetValue(name, out var id)) return id;
        id = DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>(Dalamud.Game.ClientLanguage.English)
            .FirstOrDefault(x => string.Equals(x.Name.ToString(), name, StringComparison.OrdinalIgnoreCase)).RowId;
        if (knownCropItems.Count < 512) knownCropItems[name] = id;
        return id;
    }

    private void OnLog(ILogMessage message)
    {
        if(message.LogMessageId==FlightCeilingMessage && FlightActive)
            Interlocked.Exchange(ref flightCeilingSignal,1);
        // No game writes. Copy numeric values for action matching
        // while the native message is valid; inspect housing later on the framework thread.
        if (!ObservingGardens || messages.Count >= 256) return;
        var count = Math.Min((int)message.ParameterCount, 16);
        var parameters = new int?[count];
        for (var i = 0; i < count; i++) if (message.TryGetIntParameter(i, out var n)) parameters[i] = n;
        // Local diagnostic only: garden-system string arguments may identify an existing crop.
        // Never collect player chat, format native messages, or upload diagnostic text.
        var now = DateTimeOffset.UtcNow;
        if (message.LogMessageId is >= 4005 and <= 4026 && menuMessages.Count < 128 &&
            Volatile.Read(ref capturedContext)?.CandidateAt(now)?.TargetDetails?.DataId == 2003757)
        {
            var textParameters = new string?[count];
            for (var i = 0; i < count; i++)
                if (message.TryGetStringParameter(i, out var value))
                {
                    var text = value.ToString();
                    textParameters[i] = text.Length > 512 ? text[..512] : text;
                }
            menuMessages.Enqueue(new(now, "garden.logTextObservation", new { logMessageId = message.LogMessageId, textParameters, parameters, candidateTarget=Volatile.Read(ref capturedContext)?.CandidateAt(now) }));
        }
        var context = Volatile.Read(ref capturedContext);
        var harvest = Volatile.Read(ref pendingHarvest);
        var receivedItem = harvestReceipts.TryGetValue(message.LogMessageId, out var receipt) ? receipt.Item(parameters) : null;
        var harvestConfirmed = harvest?.Confirm(message.LogMessageId, receivedItem, now, context?.CandidateAt(now));
        // Consume at capture time: a later crossbred seed reward cannot clear the next bed.
        if (harvest is not null && (message.LogMessageId is 4013 or 4014 || harvestConfirmed is not null))
            Interlocked.CompareExchange(ref pendingHarvest, null, harvest);
        messages.Enqueue((now, message.LogMessageId, parameters, context, Volatile.Read(ref pendingTend), Volatile.Read(ref pendingPlant), Volatile.Read(ref pendingRemove), harvest, receivedItem));
    }

    private static GardenTargetDetails? GardenTargetOf(GardenSnapshot s) => s.TargetDetails is { EventArgument: {} argument } t ? new(argument,t.X,t.Y,t.Z) : null;

    private void DrainMessages()
    {
        while (readyMenus.TryDequeue(out var menu))
        {
            ObserveBedSync(menu.Target,menu.OpenedAt,menu.NumberedLocation());
            cropMatcher.Add(menu);
            if(menu.NumberedLocation() is {} numbered && menu.Target.Address is {} numberedAddress && GardenTargetOf(menu.Target) is {} mappedTarget)
                KeepDiscovery(new(Guid.NewGuid().ToString("N"),"garden.mapped",menu.OpenedAt,WithWorldNames(menu.Target.Actor),WithAddressNames(numberedAddress),numbered.Patch,numbered.Bed,GardenTarget:mappedTarget));
            if (menu.DeadLocation() is { } dead && menu.Target.Address is { } deadAddress)
                KeepDiscovery(new(Guid.NewGuid().ToString("N"), "garden.dead", menu.OpenedAt,
                    WithWorldNames(menu.Target.Actor), WithAddressNames(deadAddress), dead.Patch, dead.Bed, GardenTarget: GardenTargetOf(menu.Target)));
            if (menu.EmptyLocation() is { } empty && menu.Target.Address is { } emptyAddress)
                KeepDiscovery(new(Guid.NewGuid().ToString("N"), "garden.empty", menu.OpenedAt,
                    WithWorldNames(menu.Target.Actor), WithAddressNames(emptyAddress), empty.Patch, empty.Bed, GardenTarget: GardenTargetOf(menu.Target)));
            if (menu.ReadyLocation() is { } location && menu.Target.Address is { } address)
                KeepDiscovery(new(Guid.NewGuid().ToString("N"), "garden.ready", menu.OpenedAt,
                    WithWorldNames(menu.Target.Actor), WithAddressNames(address), location.Patch, location.Bed, GardenTarget: GardenTargetOf(menu.Target)));
        }
        while (cropChats.TryDequeue(out var chat))
        {
            if(GardenTargetMap.IsEmptyChat(chat))
            {
                CheckGardenCalibration(chat.Target,chat.At);
                ObserveBedSync(chat.Target,chat.At);
                KeepDiscovery(new(Guid.NewGuid().ToString("N"),"garden.empty.unmapped",chat.At,WithWorldNames(chat.Target.Actor),WithAddressNames(chat.Target.Address!),GardenTarget:GardenTargetOf(chat.Target)));
                cropChatStatus="Empty bed observed · matching its recorded patch and bed identity.";
            }
            else cropMatcher.Add(chat);
        }
        foreach (var observed in cropMatcher.Drain(DateTimeOffset.UtcNow, IsKnownCropItem, true))
        {
            if(observed.Patch==0)CheckGardenCalibration(observed.Target,observed.At);
            ObserveBedSync(observed.Target,observed.At,observed.Patch>0?(observed.Patch,observed.Bed):null);
            KeepDiscovery(new(Guid.NewGuid().ToString("N"), observed.Crop.Status is not null?(observed.Patch==0?"garden.status.unmapped":"garden.status"):observed.Patch == 0 ? "garden.unmapped" : "garden.observed", observed.At,
                WithWorldNames(observed.Target.Actor), WithAddressNames(observed.Target.Address!), observed.Patch, observed.Bed, Crop: observed.Crop, GardenTarget: GardenTargetOf(observed.Target)));
            cropChatStatus = $"{observed.Crop.CropName} · patch {observed.Patch}, bed {observed.Bed} · {observed.Crop.Status??"ready to harvest"}";
        }
        DrainGardenCalibration(DateTimeOffset.UtcNow);
        while (menuMessages.TryDequeue(out var menu)) { gardenMessageJournal.Record(menu); if (recording) { menuObservations++; AddDiagnostic(menu); } }
        while(harvestedChats.TryDequeue(out var chatHarvest))
        {
            var harvested=chatHarvest.Record;
            if(!ObservingGardens||config.Discoveries.Any(e=>e.Id==harvested.EventId))continue;
            KeepDiscovery(new(harvested.EventId,"garden.empty",harvested.ConfirmedAt,WithWorldNames(harvested.Actor),WithAddressNames(harvested.Address),harvested.Patch,harvested.Bed,GardenTarget:GardenTargetOf(chatHarvest.Target),HarvestItemId:chatHarvest.Item),force:true);
            cropChatStatus=$"Harvested · patch {harvested.Patch}, bed {harvested.Bed} is empty.";
            gardenMessageJournal.Record(new(harvested.ConfirmedAt,"garden.harvestConfirmed",new {harvested.Patch,harvested.Bed,receivedItem=chatHarvest.Item,evidence="original-obtain-chat-item-link"}));
        }
        while (messages.TryDequeue(out var message))
        {
            if (!ObservingGardens) continue;
            var candidate = message.Context?.CandidateAt(message.At);
            var harvested = message.Harvest?.Confirm(message.Id, message.ReceivedItem, message.At, candidate);
            if (harvested is not null && !config.Discoveries.Any(e => e.Id == harvested.EventId))
            {
                KeepDiscovery(new(harvested.EventId, "garden.empty", harvested.ConfirmedAt, WithWorldNames(harvested.Actor), WithAddressNames(harvested.Address), harvested.Patch, harvested.Bed, GardenTarget:GardenTargetOf(message.Harvest!.Target), HarvestItemId:message.ReceivedItem), force:true);
                cropChatStatus = $"Harvested · patch {harvested.Patch}, bed {harvested.Bed} is empty.";
                gardenMessageJournal.Record(new(message.At, "garden.harvestConfirmed", new { harvested.Patch, harvested.Bed, cropItemId=message.Harvest.CropItemId, receivedItem=message.ReceivedItem, logMessageId=message.Id }));
            }
            var removed=message.Remove?.Confirm(message.Id,message.At,candidate);
            if(removed is not null&&!config.Discoveries.Any(e=>e.Id==removed.EventId))
                KeepDiscovery(new(removed.EventId,"garden.empty",removed.ConfirmedAt,WithWorldNames(removed.Actor),WithAddressNames(removed.Address),removed.Patch,removed.Bed,GardenTarget:GardenTargetOf(message.Remove!.Target)),force:true);
            if(message.Id is 4018 or 4025 or 4026)Volatile.Write(ref pendingRemove,null);
            var confirmed = message.Intent?.Confirm(message.Id, message.At, candidate);
            if (confirmed?.Kind == "garden.fertilized")
            {
                if (!config.Discoveries.Any(e => e.Id == confirmed.EventId)) KeepDiscovery(new(confirmed.EventId, "garden.fertilized", confirmed.ConfirmedAt, WithWorldNames(confirmed.Actor), WithAddressNames(confirmed.Address), confirmed.Patch, confirmed.Bed), force: true);
            }
            else if (confirmed is not null && !config.Tending.Any(x => x.EventId == confirmed.EventId))
            {
                config.Tending.Add(confirmed);
                GardenActionRecorded();

                SaveConfiguration();
            }
            var planted = message.Plant?.Confirm(message.Id, message.Parameters, message.At, candidate);
            if (planted is not null && !config.Planting.Any(x => x.EventId == planted.EventId))
            {
                config.Planting.Add(planted);
                GardenActionRecorded();

                SaveConfiguration();
            }
            if (message.Id is >= 4005 and <= 4009) Volatile.Write(ref pendingPlant, null);
            var signal = GardenSignals.Classify(message.Id);
            AddDiagnostic(new(message.At, "game.logObservation", new {
                logMessageId = message.Id, parameters = message.Parameters, signal,
                context = message.Context?.Current, candidateTarget = candidate,
                targetAssociation = candidate is null ? "unavailable" : "recent-context-only",
                confirmedBed = false, bedSlot = (int?)null
            }));
            if (signal != "unclassified")
            {
                recentSignals.Add($"{message.At:HH:mm:ss} · {signal} · target {candidate?.TargetId ?? "unknown"}");
                if (recentSignals.Count > 6) recentSignals.RemoveAt(0);
            }
        }
    }

    private void AddDiagnostic(Diagnostic item)
    {
        if (!recording) return;
        if (diagnostics.Count >= 2000) { StopRecording(); status = "Recording limit reached. Export the test."; return; }
        diagnostics.Add(item);
    }

    private void StartRecording()
    {
        diagnostics.Clear(); recentSignals.Clear(); menuObservations = 0; messages.Clear(); menuMessages.Clear(); readyMenus.Clear(); cropChats.Clear(); cropMatcher.Clear(); harvestInspections.Clear(); harvestedChats.Clear(); lastSnapshotKey = "";
        Volatile.Write(ref pendingTend, null); Volatile.Write(ref pendingRemove, null); Volatile.Write(ref pendingHarvest, null); Volatile.Write(ref pendingPlant, null); Volatile.Write(ref capturedContext, null); Volatile.Write(ref activeGardenMenu, null); snapshot = null; nextSample = default;
        lastSubmittedOption = "None recorded";
        callbackHook?.Enable(); callbackIntHook?.Enable(); plantHook?.Enable();
        recordingUntil = DateTimeOffset.UtcNow.AddMinutes(5); recording = true; exportPath = null;
    }

    private void StopRecording() { recording = false; if (!ObservingGardens && !questRecorderActive) { plantHook?.Disable(); } Volatile.Write(ref pendingTend, null); Volatile.Write(ref pendingRemove, null); Volatile.Write(ref pendingHarvest, null); Volatile.Write(ref pendingPlant, null); Volatile.Write(ref capturedContext, null); Volatile.Write(ref activeGardenMenu, null); messages.Clear(); menuMessages.Clear(); readyMenus.Clear(); cropChats.Clear(); cropMatcher.Clear(); harvestInspections.Clear(); harvestedChats.Clear(); lastSnapshotKey = ""; }

    private void Export()
    {
        if(DiagnosticExportBusy)return;
        diagnosticExportError="";exportPath=null;
        // Capture only the identity here. The next update begins the report,
        // so pressing Export never runs the entire capture in the draw loop.
        exportCapture=new(config.PairingKey,Player.ContentId);
        exportReadyBy=Environment.TickCount64+2000;
    }

    private void WriteDiagnosticExport(AutomationReport plans,object supplySnapshot)
    {
        try
        {
            var dir = Path.Combine(Pi.GetPluginConfigDirectory(), "exports");
            var capturedAt=DateTimeOffset.UtcNow;
            var reportId=Guid.NewGuid().ToString("N");
            var version=typeof(Plugin).Assembly.GetName().Version?.ToString();
            var path=Path.Combine(dir,$"equinox-test-{capturedAt:yyyyMMdd-HHmmss}Z-v{version}-{reportId}.zip");
            // Capture game-facing state now. Published record values are immutable;
            // copy collection containers before the worker serializes them.
            var snapshot=new {
                autoVentures = new { status=VentureLiveStatus, sync=ventureSyncStatus, stage=ventureRun?.Stage.ToString(),
                    action=ventureRun?.Title, target=ventureRun?.Target.Name, progress=ventureRun?.Progress,
                    returning=ventureRun?.Returning, stageStartedAt=ventureRun?.Started, deadline=ventureRun?.Deadline,
                    unlocksNeeded=ventureRun?.UnlockNeeded.ToArray(), awaitingReview=ventureRun?.ReviewHolds.ToArray(),
                    alwaysOn=ventureWatcher!="", waiting=VentureWaitStatus, task=ventureRun?.Task?.Name,
                    supply=supplySnapshot, history=ventureBook.History.Take(100).ToArray() },
                schemaVersion = 10, reportId, voyageHistory = config.VoyageHistory.TakeLast(200).ToArray(), routineStatus = RoutineStatusExport(), travelPrompts = TravelPromptExport(), shoppingJourney = new {active=shoppingTravel!=null,status=marketTravelStatus,trip=shoppingTravel}, fcAuthorization = CaptureDiagnosticState("FC authorization",CaptureFcAuthorizationDiagnostic), characterSync = CaptureDiagnosticState("character sync",ReadCharacterSyncStatus), characterLogin = CaptureDiagnosticState("login state",CaptureNativeLoginDiagnostic), followTravel = followTravelDiagnostics.ToArray(), pluginVersion = version, exportedAt = capturedAt,
                planLibrary = new { publishing = planPublisher?.Enabled == true, entries = libraryIndex.Length,
                    lastSync = libraryReceived, error = libraryError, status = libraryStatus, conflicts = libraryConflicts,
                    localPlans = config.RetrievalPresets.Count, linkedPlansAvailable = linkedPlans.Rows.Length,
                    queues = libraryIndex.Count(x => x.Kind == "queue"), linkedSelection = linkedSelected?.Label,
                    pendingSelection = linkedPending == null ? null : LinkedTarget?.Label, waiting = LinkedWaiting,
                    selectionError = LinkedTarget?.Error, linkedCollection = linkedCollectionPlans.Count },
                syncDiagnostics = new { enabled = config.SyncEnabled, paired = config.PairingKey.Length == 64, endpoint = "https://equinoxjournal.pages.dev", status = syncStatus, pending = pendingSyncRecords, eligible = readySyncRecords, held = heldSyncRecords, historicalHeld = historicalHeldSyncRecords, unsupported = unsupportedSyncRecords, acknowledgedLocal = config.SentEvents.Count, sharedProfiles = new { status=rosterStatus, failed=rosterReadFailed, receivedAt=rosterReceivedAt, inventoryStatus=sharedInventoryStatus, inventoryError=sharedInventoryError }, lastSyncReceiptAt, lastSyncBatchSize, lastSyncBatchOldest, lastSyncBatchNewest, nextAttemptAt = nextSync, inFlight = syncTask is not null },
                gardenPickerDetails=gardenPickerCaptures.ToArray(),
                artisanHandoff=CaptureDiagnosticState("Artisan handoff",ArtisanHandoffSnapshot),
                workshopMaterials=new {status=workshopStatus,quality=workshopWithdrawQuality,splitShopping=SplitShoppingReport(),split=CaptureDiagnosticState("Split group",SplitRecoveryReport),sealOrders=CaptureDiagnosticState("Workshop seal orders",WorkshopSealReport),notice=workshopPreparationNotice,preparation=workshopPreparation,
                    queue=config.WorkshopQueues.Where(q=>q.Character==Player.ContentId).Select(q=>new {q.Name,q.Character,q.World,q.House,q.MaterialBufferPercent,q.AutoFrames,items=q.Items.ToArray(),q.Completed,q.ReadyToCollect,q.PendingDeposit,q.DepositInFlight,q.PendingCollection,splitPause=SplitPauseReport(q)}).ToArray(),
                    inactive=config.SavedWorkshopQueues.Where(q=>q.Character==Player.ContentId).Select(q=>new {q.Name,q.Character,q.World,q.House,items=q.Items.ToArray(),q.Completed,q.UpgradeBatches,splitPause=SplitPauseReport(q)}).ToArray()},
                organizerStorage=CaptureDiagnosticState("organizer state",GearStorageDiagnostics),
                retainerRetriever=new { artisanConnection=retrievalArtisanConnection,artisanReadStatus=retrievalArtisanNotice,artisanReadableLists=retrievalArtisan.Length,enabled=config.EnableRetriever,state=retrievalRun.State.ToString(),status=retrievalRun.Status,mode=retrievalMode.ToString(),multiplier=retrievalMultiplier,subtractBags=retrievalSubtract,items=retrievalItems,preview=retrievalPreview,stockStatus=retrievalStockNotice, organizer=new { running=organizeRunning,stage=organizeStage,status=organizeStatus,sourceIndex=organizeSourceIndex,sourceCount=organizeSources.Length,cachedRetainers=organizeOwnerOrder.Length-organizeSources.Length,liveRefreshes=organizerReplans.ToArray(),useAssignments=config.UseRetainerAssignments.Contains(Player.ContentId),assignments=config.RetainerAssignments.GetValueOrDefault(Player.ContentId),lastTransfer=organizerLastTransfer,transfers=organizeMoves.Length,transferIndex=organizeMoveIndex,carry=organizeCarry,menu=organizePort?.InventoryStatus },inventoryCapture=retainerCaptureStatus,recordedInventories=config.OrganizerInventories.Where(x=>x.Character==Player.ContentId).Select(x=>new {retainer=x.Retainer,at=x.At,slots=x.Slots.Length}).ToArray(),inventoryMenu=retrievalPort.InventoryStatus,gil=new {running=retainerGilRunning,stage=retainerGilStage,status=retainerGilStatus,button=retainerGilButton},selectedPlan=linkedSelected?.Label ?? retrievalEditingPreset,navigation=retainerNavigation.ToArray() },
                marketSellerDiagnostics=CaptureDiagnosticState("seller state",ReadSellerDiagnosticExport),
                voyageReturnDiagnostics=new {status=PairedReturnsStatus,localRecords=config.VoyageHauls.Count,sharedRecords=pairedReturns?.Hauls.Length??0,cursor=pairedReturns?.Cursor??0,inFlight=returnsExchange!=null},
                marketSharingDiagnostics=new {projectionVersion=config.SharedRoster?.MarketProjectionVersion??0,historyStatus=marketSharedStatus,historyCursor=marketSharedHistory.Cursor,sharedRecords=marketSharedHistory.Records.Length,acknowledgedRecords=marketSharedHistory.Sent.Count,historyInFlight=marketSharedTask!=null,backgroundStatus=marketWatchNotice,backgroundInFlight=marketWatchTask!=null,backgroundCachedItems=marketWatchCache.Count},
                tradeItemShortcutDiagnostics=new {enabled=config.EnableTradeItemShortcut,actions=tradeItemShortcutActions,confirmedAdditions=tradeItemShortcutConfirmed,status=tradeItemShortcutStatus,pending=pendingTradeItemShortcut is not null,menuCleanup=tradeItemMenuCleanup is not null,awaitingOffer=tradeItemOfferWatch is not null,trace=tradeItemShortcutTrace.ToArray()},
                itemTraderDiagnostics=new {stage=itemTrade.Stage.ToString(),itemTrade.Status,itemTrade.Sending,itemTrade.Done,itemTrade.Trades,remaining=itemTrade.Remaining,offer=itemTrade.Offer,pending=itemTradePending},
                gilTraderDiagnostics=new {enabled=config.EnableGilTrader,selectedDirection=gilReceive?"Receive":"Send",requestedTotal=gilTotal,requiresParty=gilPartnerRequiresParty,stage=gilTrade.Stage.ToString(),gilTrade.Status,gilTrade.Sending,gilTrade.Total,gilTrade.Done,gilTrade.Trades,partner=gilPartnerName,world=gilPartnerWorld,trace=gilTradeDiagnostics.ToArray()},
                independentNavigation = new { manualMovement=ManualRouteReport(), search=independentSearch?.DiagnosticSnapshot()??independentLastSearchDiagnostic, independentBacktracking, blockedPoints=independentBlockedTargets.Select(FollowTravelPosition.From).ToArray(), path=independentPath?.Take(256).Select(FollowTravelPosition.From).ToArray(), travelled=independentWalkedPoints.TakeLast(64).Select(FollowTravelPosition.From).ToArray(), independentWalkStatus, independentWalkFailure, independentMoving, independentArrived, goal=FollowTravelPosition.From(independentGoal), independentTerritory, independentCharacter, independentWaypoint, independentInputReads, independentInputOverrides, independentForwardReads, independentExpiredReads, independentInactiveReads, independentNativeGateRejects, independentNativeManualReads, independentNativeExceptions, independentInputBlock, independentLastWalkFailure, independentPositionChanged, independentLastRoutePoints, independentLastExpanded, independentPlanningSeconds, independentNavigationRun, routePoints=independentPath?.Length??0, independentReplans, expanded=independentSearch?.Expanded??0, independentSince, independentProgressAt },
                independentQuestState = new { independentQuestRun, independentQuestId, independentSequence, independentStep, independentStepSent, independentScene, independentSceneSeen, independentStepSince, independentActionAt, source=independentBook?.Revision, imported=independentBook?.Routes.Count??0, independentQuestBookError },
                questToolsDiagnostics = new { questToolsStatus, ownedQuest=independentQuestId, recording=questRecorderActive, observations=questRecorded.Count, recorderStatus=questRecorderStatus, accountRunning=eventAccountActive, accountStatus=eventAccountStatus, accountStage=eventAccountStage, accountIndex=eventAccountIndex, accountCount=eventAccountCharacters.Length, completed=eventAccountCompleted, skipped=eventAccountSkipped },
                helperDiagnostics = new { character=Player.CharacterName, enabled=config.EnableFollowThem, armed=followSession.Armed, target=config.FollowThem.TargetName, questPermission=helperPermission.Quest, paused=HelperPaused, questPaused=helperPermission.QuestPaused, shareQuest=config.FollowThem.ShareQuestActions, stopOnMovement=config.FollowThem.StopOnMovement, followStatus, helperError, helperLastIssue, observedQuest=helperObservedQuest, followers=helperFollowers.Select(f=>new {f.Name,f.Status,f.Quest,f.QuestPaused,f.Control,f.Updated}).ToArray() },
                eventExchangeDiagnostics=CaptureDiagnosticState("exchange state",HelperExchangeDiagnostic),
                lotteryDiagnostics = lotteryDiagnostic,
                lotteryRefundDiagnostics = lotteryRefundDiagnostic,
                companyProfileDiagnostics = new { latest = companyProfileDiagnostic, history = companyProfileHistory.ToArray(), status = discoveryStatus },
                automationPauses = new { WorkflowPauses.Active, artisan=artisanPause!=null, artisanStatus, artisanMode=artisanPause?.Task.ToString(), yesAlready=WorkflowPauses.DialogueHeld, WorkflowPauses.DialogueError, autoRetainer=sellerAutoRetainerPause.Held, sellerAutoRetainerPause.PreviouslySuppressed, sellerAutoRetainerPause.RestorePending, sellerAutoRetainerPause.Status },
                itemDelivery = new { collectionReview, collectionAttempt, chestTiming=collectionChestTimings.Snapshot(DateTimeOffset.UtcNow), status=deliveryNotice, running=deliveryRun.Length>0, pendingRecipient=menuDelivery?.Target, joining=roundAction, selectedLeg=activeRoundLeg, lastContact=deliveryLastContact, sessions=deliverySessions.Where(s=>s.Id==deliveryRun||s.Id==menuDelivery?.Session||s.Id==roundBoard).Select(s=>new{s.Status,s.Index,s.Reason,clients=s.Members.Count,legs=s.Plan.Legs.Length}).ToArray() },
                growingAdventure = new { selected=adventureSelected, automaticBoard=gardenTendBoard, currentCharacter=CurrentSharedCharacter()?.Id, eligibleCharacters=gardenAdventureCharacters.ToArray(), status=gardenTendStatus, scheduler=ReadGardenAdventureDiagnostics(), fresh=adventureFresh, fetched=adventureFetched, boards=adventureBoards.ToArray() },
                keyboundRewards = new { balance=keyboundMgc, capacity=keyboundMgcLimit, beforeRound=keyboundRoundMgc, balanceChange=keyboundLastMgcChange, results=keyboundLastResults },
                keyboundRunHistory = CaptureDiagnosticState("keybound history",KeyboundRunDiagnosticSnapshot),
                keyboundBuyer = new { useAfterBuying=keyboundBuyAndUse, usingRewards=keyboundUsingRewards, useItem=keyboundUsePending?.Name, unlocked=keyboundUsed, skippedUse=keyboundUseSkipped, running=keyboundBuying, status=keyboundBuyStatus, shop=keyboundBuyShop, item=keyboundBuyItem?.Name, submitted=keyboundBuyIntent?.Submitted, equipmentAccepted=keyboundBuyIntent?.EquipmentAccepted, remaining=keyboundBuyRemaining.Count, missing=keyboundMissingPlan, held=keyboundHeldRewards.ToArray(), confirmation=keyboundConfirmationDiagnostic, requestedTab=keyboundRequestedTab, previousRows=keyboundPreviousRows, rows=keyboundRowFingerprint },
                activityKeepAlive = new { status=activityStatus, lastPulse=activityLastPulse, pulses=activityPulseCount, followerOption=config.FollowAntiAfk, following=followSession.Armed, eventOption=keyboundAntiAfk, eventRunning=keyboundEnabled, territory=Client.TerritoryType },
                keyboundTyping = new { enabled=keyboundEnabled, available=config.EnableKeyboundBrawler, status=keyboundStatus, word=keyboundWord, sent=keyboundSent, expected=keyboundExpected, awaiting=keyboundAwaiting, clearing=keyboundClearing, recalling=keyboundRecalling },
                mode = "local-diagnostics", gardeningConfirmed = false, windowSizing=new {mode=config.WindowSizeLock,windowSizesLocked,resizeDrags,lastResizeWindow,lastResizeAt}, performance = CapturePerformanceReport(),
                houseObservations = config.Houses.ToArray(), confirmedTending = config.Tending.ToArray(), confirmedPlanting = config.Planting.ToArray(), observedDetailsTotal=config.Discoveries.Count, observedDetails = config.Discoveries.TakeLast(1500).ToArray(),
                sharedStorage=new { paging=config.SharedRoster?.ItemStoragePaging, partialInventory=config.SharedRoster?.ItemLocationsTruncated,
                    locations=config.SharedRoster?.ItemLocations?.Length, stock=config.SharedRoster?.FleetStock, lastInventoryApplied, config.SyncCollections }, diagnostics=diagnostics.ToArray()
            };
            diagnosticExportTask=DiagnosticExportWriter.Start(path,snapshot,json,errorJournal.Snapshot,gardenMessageJournal.Snapshot,plans);
        }
        catch (Exception ex) { exportPath = null; diagnosticExportError="Export failed ("+ex.GetType().Name+"). Try again or open the logs folder."; errorJournal.Record("plugin", "Equinox export failed", exceptionType: ex.GetType().Name); Log.Error(ex, "Equinox export failed"); }
    }

    private void PollDiagnosticExport()
    {
        if(diagnosticExportTask is not {IsCompleted:true} task)return;
        var result=task.GetAwaiter().GetResult();diagnosticExportTask=null;
        exportPath=result.Path;diagnosticExportError=result.Error is null?"":"Export failed ("+result.Error+"). Try again or open the logs folder.";
    }

    private void DrawCore()
    {
        using var drawWatch=callbackMonitor.Begin(true);
        var cutscene=HelperInCutscene();
        HideDisabledOptionalWindows();
        if(cutscene) PauseShortcuts(); else UpdateShortcuts();
        mainWindow.IsOpen = visible;
        escapePopupWasOpen=ImGui.IsPopupOpen("",ImGuiPopupFlags.AnyPopupId|ImGuiPopupFlags.AnyPopupLevel);
        var escapeDown=Keys[Dalamud.Game.ClientState.Keys.VirtualKey.ESCAPE];
        escapeRequested=!cutscene && escapeDown && !escapeWasDown;
        escapeWasDown=escapeDown;
        if(!cutscene) HandleSellerEscape();
        var work=CurrentIndicatorWork();
        windowSizesLocked=WindowSizePolicy.Locked(config.WindowSizeLock,
            work is {Waiting:false} || workshopCycle!=null || ventureRequest!=null);
        var perf = System.Diagnostics.Stopwatch.GetTimestamp();
        using (new EquinoxAppearance(GoddessAppearance))
        {
            DrawSizedWindows(windows);
            DrawEmoteBar();
            DrawLoginTravelPicker();
            DrawVoyageSide();
            MeasureWork("Overlay: nearby travel",DrawNearbyTravelMenu);
            MeasureWork("Overlay: travel suggestions",DrawTravelCommandSuggestions);
            MeasureWork("Overlay: seller toolbar",DrawSellerToolbar);
            MeasureWork("Overlay: GC requests",DrawGcRequestToolbar);
            MeasureWork("Overlay: saddlebag duplicates",DrawSaddlebagDuplicateButton);
            DrawDuplicateExclusionsWindow();
            MeasureWork("Overlay: market item hover",DrawMarketNativeHover);
            MeasureWork("Overlay: item popup",DrawPluginItemPopup);
        }
        // The actual welcome always wears Goddess blue; other windows use the saved choice.
        using (new EquinoxAppearance(true)) DrawSizedWindows(welcomeWindows);
        TrackPerformance("window drawing", perf);
        perf = System.Diagnostics.Stopwatch.GetTimestamp();
        visible = mainWindow.IsOpen;
        var overlayStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        DrawFloatingLaunchers();
        RecordPerformanceElapsed("Overlay: floating icons", overlayStarted);
        overlayStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        DrawPlantingMarkers();
        RecordPerformanceElapsed("Overlay: garden markers", overlayStarted);
        overlayStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        DrawCofferMarkers();
        RecordPerformanceElapsed("Overlay: coffer markers", overlayStarted);
        overlayStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        DrawHelperControls();
        RecordPerformanceElapsed("Overlay: helper controls", overlayStarted);
        overlayStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        DrawAccountCelebration();
        RecordPerformanceElapsed("Overlay: celebration", overlayStarted);
        overlayStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        DrawWorkIndicator(work);
        RecordPerformanceElapsed("Overlay: loading icon", overlayStarted);
        TrackPerformance("overlays", perf);
        if (!visible) showSavedPairingKey = false;
    }

    private void DrawContents()
    {
        RememberItemMenuWindow();
        if (GoddessAppearance) { DrawGoddessCompanion(); return; }
        if(configurationError.Length>0)ImGui.TextWrapped(configurationError);
        if (ImGui.BeginTable("companion-header", 2, ImGuiTableFlags.SizingStretchProp))
        {
        var shortcutSize = ImGui.GetFontSize() * 2.1f;
        var houseShortcuts=CurrentHouseShortcuts();
        ImGui.TableSetupColumn("Status",ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Shortcuts", ImGuiTableColumnFlags.WidthFixed, shortcutSize*Math.Max(3,houseShortcuts.Length+1)+ImGui.GetStyle().ItemSpacing.X*Math.Max(2,houseShortcuts.Length));
        ImGui.TableNextColumn();
        var icon = Textures.GetFromFile(System.IO.Path.Combine(Pi.AssemblyLocation.DirectoryName!, "icon.png")).GetWrapOrDefault();
        if (icon is not null) { ImGui.Image(icon.Handle, new Vector2(40, 40)); ImGui.SameLine(); }
            ImGui.BeginGroup();
            ImGui.TextDisabled($"Equinox Companion v{typeof(Plugin).Assembly.GetName().Version}");
            DrawSharedStatus();
            ImGui.EndGroup();
        ImGui.TableNextColumn();
        var shortcutPitch=shortcutSize+ImGui.GetStyle().ItemSpacing.X;
        var shortcutStart=ImGui.GetCursorPosX();
        ImGui.SetCursorPosX(shortcutStart+Math.Max(0,2-houseShortcuts.Length)*shortcutPitch);
        foreach(var house in houseShortcuts){DrawHouseShortcut(house,shortcutSize);ImGui.SameLine();}
        var fashionX=ImGui.GetCursorPosX();
        DrawHeaderShortcut(true, shortcutSize);
        var secondRowY=ImGui.GetCursorPosY();
        ImGui.SetCursorPosX(fashionX);ImGui.SetCursorPosY(secondRowY);DrawHeaderShortcut(false, shortcutSize);
        ImGui.EndTable();
        }
            if(ImGui.BeginChild("CompanionContent",new Vector2(0,-(Math.Max(32,ImGui.GetFrameHeight())+ImGui.GetStyle().ItemSpacing.Y)),false))
                DrawOrderedTabs();
            ImGui.EndChild();
            DrawWindowLauncher();
    }

    private void DrawConnection()
    {
        ImGui.TextUnformatted("Website connection");
        DrawSavedPairingKey();
                SettingsHelp("Use the same existing pairing key on both installations to share this Journal.",false);
                ImGui.InputText("Pairing key", ref pairingInput, 128, ImGuiInputTextFlags.Password);
                if (ImGui.Button("Save pairing key") && syncTask is null)
                {
                    var key = pairingInput.Trim();
                    if (key.Length == 64 && key.All(c => char.IsAsciiHexDigit(c)))
                    {
                        var changed = !string.Equals(config.PairingKey, key, StringComparison.OrdinalIgnoreCase);
                        config.PairingKey = key.ToLowerInvariant(); showSavedPairingKey = false;
                        if (changed) { config.SharedRoster = null; config.SentEvents.Clear(); RestoreMarketShopping(); }
                        nextRosterRead = default; pairingInput = ""; nextSync = default;
                        SaveConfiguration();
                        syncStatus = changed ? "Paired. Enable sync to send saved entries and tending." : "Existing key kept. Retrying sync without resending acknowledged records.";
                    }
                    else syncStatus = "Paste the 64-character key from Game connection.";
                }
                ImGui.TextWrapped(syncStatus);
                ImGui.TextWrapped(SyncQueueStatus);
                DrawCharacterSyncStatus();
                if (SyncValidation.ActionableHeld(heldSyncRecords,historicalHeldSyncRecords)>0) ImGui.TextWrapped($"{SyncValidation.ActionableHeld(heldSyncRecords,historicalHeldSyncRecords)} incomplete observation(s) need review in Diagnostics. Valid actions continue uploading.");
                if(historicalHeldSyncRecords>0)ImGui.TextDisabled($"{historicalHeldSyncRecords} historical FC/placard captures retained in Diagnostics.");
                SettingsHelp("Sends character and job details, confirmed owned-estate and FC details, property addresses, planting and tending records, and entry times. Pairing key is saved on this PC and is never included in test exports. Characters match automatically by name and home server. Unmatched houses and patches need linking once.",false);
    }

    private void DrawDiagnosticsTracking()
    {
            if(ImGui.Button("Testing checklist"))OpenTesting();
            ImGui.TextWrapped($"Tracking diagnostics · Companion {typeof(Plugin).Assembly.GetName().Version}");
            ImGui.TextWrapped(syncStatus);
            ImGui.TextWrapped(SyncQueueStatus);
            if(historicalHeldSyncRecords>0)ImGui.TextWrapped($"{historicalHeldSyncRecords} historical FC/placard captures contain the game's placeholder FC ID and are at least seven days old. Kept locally for investigation; they are not sent or marked as uploaded, and do not block new actions.");
            if(ImGui.CollapsingHeader("Garden item markers"))DrawGardenPickerDiagnostics();
            ImGui.TextWrapped(status);
            ImGui.TextWrapped(discoveryStatus);
            ImGui.TextWrapped(cropChatStatus);
            ImGui.TextWrapped($"Gardening guide CPU draw: {gardenDrawLastMs:F2} ms · session peak {gardenDrawPeakMs:F2} ms (not total game frame time).");
            if(ImGui.SmallButton("Reset garden draw peak"))gardenDrawPeakMs=0;
            ImGui.TextWrapped($"Submarines CPU draw: {submarineDrawLastMs:F2} ms · peak {submarineDrawPeakMs:F2} ms. Last data rebuild: {submarineIndexLastMs:F2} ms · {submarineIndexBuilds} rebuilds.");
            if(ImGui.SmallButton("Reset submarine draw peak"))submarineDrawPeakMs=0;
            ImGui.TextWrapped($"Saved planting records: {config.Planting.Count}. Plant observer: {(plantHook is null ? "unavailable" : "ready")}");
            if (ImGui.CollapsingHeader("Recent observed house visits · latest 50"))
            {
                SettingsHelp("Touched means entered inside. Times are local. Houses listed here are observed visits, not an ownership roster.",false);
                if (currentAddress is not null && Player.IsLoaded && !config.Houses.Any(h => h.Actor.ContentId == Player.ContentId.ToString(CultureInfo.InvariantCulture) && h.Address.HouseId == currentAddress.HouseId))
                    SettingsHelp("Current property: no entry recorded for this character yet.",false);
                foreach (var house in config.Houses.GroupBy(h => (h.Actor.ContentId, h.Address.HouseId)).OrderByDescending(g => g.Max(h => h.ObservedAt)).Take(50))
                {
                    var last = house.OrderByDescending(h => h.ObservedAt).First();
                    var entry = house.Where(h => h.Kind == "house.entered").OrderByDescending(h => h.ObservedAt).FirstOrDefault();
                    var a = WithAddressNames(last.Address);
                    ImGui.TextWrapped($"{last.Actor.Name} · {a.WorldName ?? a.WorldId.ToString()} · {a.DistrictName ?? a.TerritoryTypeId.ToString()} · W{a.Ward} P{a.Plot} · Room {a.Room}");
                    ImGui.TextWrapped(entry is null ? $"Observed inside {DisplayTime.Local(last.ObservedAt)}; entry time unknown" : $"Touched: {DisplayTime.Local(entry.ObservedAt)}");
                }
                SettingsHelp("No recorded entry means unknown. Entry observations do not confirm a demolition timer reset.",false);
            }
            if (ImGui.CollapsingHeader("Detected character and estate details"))
            {
                var own = config.Discoveries.Where(x => x.Actor.ContentId == Player.ContentId.ToString(CultureInfo.InvariantCulture));
                var details = own.LastOrDefault(x => x.Kind == "character.updated");
                if (details?.Character is { } ch) ImGui.TextWrapped($"{details.Actor.Name} · {details.Actor.HomeWorldName} · {ch.JobName} Lv. {ch.Level} · highest combat level {ch.HighestBattleLevel}");
                foreach (var h in own.Where(x => x.Kind == "house.discovered").GroupBy(x => x.Address!.HouseId).Select(g => g.Last()))
                    ImGui.TextWrapped($"{h.House!.Type} · {h.House.EstateName} · {h.House.FreeCompany?.Name} · {h.House.Size} · W{h.Address!.Ward} P{h.Address.Plot}");
                SettingsHelp("Open your estate placard to read its name and size. Open the FC member list with your character visible if FC details are missing. Only confirmed owned estate addresses are discovered.",false);
            }
            ImGui.Separator();
            if (ImGui.CollapsingHeader("Garden tracking details"))
            {
            ImGui.TextDisabled("Garden tracking controls: Settings > Tracking.");
            SettingsHelp("English garden menus supported. Confirmed tending is saved per house, patch and bed. Website matching preserves existing batches. Planting records include the selected seed and soil plus a successful game response. Confirmed Remove Crop responses clear the exact observed bed. Harvest Crop plus the matching crop reward clears that numbered bed automatically. Cancelled or failed harvests never clear a bed. If a response cannot be matched, reopening its empty menu confirms it.",false);
            ImGui.TextWrapped($"Saved tending records: {config.Tending.Count} (latest 10,000 retained)");
            foreach (var tend in config.Tending.TakeLast(6).Reverse())
                ImGui.TextWrapped($"{DisplayTime.Local(tend.ConfirmedAt)} · {tend.Actor.Name} · W{tend.Address.Ward} P{tend.Address.Plot} · Patch {tend.Patch}, bed {tend.Bed}: tended");
            ImGui.Separator();
            }
            ImGui.Separator();
            if(recording||ImGui.CollapsingHeader("Diagnostic recording"))
            {
            SettingsHelp("Record the action that is failing, then use Export diagnostics below. Normal tracking does not need a recording. Saved gardens and house visits are preserved.",false);
            SettingsHelp("Recent garden system messages and menus are kept locally while garden tracking is enabled, including outside the five-minute test. Export diagnostics includes this bounded history for crop/growth checks. It is not sent through pairing.",false);
            if(gardenMessageJournal.WriteFailure is {} historyError)ImGui.TextWrapped(historyError);
            if (!recording)
            {
                if (ImGui.Button("Start 5-minute diagnostic recording") && Player.IsLoaded && !faulted) StartRecording();
            }
            else
            {
                ImGui.Text($"Recording · {Math.Max(0, (int)(recordingUntil - DateTimeOffset.UtcNow).TotalSeconds)}s remaining");
                if (ImGui.Button("Stop recording")) StopRecording();
            }
            ImGui.Text($"Diagnostic records: {diagnostics.Count}/2000 · Menu observations: {menuObservations}");
            if (snapshot is not null)
            {
                ImGui.TextWrapped($"Target: {snapshot.TargetName ?? "none"} · furniture index: {snapshot.FurnitureIndex?.ToString() ?? "unknown"}");
                ImGui.TextWrapped($"Planting menu: {snapshot.PlantingMenuOpen} · item IDs: {string.Join(", ", snapshot.SelectedItemIds)}");
            }
            ImGui.TextWrapped($"Action observer: {callbackStatus}");
            ImGui.TextWrapped($"Last submitted option (unverified): {lastSubmittedOption}");
            foreach (var signal in recentSignals) ImGui.TextWrapped(signal);
            SettingsHelp("Recording includes garden menu labels and target details. Exports remain local until you share them.",false);
            }
    }

    public void Dispose()
    {
        callbackMonitor?.Dispose();
        RememberWorkshopBatch();
        StopCollectionWork();
        StopVentures("Companion closing.",true);
        if(ventureDirty)SaveConfiguration();
        if(ventureCommandLong)Commands.RemoveHandler("/ventures");
        if(ventureCommandShort)Commands.RemoveHandler("/venture");
        RestoreArtisan(DateTimeOffset.UtcNow,shutdown:true);
        WorkflowPauses.Shutdown(DateTimeOffset.UtcNow);
        PauseFleetDialogue(false);
        roadAtlasStop.Cancel();
        surfaceBuildCancellation?.Cancel();
        surfaceBuildCancellation?.Dispose();
        SetGardenDialoguePause(false);
        StopCelebrationCheck();
        DisposeQuestTools();
        itemDeliveryClient.Dispose();
        DisposeEquinoxMarket();
        if (titleLoginProbe.Active) StopTitleLoginCheck("Login check stopped because Companion is unloading.");
        DisposeMaintenanceNotices();
        CancelMarketShopping();
        catalogueQuests?.Dispose(); catalogueHair?.Dispose();
        var keepCoffersEnabled = config.EnableCofferMarkers;
        SetCofferMarkers(false);
        config.EnableCofferMarkers = keepCoffersEnabled;
        cofferHook?.Dispose();
        StopFollowThem();
        followBar?.Remove();
        followPortalHook?.Dispose();
        followTeleportHook?.Dispose();
        followWorldCommandHook?.Dispose();
        EndNativeFollowStop();followBackDownHook?.Dispose();followBackPressedHook?.Dispose();
        friendEstateHook?.Dispose();
        FollowAddonLifecycle.UnregisterListener(ObserveFriendEstateRow);
        FollowAddonLifecycle.UnregisterListener(ObserveHelperTalk);
        FollowAddonLifecycle.UnregisterListener(ObserveHelperDutyChoice);
        EndHelperNativeEscape();helperEscapeDownHook?.Dispose();helperEscapePressedHook?.Dispose();ReleaseHelperTextAdvance();helperSceneHook?.Dispose();
        helperRelay.Dispose();
        portalRelay.Dispose();
        quickLootBarEntry?.Remove();
        StopVoyageReturns();
        sync.Dispose();
        upgradeHttp.Dispose();
        StopRecording();
        callbackHook?.Disable();
        callbackHook?.Dispose();
        callbackIntHook?.Disable();
        callbackIntHook?.Dispose();
        plantHook?.Disable(); plantHook?.Dispose();
        signboardHook?.Disable(); signboardHook?.Dispose();
        fashionHook?.Disable(); fashionHook?.Dispose();
        Chat.LogMessage -= OnLog;
        Chat.ChatMessage -= OnGardenChat;
        QuickLootToasts.ErrorToast -= OnWorkflowErrorToast;
        foreach (var menuEvent in MenuEvents) Addons.UnregisterListener(menuEvent, GardenMenus, OnGardenMenu);
        WorkshopInventory.InventoryChangedRaw -= WorkshopInventoryChanged;
        Framework.Update -= Update;
        Framework.Update -= UpdateKeyboundRewards;
        Framework.Update -= UpdateKeybound;
        Framework.Update -= UpdateActivityKeepAlive;
        StopKeybound();
        Client.Login -= OnGardenNoticeLogin;
        DisposeLottery();Addons.UnregisterListener(ObserveSaddleAddon);
        Client.Login -= ResetMaintenanceLogin;
        Client.Logout -= maintenanceLogout;
        Client.TerritoryChanged -= OnCofferTerritoryChanged;
        Pi.UiBuilder.Draw -= Draw;
        DisposeMarketSearch();
        DisposeTradeItemShortcut();
        DisposeRetriever();
        DisposeGilTrader();
        DisposeBidSearch();
        DisposeKeybound();
        DisposeAdventures();
        DisposeTesting();
        windows.RemoveAllWindows();
        welcomeWindows.RemoveAllWindows();
        fashionWindow.Dispose();
        Pi.UiBuilder.OpenMainUi -= Open;
        Pi.UiBuilder.OpenConfigUi -= OpenSettings;
        ContextMenu.OnMenuOpened -= OnItemSearchMenu;
        if(itemSearchCommandRegistered)Commands.RemoveHandler("/doihaveit");
        DisposeCameraCommand();
        if (submarineCommandRegistered) Commands.RemoveHandler("/submarine");
        if (pluralSubmarineCommandRegistered) Commands.RemoveHandler("/submarines");
        if (shortSubmarineCommandRegistered) Commands.RemoveHandler("/sub");
        Commands.RemoveHandler("/emotebar");
        Commands.RemoveHandler("/equinox");
        if(travelCommandRegistered)Commands.RemoveHandler("/eqtravel");
        if(shortTravelCommandRegistered)Commands.RemoveHandler("/et");
        if(shortWorldTravelCommandRegistered)Commands.RemoveHandler("/etw");
        nativeWorldTrip=null;nativeAethernetTrip=null;nativeHousingTrip=null;nativeGardenMove=null;Addons.UnregisterListener(RecordTravelUiEvent);Addons.UnregisterListener(OnMapAethernetInput);
        if (fashionCommandRegistered) Commands.RemoveHandler("/fashionr");
        if (gardeningCommandRegistered) Commands.RemoveHandler("/gardening");
        if (plantingCommandRegistered) Commands.RemoveHandler("/planting");
        Chat.RemoveChatLinkHandler(10513);
        FlushConfiguration();
    }
}








