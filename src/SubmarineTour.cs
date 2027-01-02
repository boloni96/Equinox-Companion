using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private bool submarineCommandRegistered, pluralSubmarineCommandRegistered, shortSubmarineCommandRegistered;
    private readonly SubmarineWindow submarineWindow;
    private bool lootFocus;
    private void OpenFleetLoot()
    {
        plannerFocus=false;
        lootFocus=true;
        OpenSubmarines();
    }
    private void OpenSubmarines()
    {
        submarineWindow.IsOpen = true;
        submarineWindow.BringToFront();
    }
    private FleetTour? fleetTour;
    private bool fleetErrorsOnly, fleetAlwaysOnly;
    private string[] fleetAlwaysActivity = [], fleetAlwaysErrors = [];
    private string[]? fleetErrors;
    private string[] fleetActivity = [];
    private DateTimeOffset fleetTourNext, fleetMenuNext;

    private sealed class FleetTour(string pairing, string person, string label, SharedCharacter? starter, SharedCharacter[] stops)
    {
        public readonly string Pairing = pairing, Person = person, Label = label;
        public readonly Queue<SharedCharacter> Stops = new(stops);
        public readonly RoutineEstimate Clock=new(DateTimeOffset.UtcNow);
        public SubmarineDisplayIndex? TimingIndex;
        public string TimingHold="";
        public void Advance()
        {
            Stops.Dequeue();
            Clock.Discard();
        }
        public readonly SharedCharacter? Starter = starter;
        public AutoVisitHistory Visits=new();
        public bool VenturesRequested;
        public SharedCharacter? BellOperator;
        public WorldAvailability? WorldStatus;
        public bool Returning;
        public readonly FleetReturnRetry ReturnRetry = new();
        public int Total = stops.Length;
        public readonly HashSet<string> Retried = new();
        public string Switching = "";
        public readonly HashSet<string> FinishedCompanies = new();
        public bool RunningFleet;
        public int Visited;
        public long StartedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        public readonly Dictionary<string,SharedCharacter> Operators = stops.DistinctBy(c=>c.FcId).ToDictionary(c=>c.FcId);
        public readonly Dictionary<string,(DateTimeOffset At, Dictionary<string,long> Timers)> WorkshopTimers = new();
        public readonly HashSet<(string Fc,string Vessel,long Return)> Rechecked = new();
        public bool CatchingUp;
        public long? NextReturn;
        public DateTimeOffset Deadline = DateTimeOffset.UtcNow.AddMinutes(6);
    }

    private sealed class SubmarineWindow : Window
    {
        private readonly Plugin plugin;
        internal SubmarineWindow(Plugin plugin) : base("Submarines · Equinox")
        {
            this.plugin = plugin;
            Size = new(510, 560);
            Flags |= ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
            SizeConstraints = new() { MinimumSize = new(360,260), MaximumSize = new(float.MaxValue) };
            SizeCondition = ImGuiCond.FirstUseEver;
            RespectCloseHotkey = false;
        }
        public override void Draw()=>plugin.MeasureWindow(WindowName,DrawContent);
        private void DrawContent()=>plugin.DrawWindowWithLauncher(plugin.DrawSubmarineWindow, contentFlags: ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        public override void PostDraw() => HandleNativeCollapse(this, () => plugin.MinimizeLauncher("Submarines"));
    }

    private static bool BeginFleetTab(string label,float reserve=0,ImGuiTabItemFlags flags=ImGuiTabItemFlags.None)
    {
        if (!ImGui.BeginTabItem(label,flags)) return false;
        var height=Math.Max(ImGui.GetFrameHeight(),ImGui.GetContentRegionAvail().Y-reserve);
        if (ImGui.BeginChild("body##"+label,new System.Numerics.Vector2(0,height),false)) return true;
        EndFleetTab();
        return false;
    }

    private static void EndFleetTab()
    {
        ImGui.EndChild();
        ImGui.EndTabItem();
    }

    private float fleetHeaderHeight;

    private void DrawFleetWindowHeader()
    {
        // One stable set of controls for every tab. Expanded plans and long
        // status messages scroll here without pushing the tab bar off screen.
        float line=ImGui.GetFrameHeightWithSpacing();
        float available=ImGui.GetContentRegionAvail().Y;
        float limit=Math.Max(line,available*.45f);
        float height=Math.Min(limit,fleetHeaderHeight>0?fleetHeaderHeight:line*4);
        bool visible=ImGui.BeginChild("fleet-window-header",new System.Numerics.Vector2(0,height),false);
        try
        {
            if(!visible)return;
            float top=ImGui.GetCursorPosY();
            DrawSubmarineHeaderControls();
            fleetHeaderHeight=Math.Max(line,MathF.Ceiling(ImGui.GetCursorPosY()-top));
        }
        finally{ImGui.EndChild();}
    }

    private void DrawSubmarineWindow()
    {
        // Keep the tab strip fixed. At small sizes the page can scroll past
        // its filters and summaries to reach the tables and nested tabs.
        static bool BeginPage(string label,int rows,ImGuiTabItemFlags flags=ImGuiTabItemFlags.None)
        {
            if(!ImGui.BeginTabItem(label,flags))return false;
            float minimum=rows*ImGui.GetFrameHeightWithSpacing();
            if(ImGui.GetContentRegionAvail().Y<minimum)
                ImGui.SetNextWindowContentSize(new System.Numerics.Vector2(0,minimum));
            if(ImGui.BeginChild("fleet-page##"+label,System.Numerics.Vector2.Zero,false))return true;
            EndFleetTab();
            return false;
        }

        AdvanceWorldPrices();
        var spacing=ImGui.GetStyle().ItemSpacing;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing,new System.Numerics.Vector2(spacing.X,Math.Min(2,spacing.Y)));
        var padding=ImGui.GetStyle().FramePadding;
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,new System.Numerics.Vector2(padding.X,Math.Min(padding.Y,2)));
        DrawFleetWindowHeader();
        ImGui.Separator();
        if (ImGui.BeginTabBar("fleet-window"))
        {
            if (BeginPage("Fleets",16))
            {
                DrawSubmarines(standalone: true);
                EndFleetTab();
            }
            if (BeginPage("Voyage planner",10,plannerFocus ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
            {
                plannerFocus = false;
                DrawVoyagePlanner();
                EndFleetTab();
            }
            if (BeginPage("Loot",6,lootFocus ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
            {
                lootFocus=false;
                DrawFleetLoot();
                EndFleetTab();
            }
            if (BeginFleetTab("Manage FCs"))
            {
                DrawFcManagement();
                EndFleetTab();
            }
            if (BeginPage("Activity & errors",6))
            {
                if (fleetErrors == null)
                {
                    fleetActivity = config.VoyageHistory.AsEnumerable().Reverse().ToArray();
                    fleetErrors = fleetActivity.Where(SubmarineVoyagePolicy.IsActivityError).ToArray();
                    fleetAlwaysActivity = fleetActivity.Where(SubmarineVoyagePolicy.IsAlwaysOnEntry).ToArray();
                    fleetAlwaysErrors = fleetErrors.Where(SubmarineVoyagePolicy.IsAlwaysOnEntry).ToArray();
                }
                ImGui.Checkbox("Errors only", ref fleetErrorsOnly);
                SameLineIfFits(ImGui.GetFrameHeight()+ImGui.GetStyle().ItemInnerSpacing.X+ImGui.CalcTextSize("Always ON only").X);
                ImGui.Checkbox("Always ON only", ref fleetAlwaysOnly);
                var entries = (fleetAlwaysOnly, fleetErrorsOnly) switch
                {
                    (true, true) => fleetAlwaysErrors,
                    (true, false) => fleetAlwaysActivity,
                    (false, true) => fleetErrors,
                    _ => fleetActivity
                };
                string count=fleetErrorsOnly ? $"{entries.Length} errors & skips" : $"{entries.Length} entries · newest first";
                SameLineIfFits(ImGui.CalcTextSize(count).X);
                ImGui.TextDisabled(count);
                if(ImGui.BeginChild($"fleet-entries-{fleetErrorsOnly}-{fleetAlwaysOnly}",System.Numerics.Vector2.Zero,false))
                {
                    ImGui.Separator();
                    if (entries.Length == 0) ImGui.TextDisabled(fleetErrorsOnly ? "No recorded errors or skips." : "No recorded activity.");
                    foreach (var entry in entries) ImGui.TextWrapped(entry);
                }
                ImGui.EndChild();
                EndFleetTab();
            }
            ImGui.EndTabBar();
        }
        ImGui.PopStyleVar(2);
    }

    private void LogVoyage(string vessel, string message, bool alwaysOn = false)
    {
        var who = Player.IsLoaded ? Player.CharacterName : fleetTour?.Label ?? "Submarines";
        AnnounceVoyageAction(who, vessel, message);
        fleetErrors = null;
        var marker = alwaysOn || (fleetWatch?.Run is {} watched && watched == fleetTour)
            ? SubmarineVoyagePolicy.AlwaysOnMarker : "";
        config.VoyageHistory.Add($"{DateTimeOffset.Now:g} · {who}{(vessel.Length > 0 ? " · " + vessel : "")} · {message}{marker}");
        if (config.VoyageHistory.Count > 200) config.VoyageHistory.RemoveRange(0, config.VoyageHistory.Count - 200);
        SaveConfiguration();
    }

    private void DrawFleetScope(SharedPerson person, string? account, SubmarineDisplayIndex index)
    {
        if (fleetTour != null || fleetRun != null) return;
        IEnumerable<SharedCharacter> Members() => person.Characters.Where(c => c.FcMember != false && c.FcId.Length > 0 && c.FcId != "0"
            && (account == null || SharedCharacterGrouping.AccountKey(c) == account));
        if (account != null)
        {
            if (ImGui.SmallButton("Start account run")) WithPairedVoyages(() => StartFleetTour(person, Members()));
            ImGui.SameLine();
        }
        if (ImGui.SmallButton("Set all voyages…")) ImGui.OpenPopup("bulk-voyage");
        if (!ImGui.BeginPopup("bulk-voyage")) return;
        foreach (var mode in VoyageOptions())
        {
            bool autoGil=mode==SubmarineProgression.Best;
            var selected = ImGui.Selectable(autoGil?"BEST · Auto gil/day for each submarine":mode);
            if(autoGil)HoverBestOrder();else HoverVoyageLoot(ResolveVoyagePlan(mode));
            if (!selected) continue;
            foreach (var member in Members().DistinctBy(c => c.FcId))
            {
                var names = index.Direct.GetValueOrDefault(member.FcId)?.Submarines.Select(s => s.Name)
                    ?? index.FleetCache(member)?.Data.Submarines.Select(s => s.Name) ?? [];
                foreach (var name in names) config.VoyageOrders[member.FcId + "/" + name] = mode;
            }
            VoyageEdited();
        }
        ImGui.EndPopup();
    }

    private bool InFleetRound(FleetRun run,string name,long returns,DateTimeOffset now) =>
        fleetTour is not { CatchingUp:true } tour || run.Collected.Contains(name) || run.NewVessels.Contains(name) || run.WeeklyNames.Contains(name) ||
        SubmarineVoyagePolicy.ReturnedDuringRound(tour.StartedAt,now.ToUnixTimeSeconds(),returns);

    private Dictionary<string,long> TourTimers(FleetTour tour, SubmarineDisplayIndex? index, string fc, DateTimeOffset now) =>
        RecordedTourTimers(tour.WorkshopTimers,index,fc,now);

    private Dictionary<string,long> RecordedTourTimers(Dictionary<string,(DateTimeOffset At,Dictionary<string,long> Timers)> workshopTimers,
        SubmarineDisplayIndex? index,string fc,DateTimeOffset now,bool prune=true)
    {
        bool Enabled(string name) => Order(fc,name) != "Off";
        var timers = index?.RecordedTimers(fc,Enabled,now.ToUnixTimeSeconds()) ?? new Dictionary<string,long>();
        if (workshopTimers.TryGetValue(fc,out var live) &&
            (index?.Direct.GetValueOrDefault(fc) is not {} shared || live.At >= shared.At))
        {
            foreach (var (name,time) in live.Timers)
                if (Enabled(name) && !(index?.CompanyCaches.GetValueOrDefault(fc) is {} cache && cache.ImportedAt > live.At &&
                    timers.GetValueOrDefault(name) > Math.Max(now.ToUnixTimeSeconds(),time))) timers[name] = time;
        }
        if(savedVoyageWaits.Count>0){
            foreach(var name in timers.Keys.ToArray()){
                if(!savedVoyageWaits.TryGetValue((fc,name),out var wait))continue;
                if(timers[name]!=wait.Return && timers[name]>0){
                    if(prune)savedVoyageWaits.Remove((fc,name));
                    continue;
                }
                // A collected vessel has no native timer. Keep one stable due
                // time until a workshop visit releases it, including cancelled waits.
                if(wait.Released==0 && (!config.AutoFitSubmarineUpgrades || Handoff(fc)!=null ||
                    Order(fc,name)!=wait.Order || Order(fc,wait.Partner)!=wait.Other ||
                    wait.Paths!=WaitPaths(wait.Order,wait.Other) ||
                    !timers.TryGetValue(wait.Partner,out var partnerTime) || partnerTime!=wait.Until)){
                    wait=wait with{Released=Math.Min(wait.Until,now.ToUnixTimeSeconds())};
                    if(prune)savedVoyageWaits[(fc,name)]=wait;
                }
                timers[name]=wait.Released>0?wait.Released:wait.Until;
            }
        }
        if(weeklyReturns.Count>0){
            foreach(var name in timers.Keys.ToArray()){
                if(!weeklyReturns.TryGetValue((fc,name),out var wait))continue;
                if(timers[name]!=wait.Return || wait.Until<=now.ToUnixTimeSeconds() ||
                    Handoff(fc) is not {Weekly:true,ShareParts:true} current || current.WeeklyFrom!=wait.Anchor ||
                    current.WaitKey(now.ToUnixTimeSeconds())!=wait.Mask || LevelSetting(fc)!=wait.Level ||
                    Order(fc,name)=="Off" || Order(fc,wait.Partner)=="Off" ||
                    (timers.TryGetValue(wait.Partner,out var other) && other!=wait.Until))
                {
                    if(prune)weeklyReturns.Remove((fc,name));
                }
                else timers[name]=wait.Until;
            }
        }
        return timers;
    }

    private static void QueueFleetReturn(FleetTour tour, SharedCharacter target)
    {
        tour.Stops.Enqueue(target);
        tour.Total++;
        // A workshop retry must leave the active operator at the head until
        // Advance has consumed that visit and checked that character's bell.
        if(tour.RunningFleet)return;
        var ordered = tour.Stops.OrderBy(SubmarineVoyagePolicy.RoleOrder).ToArray();
        tour.Stops.Clear();
        foreach (var c in ordered) tour.Stops.Enqueue(c);
    }

    private void StartFleetTour(SharedPerson person, IEnumerable<SharedCharacter> members, bool alwaysOn = false)
    {
        var current = CurrentSharedCharacter();
        if (Player.IsLoaded && current?.ContentId != Player.ContentId.ToString())
        {
            fleetMessage = "Waiting to identify the starting character. Try Start again once the roster is ready.";
            return;
        }
        if (ArtisanReturnActive || VentureBusy && !(alwaysOn && WaitingForVentureFleet) || titleLoginProbe.Active || loginMenuReturn.Active || assignedLogin != null || estateTrip != null || estateHomeReturn != null || nativeWorldTrip != null || workshopRunning || retainerAdventure != null || houseEntryRun != null)
        {
            fleetMessage = "Finish active travel or workshop work before starting the fleet run.";
            return;
        }
        var stops = FleetStops(person,members,current,alwaysOn);
        if (stops.Length == 0) return;
        var paused = alwaysOn ? PausedAutoVentures : null;
        fleetTour = new(config.PairingKey, person.Id, person.Name, paused?.Origin??current, stops);
        if(paused!=null)fleetTour.Visits=paused.Visits;
        PauseFleetDialogue(true);
        fleetMessage = $"Starting {person.Name} · {stops.Select(c => c.FcId).Distinct().Count()} workshops";
        LogVoyage("", fleetMessage,alwaysOn);
    }

    private SharedCharacter[] FleetStops(SharedPerson person,IEnumerable<SharedCharacter> members,
        SharedCharacter? current,bool alwaysOn)
    {
        var mode = ReadCharacterLoginMode(true);
        var source = CurrentCharacterSwitchScope(mode, true);
        if (mode == CharacterLoginMode.Unavailable || source.PersonId != person.Id || source.AccountId.Length == 0)
        {
            fleetMessage = "Select this person's verified service account to start their fleet run.";
            return [];
        }
        var stops = new List<SharedCharacter>();
        var readiness=new Dictionary<string,bool?>();
        foreach (var fc in members.Where(c => c.FcMember != false && c.FcId.Length > 0 && c.FcId != "0").GroupBy(c => c.FcId))
        {
            if (!config.AutoRegisterSubmarines && !config.VoyageOrders.Any(p => p.Key.StartsWith(fc.Key + "/", StringComparison.Ordinal) && p.Value != "Off")) continue;

            var alternatives=person.Characters.Where(c=>c.FcMember!=false && c.FcId==fc.Key &&
                FleetOperator(c).VerifiedVoyages);
            var candidates = fc.Concat(alternatives).DistinctBy(c=>c.Id).Where(c => c.Id == current?.Id || (current != null ? GardenServiceAccount(c) >= 0
                : LoginRelationship(c, source, CharacterSwitchScope(c.Id)) != CharacterLoginRelationship.Unverified)).ToArray();
            candidates=candidates.Where(c=>FleetOperator(c).Voyages).ToArray();
            foreach(var c in candidates) readiness[c.Id]=FleetOperator(c).VerifiedVoyages;
            if (candidates.Length > 0) stops.AddRange(candidates);
            else LogVoyage("", "Skipped " + fc.First().Name + "'s fleet · no eligible submarine operator on this login",alwaysOn);
        }
        if(stops.Count==0){fleetMessage="No configured fleets with a verified login in this selection.";return [];}
        var prepared=new HashSet<string>();
        if(config.AutoRegisterSubmarines && GetFleetView() is {} kits)
            foreach(var slot in KnownKits(kits.Index,true))
                if(slot.Supplied && slot.Holder is {Registration:true} holder &&
                    (!slot.Upgrade || config.AutoUpgradeSharkBridge))prepared.Add(holder.Owner);
        return stops
            .OrderByDescending(c=>prepared.Contains(c.Id))
            .ThenByDescending(c=>readiness[c.Id]==true)
            .ThenByDescending(c=>config.AutoRegisterSubmarines && FleetOperator(c).Registration)
            .ThenByDescending(c=>c.Id==current?.Id)
            .ThenByDescending(c=>c.AccountId==source.AccountId)
            .ThenBy(SubmarineVoyagePolicy.RoleOrder)
            .ThenByDescending(c => KnownFleetAccess(c).Launch == true)
            .ThenByDescending(c => KnownFleetAccess(c).ChestMask is > 0)
            .ToArray();
    }

    private void StopAllFleets()
    {
        if(fleetTour!=null && (ventureRequest?.AfterFleet==fleetTour || ventureRequest?.Joint==true))ventureRequest=null;
        if (fleetWatch is {} watch && (watch.Run != null || watch.Preparing))
        {
            LogVoyage("", "Always ON monitoring stopped · "+
                (watch.Pairing==config.PairingKey?"manual stop":"pairing changed"), true);
            fleetWatch = null;
        }
        voyageStart = null;
        if (fleetTour?.Switching is { Length: > 0 } id)
        {
            if (assignedLogin?.Target.Id == id) CancelAssignedLogin("Submarine run stopped.");
            if (titleLoginProbe.Target?.Id == id) StopTitleLoginCheck("Submarine run stopped.");
        }
        if (fleetRun == null) LogVoyage("", "Stopped.");
        fleetTour = null;
        EndFleet("Stopped.");
    }

    private void SkipFleetVessel(FleetRun run, string reason)
    {
        if (fleetSceneArmed) ResetWorkshopCutscene();
        if (run.Only != null)
        {
            if (run.Step != FleetStep.Vessel && !run.RepairWindowOwned) { EndFleet("Skipped · " + reason); return; }
            // A single-vessel run also owns its open vessel menu. Unwind it before stopping.
            run.FinishAfterRecovery = "Skipped · " + reason;
            fleetMessage = run.FinishAfterRecovery;
            run.Step = FleetStep.Recover;
            run.Deadline = DateTimeOffset.UtcNow.AddSeconds(35);
            return;
        }
        run.HadSkippedVessel = true;
        LogVoyage(run.Vessel, "Skipped · " + reason);
        fleetMessage = "Skipping " + run.Vessel + " · " + reason;
        run.Vessel = "";
        run.Point = 0;
        run.LastDistance = "";
        // A preflight skip occurs before a vessel menu is opened.
        if (run.Step != FleetStep.Select) run.Step = FleetStep.Recover;
        run.Deadline = DateTimeOffset.UtcNow.AddSeconds(35);
    }

    private static unsafe bool FleetBagsLoaded()
    {
        var inventory = InventoryManager.Instance();
        if (inventory == null) return false;
        for (int bag = 0; bag < 4; bag++)
        {
            var container = inventory->GetInventoryContainer((InventoryType)bag);
            if (container == null || !container->IsLoaded || container->Size != 35) return false;
        }
        return true;
    }

    // Leave only the voyage panel's menus before another vessel or a logout.
    private unsafe bool CloseFleetMenus(DateTimeOffset now)
    {
        if (!OwnFleetWorkshop()) return true;
        if (now < fleetMenuNext) return false;
        if (fleetRun is { RepairWindowOwned: true } repairing)
        {
            var dialog = (FFXIVClientStructs.FFXIV.Client.UI.AddonSelectYesno*)SellerAddon("SelectYesno");
            if (dialog != null)
            {
                // On recovery, dismiss only the pending repair for this component.
                var shown = dialog->PromptText == null ? "" : TravelMenuText(dialog->PromptText->NodeText.StringPtr) ?? "";
                bool Owned(string text) => SubmarineVoyagePolicy.MatchesRepairPrompt(text, repairing.RepairConfirmation)
                    || SubmarineVoyagePolicy.MatchesEnglishRepair(text, repairing.RepairComponent, repairing.RepairCost);
                if ((Owned(shown) || Owned(FleetText((FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase*)dialog, 0)))
                    && NativeEventButton((FFXIVClientStructs.FFXIV.Component.GUI.AtkUnitBase*)dialog, dialog->NoButton))
                    fleetMenuNext = now.AddSeconds(1);
                return false;
            }
            var parts = VoyagePartsAddon();
            if (parts != null)
            {
                FleetCallback(parts, 5);
                fleetMenuNext = now.AddSeconds(1);
                return false;
            }
            repairing.RepairWindowOwned = false;
        }
        foreach (var name in new[] { "AirShipExplorationDetail", "AirShipExploration", "SubmarineExplorationMapSelect", "AirShipExplorationResult" })
        {
            var addon = SellerAddon(name);
            if (addon == null) continue;
            FleetCallback(addon, name == "AirShipExplorationResult" ? 0 : -1);
            fleetMenuNext = now.AddSeconds(1);
            return false;
        }
        var menu = SellerAddon("SelectString");
        if (menu == null) return true;
        var choices = TransportChoices(menu);
        if (!IsVoyagePanel(Targets.Target) && !WorkflowLogoutGate.ManagementMenu(choices)) return true;
        var back = WorkflowLogoutGate.ExitChoice(choices);
        if (back >= 0) SelectTravelChoice(menu, back);
        fleetMenuNext = now.AddSeconds(1);
        return false;
    }

    private void FinishTour(FleetTour tour,string returnStatus = "")
    {
        fleetMessage = tour.Visited == 0 ? tour.Label + " · no workshops visited." : tour.Label + " · fleet run finished.";
        if (tour.NextReturn is long next) fleetMessage += " Next recorded return: " + DateTimeOffset.FromUnixTimeSeconds(next).ToLocalTime().ToString("g") + ".";
        if (returnStatus.Length > 0) fleetMessage += " " + returnStatus;
        fleetMessage += " See Activity & errors.";
        LogVoyage("", fleetMessage);
        FinishWatchedFleet(tour,returnStatus);
        fleetTour = null;
        PauseFleetDialogue(false);
    }

    private void TickFleetTour(DateTimeOffset now)
    {
        TickVoyageSharing(now);
        if(fleetRun!=null && Reconnecting(fleetRun))return;
        if (fleetTour is not {} tour || now < fleetTourNext) return;
        if((ventureRequest?.AfterFleet==tour || ventureRequest?.Joint==true) && now>=tour.Deadline)
        {
            ventureRequest=null;
            LogVoyage("","Venture settings timed out · continuing the submarine tour");
            tour.Deadline=now.AddMinutes(6);
        }
        if(VentureWithFleet){if(ventureRun?.Request.Joint==true)tour.Deadline=now.AddMinutes(6);return;}
        if(tour.BellOperator!=null)
        {
            tour.BellOperator=null;
            tour.Deadline=now.AddMinutes(6);
        }
        fleetTourNext = now.AddMilliseconds(500);
        tour.TimingHold="";
        if (tour.Pairing != config.PairingKey)
        { StopAllFleets(); return; }
        if(fleetRun==null && Player.IsLoaded && (ArtisanDepartureWait(now) ?? GatheringDepartureWait(now)) is {} gathering)
        {
            tour.Deadline=now.AddMinutes(6);
            tour.TimingHold="Current task";
            fleetMessage=gathering;
            return;
        }
        tour.WorldStatus=WorldAvailability.ForTour(tour.WorldStatus,availability,now);
        if(tour.WorldStatus==null)
        {
            tour.TimingHold="World status";
            fleetMessage=WorldStatusWait(now);
            tour.Deadline=now.AddMinutes(6);
            return;
        }
        if (Conditions[ConditionFlag.InCombat] || Conditions[ConditionFlag.BoundByDuty])
        {
            tour.Deadline = now.AddMinutes(6);
            tour.TimingHold="Combat or duty";
            fleetMessage = "Fleet run paused until combat or duty ends";
            return;
        }
        if (fleetRun != null) return;
        PauseFleetDialogue(true);
        if (tour.RunningFleet)
        {
            var visited=tour.Stops.Peek();
            tour.Advance();
            tour.RunningFleet = false;
            tour.Deadline = now.AddMinutes(6);
            if(TryJointVentures(tour,visited,now))return;
        }
        if (tour.Stops.Count == 0 && !tour.Returning)
        {
            var view = GetFleetView();
            if (submarineDisplayCache.Busy)
            {
                fleetMessage = "Reading recorded voyage timers";
                return;
            }
            tour.CatchingUp = true;
            tour.NextReturn = null;
            if(fleetWatch is {} watch && watch.Run==tour &&
                config.SharedRoster?.People.FirstOrDefault(p=>p.Id==tour.Person) is {} person &&
                view!=null && CurrentSharedCharacter() is {} logged && logged.ContentId==Player.ContentId.ToString() &&
                person.Characters.Any(c=>c.Id==logged.Id))
            {
                // The initial watch queue only contained the FCs due at departure.
                // Include all enabled FCs and prefer live workshop readings over older sync data.
                var ready=WatchReturns(watch,person,view.Index,now,out tour.NextReturn,out _,tour);
                var companies=AutoVisitHistory.NewCompanies(ready,tour.Rechecked);
                if(companies.Count>0)
                {
                    var added=FleetStops(person,person.Characters.Where(c=>companies.Contains(c.FcId)),logged,true);
                    tour.StartedAt=Math.Min(tour.StartedAt,ready.Where(r=>companies.Contains(r.Fc)).Min(r=>r.Return));
                    foreach(var member in added.OrderBy(c=>c.FcId==tour.Starter?.FcId && c.FcId!=logged.FcId))
                    {
                        tour.FinishedCompanies.Remove(member.FcId);
                        tour.Operators.TryAdd(member.FcId,member);
                        tour.Stops.Enqueue(member);
                        tour.Total++;
                    }
                }
                fleetMessage=$"Rechecked all monitored voyage timers · {tour.Stops.Select(c=>c.FcId).Distinct().Count()} workshops due";
                LogVoyage("",fleetMessage);
            }
            else
            {
                int checkedVessels = 0;
                foreach (var (fc, targetOperator) in tour.Operators)
                {
                    var timers = TourTimers(tour,view?.Index,fc,now);
                    checkedVessels += timers.Count;
                    bool due = false;
                    foreach (var (name, returns) in timers)
                    {
                        if (returns > now.ToUnixTimeSeconds())
                            tour.NextReturn = Math.Min(tour.NextReturn ?? long.MaxValue,returns);
                        else if (SubmarineVoyagePolicy.ReturnedDuringRound(tour.StartedAt,now.ToUnixTimeSeconds(),returns)
                            && tour.Rechecked.Add((fc,name,returns))) due = true;
                    }
                    if (!due) continue;
                    tour.FinishedCompanies.Remove(fc);
                    QueueFleetReturn(tour,targetOperator);
                }
                fleetMessage = $"Rechecked recorded voyage timers · {checkedVessels} enabled submarines · {tour.Stops.Count} workshops to revisit";
                LogVoyage("",fleetMessage);
            }
            if (tour.Stops.Count > 0)
            {
                tour.Deadline = now.AddMinutes(6);
                return;
            }
            if (ContinueAfterFleet(tour,now)) return;
            if (tour.Starter == null || Player.IsLoaded && Player.ContentId.ToString() == tour.Starter.ContentId)
            { FinishTour(tour); return; }
            tour.Returning = true;
            if(Player.IsLoaded)tour.ReturnRetry.RememberSource(Player.ContentId);
            tour.Switching = "";
            tour.Deadline = now.AddMinutes(6);
            fleetMessage = $"Returning to starting character {tour.Starter.Name} @ {tour.Starter.World}";
            LogVoyage("", fleetMessage);
        }
        var target = tour.Returning ? tour.Starter! : tour.Stops.Peek();
        if (!tour.Returning && tour.FinishedCompanies.Contains(target.FcId))
        {
            tour.Advance();
            tour.Deadline = now.AddMinutes(6);
            return;
        }
        void Skip(string reason)
        {
            if (tour.Switching.Length > 0 && assignedLogin?.Target.Id == target.Id) CancelAssignedLogin(reason);
            if (tour.Switching == target.Id && titleLoginProbe.Target?.Id == target.Id) StopTitleLoginCheck(reason);
            if (tour.Returning && fleetWatch is {} activeWatch && activeWatch.Run == tour)
            {
                // The successful work is complete. Only retry the final login.
                // Retain ownership of the paused tasks and don't enqueue a new
                // fleet from the last operator in the meantime.
                tour.ReturnRetry.Defer(now);
                tour.Switching = "";
                tour.Deadline = tour.ReturnRetry.RetryAt.AddMinutes(6);
                tour.WorldStatus = null;
                fleetMessage = activeWatch.Status =
                    $"Return to {target.Name} delayed · retry at {tour.ReturnRetry.RetryAt.ToLocalTime():HH:mm:ss} · {reason}";
                LogVoyage("",fleetMessage);
                return;
            }
            LogVoyage("", $"Skipped {target.Name} @ {target.World} · {reason}");
            if (tour.Returning)
            {
                FinishTour(tour,$"Return to {target.Name} failed · {reason}");
                return;
            }
            tour.Advance();
            tour.Switching = "";
            tour.Deadline = now.AddMinutes(6);
        }
        if(tour.Returning && fleetWatch?.Run==tour)
        {
            var roster=config.SharedRoster?.People.FirstOrDefault(p=>p.Id==tour.Person);
            bool verified=ulong.TryParse(target.ContentId,out var id) && id!=0 &&
                roster?.Characters.Any(c=>AutoVisitHistory.SameLogin(target,c))==true;
            if(verified && Player.IsLoaded && Player.ContentId.ToString()==target.ContentId &&
                CurrentSharedCharacter() is {} arrived && AutoVisitHistory.SameLogin(target,arrived) &&
                assignedLogin==null && !titleLoginProbe.Active &&
                !Conditions[ConditionFlag.BetweenAreas] && !Conditions[ConditionFlag.BetweenAreas51] &&
                !Conditions[ConditionFlag.LoggingOut] && character==Player.ContentId && now>=characterReadyAt)
            {
                LogVoyage("", $"Returned to {target.Name} @ {target.World}.");
                FinishTour(tour);
                return;
            }
            if(!verified)
            {
                fleetMessage="Return pending · waiting for the original character and account to be verified";
                return;
            }
            if(tour.ReturnRetry.Failures>0 && tour.Switching.Length==0)
            {
                if(now<tour.ReturnRetry.RetryAt)return;
                var scope=CurrentCharacterSwitchScope(ReadCharacterLoginMode());
                var busy=assignedLogin!=null || titleLoginProbe.Active || Conditions[ConditionFlag.LoggingOut] ||
                    Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] ||
                    VisibleFollowAddon("SelectYesno") || VisibleFollowAddon("SelectOk") || VisibleFollowAddon("Talk") ||
                    WorkflowTravelActive() || TraderRunning;
                if(!tour.ReturnRetry.Allowed(Player.IsLoaded?Player.ContentId:0,id,Player.IsLoaded,
                    verified,scope.PersonId==tour.Person && !string.IsNullOrEmpty(scope.AccountId),busy,now))
                {
                    fleetMessage="Return pending · waiting for a verified login and clear game windows";
                    tour.Deadline=now.AddMinutes(6);
                    return;
                }
            }
        }
        if (now > tour.Deadline) { Skip("Character or workshop menu timed out"); return; }
        if (tour.Switching.Length > 0 && assignedLogin == null && assignedLoginError.Length > 0) { Skip(assignedLoginError); return; }
        if (Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] || assignedLogin != null || titleLoginProbe.Active) return;
        var current = CurrentSharedCharacter();
        if (current == null && Player.IsLoaded) return;
        if(current?.Id!=target.Id || !tour.Returning){
            string? restriction;
            if(tour.Returning) restriction=LoginRestriction(target);
            else
            {
                // The next operator may already be visiting another region. Switching
                // characters does not itself move the operator back to their workshop.
                var visiting=current?.Id==target.Id ? WorldName(Player.CurrentWorld.RowId) : LastObservedLoginWorld(target);
                restriction=WorkshopReturnRestriction(target.World,visiting);
            }
            if(restriction!=null){Skip(restriction);return;}
        }
        var mode = ReadCharacterLoginMode();
        if (mode == CharacterLoginMode.Unavailable) return;
        if (current == null && tour.Switching.Length > 0) { Skip(characterTravelStatus); return; }
        var source = CurrentCharacterSwitchScope(mode);
        if (string.IsNullOrEmpty(source.PersonId)) { fleetMessage = "Waiting to identify the current login"; return; }
        if (source.PersonId != tour.Person)
        {
            tour.Deadline = now.AddMinutes(6);
            tour.TimingHold="Waiting for login";
            fleetMessage = $"Fleet run paused · waiting for {tour.Label}’s login";
            return;
        }
        if (!tour.Returning)
        {
            var view = GetFleetView();
            if (submarineDisplayCache.Busy) { fleetMessage = "Reading recorded voyage timers"; return; }
            tour.TimingIndex=view?.Index;
            var earliest = view?.Index.NextEnabledReturn(target.FcId, name => Order(target.FcId, name) != "Off", now.ToUnixTimeSeconds());
            if (tour.CatchingUp && (!TourTimers(tour,view?.Index,target.FcId,now).Values.Any(
                t => SubmarineVoyagePolicy.ReturnedDuringRound(tour.StartedAt,now.ToUnixTimeSeconds(),t))))
            {
                bool arrived=tour.Switching==target.Id && current?.Id==target.Id;
                tour.Advance();
                tour.Switching = "";
                if(arrived)TryJointVentures(tour,target,now);
                return;
            }
            var rights = FleetOperator(target);
            if (!rights.Voyages) { Skip("Submarine operator unavailable"); return; }
            var registrationCost = !tour.CatchingUp && config.AutoRegisterSubmarines && rights.Registration ? view?.Index.NextRegistrationCost(target.FcId) : null;
            if (registrationCost is int cost && current?.Id == target.Id && !OwnFleetWorkshop())
            {
                if (!FleetBagsLoaded()) return;
                if (!config.RestockSubmarinesFromChest && !CanSupplyUpgrade(cost) && MissingRegistrationSupplies(cost) is {} missing)
                {
                    registrationCost = null;
                    if (earliest == null || earliest > now.ToUnixTimeSeconds())
                        LogVoyage("", "Skipped registration · " + missing+" in bags · FC chest restocking off");
                }
            }
            if (!tour.CatchingUp && registrationCost == null && (earliest == null || earliest > now.ToUnixTimeSeconds()))
            {
                if (earliest == null) LogVoyage("", $"{target.Name} @ {target.World} · No recorded timer for an enabled submarine");
                bool arrived=tour.Switching==target.Id && current?.Id==target.Id;
                tour.Advance();
                tour.Switching = "";
                tour.Deadline = now.AddMinutes(6);
                if(arrived)TryJointVentures(tour,target,now);
                return;
            }
        }
        if (current == null)
        {
            if (source.AccountId.Length == 0 || LoginRelationship(target, source, CharacterSwitchScope(target.Id)) == CharacterLoginRelationship.Unverified)
            { Skip("This login has no verified link to the target account"); return; }
            assignedLoginError = "";
            SwitchSharedCharacter(target);
            if (assignedLogin?.Target.Id != target.Id && titleLoginProbe.Target?.Id != target.Id)
            { Skip(characterTravelStatus); return; }
            tour.Switching = target.Id;
            fleetMessage = $"Logging in as {target.Name} @ {target.World}";
            LogVoyage("", fleetMessage);
            return;
        }
        if (current.Id != target.Id)
        {
            if (tour.Switching.Length > 0) { Skip("Login reached a different character"); return; }
            if (!StartAssignedCharacterSwitch(target, allowLinkedAccounts: true)) { Skip(characterTravelStatus); return; }
            tour.Switching = target.Id;
            fleetMessage = $"Switching to {target.Name} @ {target.World}";
            LogVoyage("", fleetMessage);
            return;
        }
        tour.Switching = "";
        if (tour.Returning)
        {
            if (Player.IsLoaded && Player.ContentId.ToString() == target.ContentId)
            {
                LogVoyage("", $"Returned to {target.Name} @ {target.World}.");
                FinishTour(tour);
            }
            return;
        }
        if (current.FcId != target.FcId || current.FcMember == false) { Skip("FC membership changed"); return; }
        StartFleet(null);
        if (fleetRun == null) { Skip(fleetMessage); return; }
        tour.RunningFleet = true;
        tour.Visited++;
        LogVoyage("", "Visiting FC workshop");
    }
}
