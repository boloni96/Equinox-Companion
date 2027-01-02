using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.ClientState.Objects.Enums;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private enum FleetStep
    {
        Restock,
        Register,
        UpgradeBridge,
        RotateParts,
        Recover,
        Workshop,
        Panel,
        Select,
        Vessel,
        Result,
        Repair,
        RepairPrompt,
        RepairReceipt,
        RepairClosing,
        PreviousLog,
        Collected,
        Route,
        Confirm,
        Receipt,
        Closing
    }

    private sealed class FleetRun(ulong owner, string fc, string? only)
    {
        public readonly ulong Owner = owner;
        public readonly string Fc = fc;
        public readonly string? Only = only;
        public readonly RoutineEstimate Clock=new(DateTimeOffset.UtcNow);
        public int RoundSize;
        public string TimingHold="";
        public bool WorkshopStartPending;
        public readonly QuestMovementPause MovementPause=new();
        public FleetStep Step = FleetStep.Workshop;
        public readonly HashSet<string> Collected = new();
        public readonly HashSet<string> Attempted = new();
        public readonly HashSet<string> WeeklyNames=new(),WeeklyReports=new();
        public readonly HashSet<string> UpgradeChecked=new(),UpgradeScanned=new(),Upgraded=new();
        public UpgradeVisit? Upgrades;
        public ChestStack[]? PartSources;
        public PartProbe? Probe;
        public readonly JobRun Jobs=new();
        public readonly SubmarinePartReturns Removed=new();
        public SpareTransfer? SpareTrip;
        public bool BorrowedForProposal;
        public int SpareFailed;
        public readonly Dictionary<int,ushort[]> MissingSparePairs=[];
        public bool BackToRoster,ExchangePicker,ExchangeClosing;
        public int ExchangeSent=-1;
        public VoyageExchange? ProposedExchange;
        public string Vessel = "", Order = "";
        public uint[] Points = [];
        public int Point, Sent;
        public bool RoutePrepared, HadSkippedVessel, FromOpenRoute;
        public DateTimeOffset DepartureSent;
        public uint DepartureTerritory;
        public DateTimeOffset? MenusClosedSince;
        public string RouteSummary = "";
        public SubmarineVoyagePolicy.DiscoveryMove? Discovery;
        public uint[] DiscoveryPlan=[];
        public string DiscoveryNotice="";
        public readonly HashSet<string> DiscoveryNotices=[];
        public int VesselSlot, RepairSlot;
        public long ReportReturn;
        public string LootReceipt="";
        public HashSet<string> BeforeRegistration = [];
        public bool RegistrationDenied;
        public RegistrationPickup? RegistrationTrip;
        public readonly HashSet<int> RegistrationChestChecks=[];
        public bool RegistrationBlocked, PartPickerRequested, PartChoiceSent, RegistrationSubmitted, RegistrationConfirmed;
        public int RegistrationPart, RegistrationCost;
        public int BridgeCost, UnkiuBefore;
        public long BridgeRegistration;
        public bool BridgePicker, BridgeSent, BridgeClosing;
        public readonly HashSet<string> NewVessels=[];
        public Dictionary<uint,int> RestockGoals = [];
        public HashSet<uint> RestockUnavailable = [];
        public bool Depositing,SupplyPlanned,FinalDeposit,ChestPhaseComplete;
        public Dictionary<uint,int>? PendingSupplies;
        public DateTimeOffset CollectionSent;
        public RetrievalQuality DepositQuality;
        public HashSet<string> DepositAttempts = [];
        public Dictionary<uint,int> Incoming = [], BeforeCollection = [];
        public bool RestockStarted, RestockOpened;
        public uint RepairItem, RepairCost;
        public DateTimeOffset RepairRetryAt;
        public string RepairConfirmation = "", RepairComponent = "", LastRepairPrompt = "";
        public bool RepairWindowOwned, RepairRejected;
        public string? FinishAfterRecovery;
        public string LastDistance = "";
        public DateTimeOffset Deadline = DateTimeOffset.UtcNow.AddMinutes(6);
    }

    // Deep-sea Site IDs are stable across languages. Presets have their own
    // order keys so that a custom plan with the same title still round-trips.
    private static readonly Dictionary<string,uint[]> PopularVoyagePlans = new()
    {
        // Common route names and sector IDs from SubmarineTracker/Data/Voyage.cs.
        ["Fight Club · OJ"] = [15,10],
        ["Fight Club · JORZ"] = [10,15,18,26],
        ["Fight Club · MROJZ"] = [13,18,15,10,26],
        ["Fight Club · JOZ"] = [10,15,26],
        ["Fight Club · MOJ"] = [13,15,10],
        ["Fight Club · MROJ"] = [13,18,15,10],
        ["Fight Club · MOJZ"] = [13,15,10,26],
        ["CryPTO · AB"] = [32,33],
        ["CryPTO · BACD"] = [33,32,34,35],
        ["CryPTO · BACMN"] = [33,32,34,44,45],
        ["Infi · BACMQ"] = [33,32,34,44,48],
        ["Sea of Jade unlock · The Slipped Anchor"] = [49],
    };

    private IEnumerable<string> VoyageOptions() =>
        new[] { "Off", "Redeploy", "Level up", "Level up + unlock", SubmarineProgression.Best }
            .Concat(PopularVoyagePlans.Keys.Select(k => "Preset · " + k))
            .Concat(config.VoyagePlans.Keys.Order().Select(k => "Plan · " + k));

    private uint[] ResolveVoyagePlan(string mode) =>
        mode.StartsWith("Preset · ", StringComparison.Ordinal) ? PopularVoyagePlans.GetValueOrDefault(mode["Preset · ".Length..]) ?? [] :
        mode.StartsWith("Plan · ", StringComparison.Ordinal) ? config.VoyagePlans.GetValueOrDefault(mode["Plan · ".Length..]) ?? [] : [];

    private SubmarineVoyagePolicy.DiscoveryMove? LiveDiscovery(uint[] saved,int rank,int speed,int range)
    {
        var sheet=DataManager.GetExcelSheet<SubmarineExploration>();
        (uint Map,int Rank) Info(uint id)=>sheet.TryGetRow(id,out var s) && !s.StartingPoint && s.ExpReward>0?
            (s.Map.RowId,s.RankReq):(0u,0);
        return SubmarineVoyagePolicy.NextDiscovery(saved,rank,HousingManager.IsSubmarineExplorationUnlocked,Info,
            id=>OrderFleetRoute([id],speed,range).Length==1);
    }

    private string DiscoveryNotice(string mode,uint[] saved,SubmarineVoyagePolicy.DiscoveryMove move,int rank)
    {
        string missing=string.Join(", ",saved.Where(id=>!HousingManager.IsSubmarineExplorationUnlocked((byte)id))
            .Select(id=>Sector(id).Location.ToString()));
        string next=rank<move.NeedRank?$"Leveling to R{move.NeedRank} before exploring {LootPlace(move.Stop)}":
            $"Exploring {LootPlace(move.Stop)} to unlock {LootPlace(move.Child)}";
        return $"Plan unreachable · {mode} · {Sector(move.Target).Map.Value.Name} {missing} locked. {next}. The saved route resumes when unlocked.";
    }

    private HashSet<string>? fleetDialoguePause;
    private void PauseFleetDialogue(bool pause) =>
        SetYesAlreadyPause(ref fleetDialoguePause, "EquinoxCompanion.Submarines", pause);

    private FleetRun? fleetRun;
    private DateTimeOffset fleetNext;
    private string fleetMessage = "", planName = "";
    private List<uint> planPoints = [];
    private uint planMap = 1;
    private string Order(string fc, string vessel) => config.VoyageOrders.GetValueOrDefault(fc + "/" + vessel, "Off");
    private static string BestOrderLabel(string forecast)=>forecast==SubmarineProgression.Best?
        "BEST · Auto gil/day":"BEST · "+forecast.Replace("Preset · Fight Club · ","")+" · Auto gil/day";

    private static void HoverBestOrder()
    {
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Automatically chooses the highest estimated gross gil/day after collecting each voyage. Uses actual rank, equipped parts, unlocked sectors, range, T3, optimal retrieval and favor. Skips when no route qualifies. An active FC strategy takes priority over saved voyages.");
    }

    private void DrawVoyageOrder(string fc, string vessel, bool compact=false)
    {
        var mode = Order(fc, vessel);
        ImGui.PushID(fc + "/" + vessel);
        var tracked=mode==SubmarineProgression.Best;
        string preview=compact ? mode.Replace("Preset · Fight Club · ","") :
            tracked && Handoff(fc)!=null ? "BEST · Saved" :
            tracked ? BestOrderLabel(RecordedOrder(fc,vessel,mode)) : mode;
        if (ImGui.BeginCombo(compact?"##saved-voyage":"Voyage", preview))
        {
            var selected=GetFleetView() is {} view ? RosterSubs(view).FirstOrDefault(s=>s.Row.Fc==fc && s.Row.Name==vessel) : null;
            GilPlan[] plans=[];
            if(selected!=null && selected.Row.Rank>0 && DataManager.GetExcelSheet<SubmarineRank>().TryGetRow((uint)selected.Row.Rank,out var level)){
                plans=RankGilPlans(level,fc,selected.Parts);
                ImGui.TextDisabled($"R{selected.Row.Rank} · {SubmarineProgression.Code(selected.Parts)} equipped · estimated gil/day");
                if(plans[0].Daily==0)ImGui.TextDisabled("No full-rate estimate · requirements below");
            }
            var winner=BestGilOrder(plans);
            var recommended=plans.FirstOrDefault(p=>p.Mode==winner);
            var ordered=VoyageOptions().ToArray();
            var options=ordered.TakeWhile(o=>o!=SubmarineProgression.Best).Append(SubmarineProgression.Best)
                .Concat(plans.Select(p=>p.Mode)).Concat(ordered.SkipWhile(o=>o!=SubmarineProgression.Best).Skip(1)
                    .Where(o=>plans.All(p=>p.Mode!=o)));
            foreach (var option in options)
            {
                var plan=plans.FirstOrDefault(p=>p.Mode==option);
                bool dynamicOrder=option==SubmarineProgression.Best;
                var label=dynamicOrder ? "BEST · "+(recommended?.Summary??"Auto gil/day · verify build and unlocks") :
                    plan==null ? option : "Fight Club · "+plan.Summary+(plan.Known?"":" · verify unlocks");
                var picked = ImGui.Selectable(label+"###voyage-"+option, mode == option);
                if(dynamicOrder)HoverBestOrder();
                else HoverVoyageLoot(ResolveVoyagePlan(option));
                if (picked)
                {
                    config.VoyageOrders[fc + "/" + vessel] = option;
                    VoyageEdited();
                }
            }
            ImGui.EndCombo();
        }

        if(tracked)HoverBestOrder();
        else HoverVoyageLoot(ResolveVoyagePlan(mode));
        if(mode.StartsWith(CustomPlanPrefix,StringComparison.Ordinal) && CustomTargets(mode) is {Count:>0} targets)
            DrawFarmingTargets(targets);
        ImGui.PopID();
    }

    private void DrawFleetStart()
    {
        DrawFleetStartButtons(personWide: false);
        DrawFleetDetails(personWide: false);
    }

    private void DrawFleetStartButtons(bool personWide)
    {
        if (VoyagesPaired && voyageSharingStatus.Length > 0 && (!personWide || voyageSharingStatus!=VoyageSyncSuccess))
            ImGui.TextWrapped(voyageSharingStatus);
        if (fleetRun == null && fleetTour == null && voyageStart == null)
        {
            if (ImGui.Button(personWide ? "Start Auto Submarines" : "Run enabled submarines"))
            {
                if (personWide)
                {
                    var scope = CurrentCharacterSwitchScope(ReadCharacterLoginMode(true), true);
                    var person = config.SharedRoster?.People.FirstOrDefault(p => p.Id == scope.PersonId);
                    if (person == null) fleetMessage = "Open the character list so Companion can identify this login.";
                    else WithPairedVoyages(() => StartFleetTour(person, person.Characters));
                }
                else WithPairedVoyages(() => StartFleet(null));
            }
            if (personWide && ImGui.IsItemHovered()) ImGui.SetTooltip("Visit all configured fleets for the logged-in person.");
        }
        else if (ImGui.Button("Stop Auto Submarines"))
            StopAllFleets();
        if (personWide) DrawFleetWatchButton();
    }

    private void DrawFleetDetails(bool personWide)
    {
        if (personWide && fleetWatch is { Run: null } watch)
            ImGui.TextWrapped("Always ON · " + watch.Status);
        if (fleetMessage.Length > 0)
            ImGui.TextWrapped(fleetMessage);
        if (personWide && fleetRun is { Step: FleetStep.Route } currentVoyage)
        {
            DrawSubmarineRoute(currentVoyage.Points.Select(id => (int)id), currentVoyage.Vessel + " · planned order");
            ImGui.TextWrapped(currentVoyage.RouteSummary);
        }
        if (!ImGui.TreeNode("Voyage plans"))
            return;
        if(ImGui.SmallButton("Choose loot…")) OpenFleetLoot();
        DrawVoyagePlanEditor();
        ImGui.TreePop();
    }

    private void DrawVoyagePlanEditor()
    {
        if (ImGui.BeginCombo("Copy popular plan", "Choose a route…"))
        {
            foreach (var preset in PopularVoyagePlans)
            {
                var picked=ImGui.Selectable(preset.Key);
                HoverVoyageLoot(preset.Value);
                if (picked)
                {
                    lootTargets.Clear();
                    planName = preset.Key;
                    planPoints = preset.Value.ToList();
                    planMap = Sector(planPoints[0]).Map.RowId;
                }
            }
            ImGui.EndCombo();
        }
        ImGui.InputText("Plan name", ref planName, 60);
        if (ImGui.BeginCombo("Voyage map", DataManager.GetExcelSheet<SubmarineMap>().GetRow(planMap).Name.ToString()))
        {
            foreach (var map in DataManager.GetExcelSheet<SubmarineMap>().Where(m => m.RowId != 0 && m.Name.ToString().Length > 0))
                if (ImGui.Selectable(map.Name.ToString(), planMap == map.RowId) && planMap != map.RowId)
                {
                    planMap = map.RowId;
                    planPoints.Clear();
                    lootTargets.Clear();
                }
            ImGui.EndCombo();
        }
        if (ImGui.BeginCombo("Add sector", planPoints.Count + "/5"))
        {
            foreach (var row in DataManager.GetExcelSheet<SubmarineExploration>().Where(x => !x.StartingPoint && x.Map.RowId == planMap && x.RowId is> 0 and <= 255 && x.Destination.ToString().Length > 0))
            {
                if (planPoints.Count >= 5 || planPoints.Contains(row.RowId) || planPoints.Count > 0 && Sector(planPoints[0]).Map.RowId != row.Map.RowId)
                    continue;
                if (ImGui.Selectable($"{row.Location} · {row.Destination}##{row.RowId}"))
                    planPoints.Add(row.RowId);
            }

            ImGui.EndCombo();
        }

        DrawSubmarineRoute(planPoints.Select(x => (int)x));
        for (var index = 0; index < planPoints.Count; index++)
        {
            var stop = Sector(planPoints[index]);
            ImGui.PushID((int)stop.RowId);
            var remove = ImGui.SmallButton("Remove");
            ImGui.SameLine();
            ImGui.TextUnformatted($"{index + 1}. {stop.Destination} ({stop.Location})");
            ImGui.PopID();
            if (remove) {
                planPoints.RemoveAt(index);
                foreach(var target in lootTargets.Where(p=>p.Value==stop.RowId).ToArray())lootTargets.Remove(target.Key);
                break;
            }
        }
        if (ImGui.SmallButton("Save plan") && planName.Trim().Length > 0 && planPoints.Count > 0)
        {
            SaveOrderedVoyage(false);
            planName = "";
            planPoints.Clear();
            lootTargets.Clear();
        }

        foreach (var plan in config.VoyagePlans)
        {
            var picked=ImGui.SmallButton("Edit " + plan.Key);
            HoverVoyageLoot(plan.Value);
            if (picked)
            {
                planName = plan.Key;
                planPoints = plan.Value.ToList();
                RestoreLootTargets(planName);
                if (planPoints.Count > 0) planMap = Sector(planPoints[0]).Map.RowId;
            }
        }


    }

    private SubmarineExploration Sector(uint id) => DataManager.GetExcelSheet<SubmarineExploration>().GetRow(id);
    private unsafe bool OwnFleetWorkshop()
    {
        var h = HousingManager.Instance();
        if (h == null || h->WorkshopTerritory == null)
            return false;
        var own = HousingManager.GetOwnedHouseId(FFXIVClientStructs.FFXIV.Client.Game.EstateType.FreeCompanyEstate);
        var here = h->WorkshopTerritory->HouseId;
        return own.Id != 0 && own.Id != ulong.MaxValue && here.WorldId == own.WorldId && here.WardIndex == own.WardIndex && here.PlotIndex == own.PlotIndex && here.TerritoryTypeId == own.TerritoryTypeId;
    }

    private string? voyagePanelName;
    private bool IsVoyagePanel(IGameObject? obj)
    {
        if (obj == null) return false;
        if (SubmarineVoyagePolicy.IsPanelId(obj.BaseId)) return true;
        if (obj.ObjectKind is not (ObjectKind.EventObj or ObjectKind.HousingEventObject or ObjectKind.EventNpc)) return false;
        voyagePanelName ??= DataManager.GetExcelSheet<EObjName>().GetRow(2005274).Singular.ExtractText();
        return SubmarineVoyagePolicy.IsPanelName(obj.Name.TextValue, voyagePanelName);
    }

    private System.Numerics.Vector2 voyageSideSize = new(330,350);
    private unsafe void DrawVoyageSide()
    {
        if (!Player.IsLoaded || !OwnFleetWorkshop() || !IsVoyagePanel(Targets.Target))
            return;
        var panel = SellerAddon("AirShipExplorationDetail");
        if (panel == null) panel = SellerAddon("AirShipExploration");
        if (panel == null) panel = SellerAddon("SubmarineExplorationMapSelect");
        if (panel == null) panel = SellerAddon("AirShipExplorationResult");
        if (panel == null) panel = VoyagePartsAddon();
        if (panel == null) panel = SellerAddon("SelectString");
        if (panel == null) return;
        var viewport = ImGui.GetMainViewport();
        var topLeft = viewport.Pos + new System.Numerics.Vector2(panel->X, panel->Y);
        var bounds = viewport.WorkPos + viewport.WorkSize;
        float gap = ImGui.GetStyle().ItemSpacing.X;
        var anchor = topLeft + new System.Numerics.Vector2(panel->GetScaledWidth(true) + gap, 0);
        if (anchor.X + voyageSideSize.X > bounds.X)
            anchor.X = topLeft.X - gap - voyageSideSize.X;
        anchor = System.Numerics.Vector2.Clamp(anchor, viewport.WorkPos,
            System.Numerics.Vector2.Max(viewport.WorkPos, bounds - voyageSideSize));
        ImGui.SetNextWindowPos(anchor, ImGuiCond.Always);
        if (ImGui.Begin("Submarine voyages · Equinox", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking))
        {
            voyageSideSize = ImGui.GetWindowSize();
            var fc = CurrentSharedCharacter()?.FcId;
            if (!string.IsNullOrEmpty(fc))
            {
                if(VoyageRouteOpen() && OwnFleetWorkshop()) ObserveFleetSectorUnlocks(fc,DateTimeOffset.UtcNow);
                DrawFleetSuggestions();
                var names = new List<string>(4);
                foreach (ref var v in HousingManager.Instance()->WorkshopTerritory->Submersible.Data)
                    if (v.RegisterTime != 0 && !string.IsNullOrWhiteSpace(v.NameString)) names.Add(v.NameString);
                if (names.Count == 0 && GetFleetView()?.Index is {} tracker)
                {
                    var recorded = tracker.Direct.GetValueOrDefault(fc)?.Submarines.Select(v => v.Name)
                        ?? tracker.CompanyCaches.GetValueOrDefault(fc)?.Data.Submarines.Select(v => v.Name);
                    if (recorded != null) names.AddRange(recorded);
                }
                foreach (var name in names)
                {
                    ImGui.TextUnformatted(name);
                    DrawVoyageOrder(fc, name);
                    if (fleetRun == null && fleetTour == null && Order(fc, name) != "Off" && ImGui.SmallButton("Send " + name))
                        WithPairedVoyages(() => StartFleet(name));
                }

                DrawFleetStart();
            }
        }

        ImGui.End();
    }

    private unsafe bool VoyageRouteOpen() => SellerAddon("AirShipExploration") != null || SellerAddon("AirShipExplorationDetail") != null || SellerAddon("SubmarineExplorationMapSelect") != null;

    private unsafe void StartFleet(string? only)
    {
        if(VentureBusy && !(WaitingForVentureFleet && fleetTour!=null && fleetWatch?.Run==fleetTour))
        {fleetMessage="Waiting for Auto Ventures to finish the current menu.";return;}
        var fc = CurrentSharedCharacter()?.FcId;
        if (!Player.IsLoaded || string.IsNullOrEmpty(fc) || ArtisanReturnActive || workshopRunning || estateTrip != null || nativeWorldTrip != null)
        {
            fleetMessage = "Log in with a paired FC member and finish active travel or crafting.";
            return;
        }

        var rights = FleetOperator(CurrentSharedCharacter()!);
        if (!rights.Voyages)
        {
            fleetMessage = "Submarine operator unavailable · check Teleport, deployment and finalization.";
            return;
        }
        if (!(config.AutoRegisterSubmarines && rights.Registration && only == null) && !config.VoyageOrders.Any(p => p.Key.StartsWith(fc + "/", StringComparison.Ordinal) && p.Value != "Off"))
        {
            fleetMessage = "Choose a voyage for at least one submarine in this FC.";
            return;
        }

        fleetRun = new(Player.ContentId, fc, only);
        if (OwnFleetWorkshop() && VoyageRouteOpen())
        {
            var fleet=HousingManager.Instance()->WorkshopTerritory;
            var active=fleet->Submersible.DataPointers[4].Value;
            fleetRun.Step=FleetStep.Recover;
            fleetRun.Deadline=DateTimeOffset.UtcNow.AddSeconds(50);
            fleetMessage="Opening the requested submarine";
            for(int slot=0; active!=null && slot<fleet->Submersible.Data.Length; slot++)
            {
                ref var v=ref fleet->Submersible.Data[slot];
                if(v.RegisterTime==0 || v.NameString!=active->NameString || only!=null && only!=v.NameString ||
                    !SubmarineVoyagePolicy.Ready(v.RegisterTime,v.ReturnTime,DateTimeOffset.UtcNow.ToUnixTimeSeconds())) continue;
                var mode=Order(fc,v.NameString);
                if(mode=="Off") break;
                fleetRun.Vessel=v.NameString;
                fleetRun.Order=mode;
                fleetRun.VesselSlot=slot;
                fleetRun.Attempted.Add(v.NameString);
                fleetRun.FromOpenRoute=true;
                fleetRun.Step=FleetStep.Vessel;
                fleetMessage="Checking "+v.NameString+" before departure";
                break;
            }
            PauseFleetDialogue(true);
            return;
        }
        PauseFleetDialogue(true);
        fleetMessage = "Travelling to the FC workshop";
        fleetRun.WorkshopStartPending=!OwnFleetWorkshop();
    }

    private void EndFleet(string message,bool completed=false)
    {
        if(fleetRun!=null)CancelRoutineReconnect(fleetRun);
        if(completed && fleetRun is {HadSkippedVessel:false,RegistrationBlocked:false,Sent:>0} visit)
        {
            var clock=fleetTour?.Clock??visit.Clock;
            if(clock.Finish(config.VisitTimings??=new(),DateTimeOffset.UtcNow,visit.Sent))SaveConfiguration();
        }
        if (fleetRun?.Step == FleetStep.Workshop && (estateTrip?.Mode == 3 || estateHomeReturn != null))
            StopEstateTravel(message);
        if (fleetRun is { Step: FleetStep.Restock } restocking) ReleaseFleetChest(restocking);
        if (fleetRun?.Step is (FleetStep.Panel or FleetStep.Restock) && workshopWalking)
        {
            StopIndependentWalk(message);
            workshopWalking = false;
        }

        if(fleetRun is {} stopped && Loans(stopped.Fc).Any(x=>x.Operator==stopped.Owner))
            message+=" · FC spare return pending. Resume with the same operator. See FC strategies.";
        if(fleetRun is {Removed:var parts} && (parts.Deposited>0 || parts.Left>0))
            LogVoyage("",$"Replaced parts · {parts.Deposited} entrusted to FC · {parts.Left} without a confirmed deposit");
        if (fleetRun != null) LogVoyage(fleetRun.Vessel, message);
        if (fleetSceneArmed) ResetWorkshopCutscene();
        fleetRun = null;
        if (fleetTour == null) PauseFleetDialogue(false);
        fleetMessage = message;
    }

    private bool WatchingFleetMovement => fleetRun!=null && fleetWatch?.Run is {} tour && tour==fleetTour;

    private void PauseWatchedWorkshop(FleetRun run,DateTimeOffset now)
    {
        run.TimingHold="Manual movement";
        run.MovementPause.Observe(now,true);
        run.WorkshopStartPending=true;
        run.Deadline=now.AddMinutes(6);
        fleetMessage="Workshop approach paused for your movement · will retry this fleet";
        LogVoyage("",fleetMessage);
        StopEstateTravel(fleetMessage);
    }

    private unsafe void TickFleet(DateTimeOffset now)
    {
        if(fleetRun!=null && Reconnecting(fleetRun))return;
        if (fleetRun is not { } run || now < fleetNext)
            return;
        fleetNext = now.AddMilliseconds(450);
        run.TimingHold="";
        PauseFleetDialogue(true);
        void Step(FleetStep step, string status)
        {
            run.Step = step;
            run.Deadline = now.AddSeconds(50);
            fleetMessage = status;
        }

        try
        {
            if(Player.IsLoaded && Player.ContentId==run.Owner &&
                (ArtisanDepartureWait(now) ?? (run.WorkshopStartPending?GatheringDepartureWait(now):null)) is {} gathering)
            {
                run.Deadline=now.AddMinutes(6);
                run.TimingHold="Current task";
                fleetMessage=gathering;
                return;
            }
            if (Conditions[ConditionFlag.InCombat] || Conditions[ConditionFlag.BoundByDuty])
            {
                run.TimingHold="Combat or duty";
                run.Deadline = now.AddSeconds(run.Step == FleetStep.Workshop ? 360 : 50);
                return;
            }
            if(WatchingFleetMovement && run.WorkshopStartPending &&
                run.MovementPause.Observe(now,!FollowStopTextEntryActive() && FollowMovementKeysHeld())){
                run.Deadline=now.AddMinutes(6);
                run.TimingHold="Manual movement";
                fleetMessage="Waiting for your movement to finish before approaching the workshop";
                return;
            }
            if (now > run.Deadline)
            {
                if (run.Step == FleetStep.Closing) { EndFleet($"Timed out · closing voyage panel after {run.Sent} dispatched."); return; }
                if (run.Step == FleetStep.Restock) { FinishFleetRestock(run, now, "Timed out · " + fleetMessage); return; }
                if (run.Vessel.Length > 0 && run.Step != FleetStep.Recover) SkipFleetVessel(run, "Timed out · " + fleetMessage);
                else EndFleet("Timed out · " + fleetMessage);
                return;
            }

            if (!Player.IsLoaded)
                return;
            if (Player.ContentId != run.Owner || workshopRunning)
            {
                EndFleet("Character or activity changed.");
                return;
            }

            if (run.WorkshopStartPending)
            {
                if (WorkflowWait(now) is {} workshopWait) { fleetMessage=workshopWait;return; }
                run.WorkshopStartPending=false;
                if (!OwnFleetWorkshop())
                {
                    fleetMessage="Travelling to the FC workshop";
                    StartEstateTravelCommand(EstateTravelCommand.Parse("ws")!.Value, refreshYard: true);
                    return;
                }
            }
            if (run.Step == FleetStep.Receipt && fleetSceneArmed && TickWorkshopCutscene(now)) return;
            if (Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51]) return;
            if (!OwnFleetWorkshop())
            {
                if (run.Step != FleetStep.Workshop)
                    EndFleet("Left the FC workshop.");
                else if (estateTrip == null && estateHomeReturn == null)
                {
                    if ((estateTravelStatus.Contains("Blocked-route recovery", StringComparison.OrdinalIgnoreCase)
                         || estateTravelStatus.Contains("Route calculation timed out", StringComparison.OrdinalIgnoreCase)
                         || estateTravelStatus.Contains("No walkable ground beneath", StringComparison.OrdinalIgnoreCase)
                         || estateTravelStatus.Contains("Ground support remained unavailable", StringComparison.OrdinalIgnoreCase))
                        && fleetTour is { RunningFleet: true } tour && tour.Retried.Add(run.Fc))
                    {
                        QueueFleetReturn(tour, tour.Stops.Peek());
                        EndFleet($"Workshop approach · {estateTravelStatus} · queued one retry");
                    }
                    else EndFleet("Skipped workshop · " + estateTravelStatus);
                }
                return;
            }

            if (run.Step == FleetStep.Closing)
            {
                if (!CloseFleetMenus(now)) run.MenusClosedSince = null;
                else
                {
                    run.MenusClosedSince ??= now;
                    if (now - run.MenusClosedSince.Value >= TimeSpan.FromSeconds(1))
                    {
                        if(!FleetBagsLoaded())return;
                        run.FinalDeposit=true;
                        if(RewardDepositPolicy(run).Always && PrepareRewardSpace(run,run.Incoming,now,sweep:true))return;
                        EndFleet($"Finished · {run.Sent} dispatched.",completed:true);
                    }
                }
                return;
            }

            if (run.Step == FleetStep.Workshop)
            {
                if (estateTrip != null)
                    return;
                if (!FleetBagsLoaded()) return;
                // The roster, reports and repair needs may have changed while away.
                // Plan the first supply run from the panel once the live fleet is loaded.
                Step(FleetStep.Panel, "Finding the voyage control panel");
            }

            if (run.Step == FleetStep.Restock)
            {
                TickFleetRestock(run, now);
                return;
            }
            var fleet = HousingManager.Instance()->WorkshopTerritory;
            var menu = SellerAddon("SelectString");
            var choices = TransportChoices(menu);
            bool Choose(string label)
            {
                var i = choices.FindIndex(choice => string.Equals(choice.Trim().TrimEnd('.'), label.Trim().TrimEnd('.'), StringComparison.OrdinalIgnoreCase));
                if (menu == null || i < 0)
                    return false;
                if (FleetChoiceEnabled(menu, i) != true) return false;
                SelectTravelChoice(menu, i);
                fleetNext = now.AddSeconds(1);
                return true;
            }

            if (HandleRegistrationDenial(run, Step)) return;
            if (run.Step == FleetStep.Recover)
            {
                if (!CloseFleetMenus(now)) return;
                if (run.FinishAfterRecovery is {} reason) EndFleet(reason);
                else Step(FleetStep.Panel, "Opening panel for next submarine");
                return;
            }

            if (run.Step == FleetStep.Panel)
            {
                if (CurrentSharedCharacter()?.FcId != run.Fc)
                {
                    EndFleet("FC identity changed.");
                    return;
                }

                if (IsVoyagePanel(Targets.Target) && (menu != null || SellerAddon("AirShipExplorationResult") != null))
                {
                    Step(FleetStep.Select, "Choosing a ready submarine");
                    return;
                }

                if (WorkflowTransitionBusy(now)) { fleetMessage="Waiting for the previous menu to close before opening the panel"; return; }
                var self = Objects.LocalPlayer;
                if (self == null) return;
                var panel = Objects.Where(x => x.IsTargetable && IsVoyagePanel(x))
                    .MinBy(x => Vector3.DistanceSquared(self.Position, x.Position));
                if (panel == null) { fleetMessage = "Waiting for the voyage control panel to appear"; return; }
                if (Targets.Target?.Address != panel.Address) Targets.Target = panel;
                if (!ApproachWorkshopTarget(panel, 4, now))
                {
                    fleetMessage = $"Approaching the voyage control panel · {Vector3.Distance(self.Position, panel.Position):0.0} yalms";
                    return;
                }
                fleetMessage = "Opening the voyage control panel";
                if (HousingInteract(panel)) fleetNext = now.AddSeconds(2);
                return;
            }

            if (run.Step == FleetStep.UpgradeBridge)
            {
                TickBridgeChange(run,now,Step);
                return;
            }
            if(run.Step==FleetStep.RotateParts){
                TickWeeklyParts(run,now,Step);
                return;
            }
            if (run.Step == FleetStep.Register)
            {
                TickRegistration(run, now, Step);
                return;
            }
            var active = fleet->Submersible.DataPointers[4].Value;
            if (run.Step == FleetStep.Select)
            {
                if (menu == null && SellerAddon("AirShipExplorationResult") == null)
                {
                    if (!HelperInCutscene()) Step(FleetStep.Panel, "Reopening the voyage control panel");
                    return;
                }
                int management = choices.FindIndex(c => c.Trim().TrimEnd('.').Equals("Submersible management", StringComparison.OrdinalIgnoreCase));
                if (FleetChoiceEnabled(menu, management) == false)
                {
                    RecordFleetAccess(run.Fc, launch: false);
                    EndFleet("Skipped workshop · submersible management unavailable on this character");
                    return;
                }
                if (Choose("Submersible management"))
                {
                    fleetMessage = "Opening Submersible Management";
                    return;
                }
                if (run.Vessel.Length == 0)
                {
                    if(run.BackToRoster){
                        if(choices.Any(c=>c.StartsWith("Deploy submersible",StringComparison.OrdinalIgnoreCase))){
                            Choose("Quit");return;
                        }
                        run.BackToRoster=false;
                    }
                    if(menu!=null && !choices.Any(c=>c.StartsWith("Deploy submersible",StringComparison.OrdinalIgnoreCase)) &&
                        PrepareWeeklyParts(run,now,choices,Step))return;
                    var registrationEntry = choices.FirstOrDefault(c => c.StartsWith("Outfit and register a submersible", StringComparison.OrdinalIgnoreCase));
                    if (RegistrationVisit && config.AutoRegisterSubmarines && run.Only == null && !run.RegistrationBlocked && registrationEntry != null
                        && CurrentSharedCharacter() is {} operatorCharacter && FleetOperator(operatorCharacter).Registration)
                    {
                        if (!FleetBagsLoaded() || StorageOperationsPending()) return;
                        var names = new HashSet<string>(StringComparer.Ordinal);
                        foreach (ref var vessel in fleet->Submersible.Data)
                            if (vessel.RegisterTime != 0 && vessel.NameString.Length > 0) names.Add(vessel.NameString);
                        int cost = 2 * names.Count + 1;
                        if (SubmarineVoyagePolicy.RegistrationOffer(registrationEntry, names.Count))
                        {
                            bool bridge=CanSupplyUpgrade(cost) && FleetChoiceEnabled(menu,choices.IndexOf(registrationEntry))==true;
                            if(!run.RegistrationChestChecks.Contains(cost) && (bridge || MissingRegistrationSupplies(cost)==null) &&
                                CheckBoundParts(run,now,SharkRegistrationParts.Select(id=>bridge && id==SubmarineKits.Shark?SubmarineKits.Unkiu:id)) &&
                                BeginRegistrationPickup(run,cost,now,out _))return;
                            if (bridge)
                            {
                                // Only a verified unlock and exact credit price can authorize this change.
                                // Let the normal report collection finish before opening components.
                                run.BridgeCost=cost;
                            }
                            else if (MissingRegistrationSupplies(cost) is {} missing)
                            {
                                if(BeginRegistrationPickup(run,cost,now,out var skipped))return;
                                LogVoyage("", "Skipped registration · " + (skipped ?? (missing+" in bags · "+
                                    (config.RestockSubmarinesFromChest?"check FC chest access":"FC chest restocking off"))));
                                run.RegistrationBlocked = true;
                            }
                            else if (Choose(registrationEntry))
                            {
                                run.BridgeCost=0;
                                run.BeforeRegistration = names;
                                run.RegistrationCost = cost;
                                run.RegistrationPart = 0;
                                run.PartPickerRequested = run.PartChoiceSent = run.RegistrationSubmitted = run.RegistrationConfirmed = false;
                                Step(FleetStep.Register, "Outfitting new submarine");
                                return;
                            }
                        }
                    }
                    if(!run.SupplyPlanned)
                    {
                        if(!FleetBagsLoaded() || BeginFleetRestock(run,now))return;
                    }
                    bool vesselMenu = choices.Any(c => c.TrimEnd('.').Equals("Deploy submersible on subaquatic voyage", StringComparison.OrdinalIgnoreCase));
                    bool rosterVisible = registrationEntry != null;
                    for (int slot = 0; slot < fleet->Submersible.Data.Length; slot++)
                    {
                        ref var v = ref fleet->Submersible.Data[slot];
                        if (v.RegisterTime == 0 || string.IsNullOrWhiteSpace(v.NameString)) continue;
                        var name = v.NameString;
                        if(run.WeeklyReports.Count>0 && !run.WeeklyReports.Contains(name))continue;
                        if (!choices.Any(choice => SubmarineVoyagePolicy.IsVesselEntry(choice, name))
                            && !(active != null && active->NameString == name && (vesselMenu || SellerAddon("AirShipExplorationResult") != null)))
                            continue;
                        rosterVisible = true;
                        if (!SubmarineVoyagePolicy.Ready(v.RegisterTime, v.ReturnTime, now.ToUnixTimeSeconds()))
                            continue;
                        var mode = Order(run.Fc, name);
                        if (!InFleetRound(run,name,v.ReturnTime,now) || run.Attempted.Contains(name) || mode == "Off" || run.Only != null && name != run.Only)
                            continue;
                        if(!run.SupplyPlanned && !SubmarineVoyagePolicy.PendingReport(v.ReturnTime,now.ToUnixTimeSeconds(),run.Collected.Contains(name)))
                            continue;
                        run.Vessel = name;
                        run.Order = mode;
                        run.Attempted.Add(name);
                        run.VesselSlot = slot;
                        run.ReportReturn = v.ReturnTime;
                        run.LootReceipt="";
                        run.Points = [];
                        run.RoutePrepared = false;
                        break;
                    }

                    if (run.Vessel.Length == 0)
                    {
                        if (vesselMenu)
                        {
                            Choose("Quit");
                            return;
                        }
                        if (!rosterVisible)
                        {
                            fleetMessage = "Waiting for the workshop submarine list";
                            return;
                        }
                        if (fleetTour is { RunningFleet: true } tour && tour.Stops.TryPeek(out var target) && target.FcId == run.Fc)
                        {
                            if (!run.HadSkippedVessel && !run.RegistrationBlocked &&
                                (!config.AutoRegisterSubmarines || registrationEntry == null || FleetOperator(target).Registration)) tour.FinishedCompanies.Add(run.Fc);
                            var timers = new Dictionary<string,long>();
                            foreach (ref var sub in fleet->Submersible.Data)
                                if (sub.RegisterTime != 0 && !string.IsNullOrWhiteSpace(sub.NameString))
                                    timers[sub.NameString] = sub.ReturnTime;
                            if (timers.Count != 0) tour.WorkshopTimers[run.Fc] = (now,timers);
                            tour.Operators[run.Fc] = target;
                        }
                        Step(FleetStep.Closing, "Closing the voyage control panel");
                        return;
                    }
                }

                string? entry = null;
                for (int slot = 0; slot < 4 && slot < choices.Count; slot++)
                {
                    var vessel = fleet->Submersible.DataPointers[slot].Value;
                    if (vessel != null && vessel->NameString == run.Vessel
                        && SubmarineVoyagePolicy.IsVesselEntry(choices[slot], run.Vessel))
                    {
                        entry = choices[slot];
                        break;
                    }
                }
                if (entry != null && run.ReportReturn>0 && (config.DepositVoyageRewardsWhenFull || RewardDepositPolicy(run).Always))
                {
                    if (!FleetBagsLoaded()) return;
                    var returning=fleet->Submersible.DataPointers[run.VesselSlot].Value;
                    if(returning!=null && returning->NameString==run.Vessel &&
                        PrepareRewardSpace(run,ReadVoyageRewards(run.VesselSlot),now,preview:true)) return;
                }
                if (entry != null && Choose(entry))
                {
                    Step(FleetStep.Vessel, "Opening " + run.Vessel);
                    return;
                }

                if (active != null && active->NameString == run.Vessel && (choices.Any(c => c.TrimEnd('.').Equals("Deploy submersible on subaquatic voyage", StringComparison.OrdinalIgnoreCase)) || SellerAddon("AirShipExplorationResult") != null))
                {
                    Step(FleetStep.Vessel, "Reading " + run.Vessel);
                    return;
                }

                if (choices.Any(c => c.TrimEnd('.').Equals("Deploy submersible on subaquatic voyage", StringComparison.OrdinalIgnoreCase)))
                    Choose("Quit");
                return;
            }

            if (run.Step == FleetStep.Receipt)
            {
                if (now - run.DepartureSent < TimeSpan.FromSeconds(3)) return;
                foreach (ref var v in fleet->Submersible.Data)
                    if (v.RegisterTime != 0 && v.NameString == run.Vessel && v.ReturnTime > now.ToUnixTimeSeconds())
                    {
                        if (fleetSceneArmed) ResetWorkshopCutscene();
                        run.Sent++;
                        (fleetTour?.Clock??run.Clock).Confirm(run.Vessel,now);
                        CaptureFleetWear(run, now);
                        RefreshFleetBudget(now);
                        RecordFleetAccess(run.Fc, launch: true);
                        var actual = v.CurrentExplorationPoints.ToArray().Where(id => id > 0).Select(id => (uint)id).ToArray();
                        string Route(uint[] ids) => string.Join(" → ", ids.Select(id => Sector(id).Location.ToString()));
                        var label=run.Discovery is {} discovery?
                            $"Unlock attempt for {run.Order} · next goal {LootPlace(discovery.Child)}":run.Order;
                        var receipt = $"Dispatched · {label} · recorded route: " + (actual.Length > 0 ? Route(actual) : "unavailable");
                        if (run.Points.Length > 0 && actual.Length > 0 && !run.Points.SequenceEqual(actual))
                            receipt = $"Route mismatch · planned {Route(run.Points)} · " + receipt;
                        LogVoyage(run.Vessel, receipt);
                        if (run.Only != null)
                        {
                            Step(FleetStep.Closing, "Closing the voyage control panel");
                            return;
                        }

                        run.Vessel = "";
                        run.Point = 0;
                        run.LastDistance = "";
                        Step(FleetStep.Select, "Choosing the next submarine");
                        return;
                    }

                return;
            }

            if (run.Step is FleetStep.Repair or FleetStep.RepairPrompt or FleetStep.RepairReceipt or FleetStep.RepairClosing)
            {
                if (!run.RepairWindowOwned || (active != null && active->NameString != run.Vessel)) return;
                TickVesselRepair(run, menu != null, now, Step);
                return;
            }

            if (active == null || active->NameString != run.Vessel)
                return;
            var report = SellerAddon("AirShipExplorationResult");
            if (run.Step == FleetStep.Collected)
            {
                if(report!=null && (config.DepositVoyageRewardsWhenFull || RewardDepositPolicy(run).Always) && now-run.CollectionSent>TimeSpan.FromSeconds(4)
                    && FleetBagsLoaded() && !EventExchangeHasSpace(1) && PrepareRewardSpace(run,run.Incoming,now,rejected:true))return;
                if (report == null && menu != null){
                    if (!FleetBagsLoaded()) return;
                    CaptureFleetWear(run, now, collected: true);
                    ConfirmBagRewards(run);
                    run.Collected.Add(run.Vessel);
                    if(run.WeeklyReports.Remove(run.Vessel) || RecheckUpgrade(run)){
                        run.Attempted.Remove(run.Vessel);
                        run.Vessel="";run.BackToRoster=true;
                        Step(FleetStep.Select,"Checking upgrades and fleet roles after collection");
                        return;
                    }
                    if(!run.SupplyPlanned)
                    {
                        if(FleetRoundCost(run,now).Collect)
                        {
                            // Keep the collected boat eligible for dispatch after the combined chest visit.
                            run.Attempted.Remove(run.Vessel);
                            run.Vessel="";
                            Step(FleetStep.Select,"Collecting the next voyage report");
                            return;
                        }
                        if(BeginFleetRestock(run,now))return;
                    }
                    Step(FleetStep.Vessel, "Choosing the next voyage");
                }
                return;
            }

            if (run.Step == FleetStep.Vessel)
            {
                if (report != null)
                {
                    Step(FleetStep.Result, "Reading voyage report");
                    return;
                }

                bool onRoute=run.FromOpenRoute && VoyageRouteOpen();
                if (!onRoute && menu == null) return;
                int deployIndex = choices.FindIndex(c => c.Trim().TrimEnd('.').Equals("Deploy submersible on subaquatic voyage", StringComparison.OrdinalIgnoreCase));
                if (!onRoute && FleetChoiceEnabled(menu, deployIndex) == false)
                {
                    RecordFleetAccess(run.Fc, launch: false);
                    SkipFleetVessel(run, "Deployment action unavailable for this character and vessel");
                    return;
                }
                if (onRoute || deployIndex >= 0) ObserveFleetSectorUnlocks(run.Fc, now);
                // A run can start on an open route, bypassing the roster. Return
                // there before fitting so we never send a pre-upgrade selection.
                if(!run.RoutePrepared && (onRoute || deployIndex>=0) &&
                    (config.PendingVoyageExchanges.ContainsKey(run.Fc) || RecheckUpgrade(run))){
                    run.Attempted.Remove(run.Vessel);
                    run.Vessel="";run.FromOpenRoute=false;
                    run.BackToRoster=true;
                    Step(onRoute?FleetStep.Recover:FleetStep.Select,"Checking components before departure");
                    return;
                }
                if(!onRoute && deployIndex>=0 && run.BridgeCost>0 && !run.RegistrationBlocked &&
                    BridgeCandidate(run,now) && Choose("Change submersible components"))
                {
                    run.BridgeRegistration=active->RegisterTime;
                    run.BridgePicker=run.BridgeSent=run.BridgeClosing=false;
                    run.RegistrationBlocked=true;
                    Step(FleetStep.UpgradeBridge,"Checking the Unkiu bridge for "+run.Vessel);
                    return;
                }
                if (!run.RoutePrepared)
                {
                    if (!FleetBagsLoaded()) return;
                    // A restock can restart preparation after a paired edit or a new unlock.
                    run.Points=[];run.Point=0;run.LastDistance="";run.RouteSummary="";
                    run.Discovery=null;run.DiscoveryPlan=[];run.DiscoveryNotice="";
                    run.Order=LiveHandoff(run.Fc,run.Vessel,Order(run.Fc,run.Vessel),remember:true);
                    if(run.Order=="Off"){SkipFleetVessel(run,"Order turned off");return;}
                    if(run.Order==SubmarineProgression.Best){
                        SkipFleetVessel(run,"BEST · no qualifying unlocked route. Check fitted parts, rank, range and loot thresholds.");
                        return;
                    }
                    var tanks = RetrievalHeld(10155);
                    if (tanks == 0 && BeginFleetRestock(run, now, 10155, 1)) return;
                    if (tanks == 0) { SkipFleetVessel(run, "No ceruleum tanks in bags · " + FleetRestockNote(run,10155)); return; }
                    if (run.Order != "Redeploy")
                    {
                        var stats = FleetStats(active->RankId, active->HullId, active->SternId, active->BowId, active->BridgeId);
                        if (run.Order is "Level up" or "Level up + unlock")
                        {
                            var suggestions = BuildFleetSuggestions(active->RankId, run.Order, active->HullId, active->SternId, active->BowId, active->BridgeId);
                            if (suggestions.Count > 0 && BeginFleetRestock(run, now, 10155, suggestions.Min(s => (int)Sector(s.Id).CeruleumTankReq))) return;
                            run.Points = SuggestFleetRoute(suggestions, stats.Speed, stats.Range, tanks,run.Order=="Level up + unlock");
                        }
                        else
                        {
                            var saved = ResolveVoyagePlan(run.Order);
                            if (saved.Length is >= 1 and <= 5 && AvailableRoute(saved, active->RankId))
                                run.Points = OrderFleetRoute(saved, stats.Speed, stats.Range);
                            else if(run.Order.StartsWith(CustomPlanPrefix,StringComparison.Ordinal) &&
                                LiveDiscovery(saved,active->RankId,stats.Speed,stats.Range) is {} move)
                            {
                                run.Discovery=move;
                                run.DiscoveryPlan=saved.ToArray();
                                if(active->RankId<move.NeedRank){
                                    var options=BuildFleetSuggestions(active->RankId,"Level up",active->HullId,active->SternId,active->BowId,active->BridgeId);
                                    if(options.Count>0 && BeginFleetRestock(run,now,10155,options.Min(s=>(int)Sector(s.Id).CeruleumTankReq)))return;
                                    run.Points=SuggestFleetRoute(options,stats.Speed,stats.Range,tanks,false);
                                }else run.Points=[move.Stop];
                                run.DiscoveryNotice=DiscoveryNotice(run.Order,saved,move,active->RankId);
                            }
                        }
                        if (run.Points.Length == 0) { SkipFleetVessel(run, "No available route for this rank, range and fuel"); return; }
                        if (BeginFleetRestock(run, now, 10155, run.Points.Sum(id => (int)Sector(id).CeruleumTankReq))) return;
                        run.RouteSummary = DescribeFleetRoute(run.Points, stats.Speed, stats.Range);
                        if(run.Discovery!=null){
                            run.RouteSummary=run.DiscoveryNotice+"\n"+run.RouteSummary;
                            if(run.DiscoveryNotices.Add(run.Vessel+"\n"+run.DiscoveryNotice))
                                LogVoyage(run.Vessel,run.DiscoveryNotice);
                        }
                    }
                    run.RoutePrepared = true;
                }
                var repair = ReadSubmarineRepair(run.VesselSlot);
                if(onRoute)
                {
                    var openDetail=SellerAddon("AirShipExplorationDetail");
                    var route=SellerAddon("AirShipExploration");
                    var map=SellerAddon("SubmarineExplorationMapSelect");
                    if(repair==false && run.Order!="Redeploy" && openDetail==null)
                    {
                        if(route!=null && FleetText(route,7).Length==0) return;
                        if(route==null && map!=null || route!=null && CanStartOnOpenRoute(route,run.Points[0]))
                        {
                            run.FromOpenRoute=false;
                            Step(FleetStep.Route,"Choosing voyage sectors");
                            return;
                        }
                    }
                    var back=openDetail!=null ? openDetail : route!=null ? route : map;
                    if(back!=null) FleetCallback(back,-1);
                    fleetMessage=repair==true ? "Returning to repair "+run.Vessel : "Preparing "+run.Vessel+"’s route";
                    fleetNext=now.AddSeconds(1);
                    return;
                }
                run.FromOpenRoute=false;
                if (repair == null) { fleetMessage = "Waiting for " + run.Vessel + "’s component condition"; return; }
                if (repair.Value)
                {
                    if (deployIndex < 0 || !CanOpenVesselRepair(run, now)) return;
                    if (Choose("Repair submersible components"))
                    {
                        run.RepairWindowOwned = true;
                        run.RepairRejected = false;
                        run.RepairCost = 0;
                        run.RepairConfirmation = run.RepairComponent = "";
                        Step(FleetStep.Repair, "Checking broken components");
                    }
                    return;
                }

                if (run.Order == "Redeploy")
                {
                    if (Choose("View previous voyage log"))
                        Step(FleetStep.PreviousLog, "Opening previous voyage");
                }
                else if (Choose("Deploy submersible on subaquatic voyage"))
                    Step(FleetStep.Route, "Choosing voyage sectors");
                return;
            }

            if (run.Step == FleetStep.Result && report != null)
            {
                if (run.ReportReturn > 0)
                {
                    CaptureFleetWear(run, now, collected: true);
                    var receipt = $"{run.Fc}/{active->RegisterTime}/{run.Vessel}/{run.ReportReturn}";
                    run.LootReceipt=receipt;
                    if (!config.VoyageLootReports.Any(x => x.Receipt == receipt))
                    {
                        var stops = new List<VoyageLootStop>();
                        foreach (var gathered in active->GatheredData)
                        {
                            if (gathered.Point == 0 || gathered.ItemIdPrimary == 0 || gathered.ItemCountPrimary == 0) continue;
                            var items = new Dictionary<uint,int> { [gathered.ItemIdPrimary] = gathered.ItemCountPrimary };
                            if (gathered.ItemIdAdditional > 0 && gathered.ItemCountAdditional > 0)
                                items[gathered.ItemIdAdditional] = items.GetValueOrDefault(gathered.ItemIdAdditional) + gathered.ItemCountAdditional;
                            stops.Add(new(gathered.Point,items));
                        }
                        if (stops.Count>0)
                        {
                            config.VoyageLootReports.Add(new(receipt,stops.ToArray()));
                            if (config.VoyageLootReports.Count>500) config.VoyageLootReports.RemoveAt(0);
                            SaveConfiguration();
                        }
                    }
                }
                if(!FleetBagsLoaded())return;
                run.Incoming=ReadVoyageRewards(4);
                if((config.DepositVoyageRewardsWhenFull || RewardDepositPolicy(run).Always) && PrepareRewardSpace(run,run.Incoming,now))return;
                run.BeforeCollection=run.Incoming.Keys.SelectMany(id=>new[]{id,RewardKey(id,true)}).Distinct().ToDictionary(key=>key,HeldReward);
                run.CollectionSent=now;
                FleetCallback(report, 0);
                Step(FleetStep.Collected, "Collecting the voyage report");
                return;
            }

            if (run.Step == FleetStep.PreviousLog && report != null)
            {
                FleetCallback(report, 1);
                Step(FleetStep.Confirm, "Checking the previous voyage");
                return;
            }

            if (run.Step == FleetStep.Route)
            {
                if (VoyageRouteOpen()) ObserveFleetSectorUnlocks(run.Fc, now);
                var map = SellerAddon("SubmarineExplorationMapSelect");
                var route = SellerAddon("AirShipExploration");
                if (route == null && map != null)
                {
                    var id = Sector(run.Points[0]).Map.RowId;
                    var args = stackalloc AtkValue[3];
                    args[0].SetInt(2);
                    args[1] = default;
                    args[2].SetUInt(id);
                    map->FireCallback(3, args, true);
                    fleetNext = now.AddSeconds(2);
                    return;
                }

                if (route == null)
                    return;
                var distance = FleetText(route, 7);
                if (distance.Length == 0) return;
                if (run.LastDistance.Length > 0)
                {
                    if (run.LastDistance == distance) return;
                    run.LastDistance = "";
                    run.Point++;
                }
                if (run.Point == run.Points.Length)
                {
                    if (route->UldManager.NodeList == null || route->UldManager.NodeListCount <= 2 || route->UldManager.NodeList[2] == null) return;
                    var deploy = route->UldManager.NodeList[2]->GetAsAtkComponentButton();
                    if (deploy == null || !deploy->IsEnabled) return;
                    FleetCallback(route, 0);
                    Step(FleetStep.Confirm, "Checking voyage supplies");
                    return;
                }

                var point = Sector(run.Points[run.Point]);
                fleetMessage = $"Selecting {point.Destination} · stop {run.Point + 1}/{run.Points.Length}";
                if (ClickFleetSector(route, point))
                {
                    run.LastDistance = distance;
                }

                return;
            }

            var detail = SellerAddon("AirShipExplorationDetail");
            if (run.Step == FleetStep.Confirm && detail != null)
            {
                if(run.Discovery is {} planned){
                    var stats=FleetStats(active->RankId,active->HullId,active->SternId,active->BowId,active->BridgeId);
                    if(Order(run.Fc,run.Vessel)!=run.Order || !ResolveVoyagePlan(run.Order).SequenceEqual(run.DiscoveryPlan) ||
                        LiveDiscovery(run.DiscoveryPlan,active->RankId,stats.Speed,stats.Range)!=planned ||
                        !AvailableRoute(run.Points,active->RankId)){
                        SkipFleetVessel(run,"Unlock route changed before departure. Recheck the saved plan and FC sectors.");
                        return;
                    }
                }
                var fuel = FleetText(detail, 1).Split('/');
                if (fuel.Length == 2 && int.TryParse(fuel[0], out var cost) && BeginFleetRestock(run, now, 10155, cost)) return;
                if (!SubmarineVoyagePolicy.Fits(FleetText(detail, 1)) || !SubmarineVoyagePolicy.Fits(FleetText(detail, 2)))
                {
                    SkipFleetVessel(run, $"Cannot dispatch · tanks {FleetText(detail, 1)} · range {FleetText(detail, 2)}");
                    return;
                }

                CaptureFleetWear(run, now, launching: true);
                ResetWorkshopCutscene();
                fleetSceneArmed = true;
                run.DepartureSent = now;
                run.DepartureTerritory = Client.TerritoryType;
                Step(FleetStep.Receipt, "Confirming departure of " + run.Vessel);
                FleetCallback(detail, 0);
            }
        }
        catch (Exception e)
        {
            if (run.Step == FleetStep.Restock) FinishFleetRestock(run, now, e.Message);
            else if (run.Vessel.Length > 0) SkipFleetVessel(run, e.Message);
            else EndFleet("Workshop skipped · " + e.Message);
        }
    }

    private bool AvailableRoute(uint[] points, int rank) =>
        AvailableRoute(points, rank, HousingManager.IsSubmarineExplorationUnlocked);

    private bool AvailableRoute(uint[] points, int rank, Func<byte,bool> unlocked)
    {
        var sheet = DataManager.GetExcelSheet<SubmarineExploration>();
        uint? map = null;
        foreach (var id in points)
        {
            if (id is 0 or > 255 || !sheet.TryGetRow(id, out var row) || row.StartingPoint || row.RankReq > rank || !unlocked((byte)id) || map.HasValue && map != row.Map.RowId)
                return false;
            map = row.Map.RowId;
        }

        return points.Distinct().Count() == points.Length;
    }

    private static unsafe void FleetCallback(AtkUnitBase* addon, int action)
    {
        AtkValue arg = default;
        arg.SetInt(action);
        addon->FireCallback(1, &arg, true);
    }

    private unsafe string FleetText(AtkUnitBase* a, int i) => a->AtkValues != null && i < a->AtkValuesCount && ((int)a->AtkValues[i].Type & 15)is 8 or 10 ? TravelMenuText(a->AtkValues[i].String.Value) ?? "" : "";
}
