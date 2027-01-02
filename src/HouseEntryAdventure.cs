using System.Globalization;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private enum HouseEntryPhase { Refresh, Ready, Login, Home, Yard, Entering, Confirm }
    private sealed record HouseEntryRun(string Board, string Generation, string Pairing, string Filter, DateTimeOffset Started)
    {
        public readonly Queue<HouseEntryStop> Queue = new();
        public readonly AdventureConnectionRecovery Connection = new();
        public HouseEntryPhase Phase;
        public DateTimeOffset Deadline, Next, Sent, EntryStarted, MissingSince, DoorCheck;
        public ulong Actor;
        public int Total, Entered, Recent, Skipped;
        public bool ReturnedToYard;
        public string Progress => Total == 0 ? "" : $"{Math.Min(Total, Total - Queue.Count + 1)}/{Total}";
        public string Summary => $"{Entered} entered · {Recent} green · {Skipped} skipped";
    }

    private HouseEntryRun? houseEntryRun;
    private string houseEntryStatus = "", houseEntryReportBoard = "";
    private readonly List<string> houseEntryReport = new();
    private AdventureBoard? houseEntryPreviewBoard;
    private SharedRoster? houseEntryPreviewRoster;
    private HouseEntryPlan? houseEntryPreview;
    private DateTimeOffset houseEntryPreviewUntil;
    private string HouseEntryFilter() => (adventureFilterAll ? "*" : adventureFilterPerson) +
        "|" + string.Join(",", adventureFilterAccounts.Order());

    private string? HouseEntryBlocked(SharedCharacter c, string current)
    {
        if (c.Id != current && GardenServiceAccount(c) is < 0 or > 15)
            return "Select a verified character on this login.";
        return LoginRestriction(c);
    }

    private HouseEntryPlan PlanHouseEntries(AdventureBoard board, string current, DateTimeOffset now)
    {
        var roster = config.SharedRoster?.People.SelectMany(p => p.Characters).ToArray() ?? [];
        var reasons = new Dictionary<string, string?>();
        return HouseEntryPolicy.Build(board, roster, current, now, c =>
        {
            if (!reasons.TryGetValue(c.Id, out var reason))
                reasons[c.Id] = reason = HouseEntryBlocked(c, current);
            return reason;
        }, WithLocalHouseEntry);
    }

    private void DrawHouseEntries(AdventureBoard board)
    {
        if (houseEntryRun is {} run)
        {
            if (ImGui.Button("Stop house entries")) StopHouseEntries("Stopped by you.");
            ImGui.SameLine();
            ImGui.TextUnformatted(run.Progress + " · " + run.Summary);
            ImGui.TextWrapped(houseEntryStatus);
            return;
        }
        if (!board.Stops.Any(s => s.Tasks.Any(AdventurePolicy.IsHouseVisit))) return;
        if (!ImGui.CollapsingHeader("Automatic house entries")) return;
        var now = DateTimeOffset.UtcNow;
        if (houseEntryPreview == null || !ReferenceEquals(houseEntryPreviewBoard, board) ||
            !ReferenceEquals(houseEntryPreviewRoster, config.SharedRoster) || now >= houseEntryPreviewUntil)
        {
            houseEntryPreview = PlanHouseEntries(board, CurrentSharedCharacter()?.Id ?? "", now);
            houseEntryPreviewBoard = board;
            houseEntryPreviewRoster = config.SharedRoster;
            houseEntryPreviewUntil = now.AddSeconds(2);
        }
        var plan = houseEntryPreview;
        ImGui.TextWrapped($"{plan.Stops.Length} ready · {plan.Recent} green · {plan.Skipped.Length} skipped");
        ImGui.TextWrapped("7-day entry record · travel from day 8 · switches verified characters on this login");
        SameLineIfFits(32);
        WorkshopInfoHint("Green entries are recent. Travel starts at yellow. The route enters each selected house once.");
        ImGui.BeginDisabled(!Player.IsLoaded || !adventureFresh || AdventureSaving || board.Protocol < 2);
        if (ImGui.Button("Start house entries")) StartHouseEntries(board);
        ImGui.EndDisabled();
        if (ImGui.TreeNode("Houses & skip reasons"))
        {
            foreach (var stop in plan.Stops)
                ImGui.TextWrapped(stop.Character.Name + " · " + HouseEntryPolicy.Label(stop.House));
            foreach (var reason in plan.Skipped) ImGui.TextWrapped(reason);
            ImGui.TreePop();
        }
        if (houseEntryReportBoard != board.Id) return;
        if (houseEntryStatus.Length > 0) ImGui.TextWrapped(houseEntryStatus);
        if (houseEntryReport.Count > 0 && ImGui.TreeNode("Last house run"))
        {
            foreach (var line in houseEntryReport) ImGui.TextWrapped(line);
            ImGui.TreePop();
        }
    }

    private string? HouseEntryConflict()
    {
        if (fleetRun != null || fleetTour != null || VentureBusy || retainerAdventure != null ||
            pendingAdventureRestart != null || sellerRun.Running || eventAccountActive ||
            bringTrip != null || questChainActive || deliveryRun.Length > 0 || menuDelivery != null)
            return "Finish the active routine before running house entries.";
        return RetainerWorkBlocker();
    }

    private void StartHouseEntries(AdventureBoard board)
    {
        if (houseEntryRun != null) return;
        houseEntryReport.Clear();
        houseEntryReportBoard = board.Id;
        if (!Player.IsLoaded || CurrentSharedCharacter() == null || !adventureFresh || board.Protocol < 2)
        { houseEntryStatus = "Log in with a paired character and refresh Adventure."; return; }
        if (CurrentIndicatorWork(false) != null || assignedLogin != null || WorkflowTravelActive() ||
            independentMoving || HouseEntryConflict() != null)
        { houseEntryStatus = "Finish the active operation before starting house entries."; return; }
        RememberLoadedLoginAccount();
        var now = DateTimeOffset.UtcNow;
        houseEntryRun = new(board.Id, board.Generation, config.PairingKey, HouseEntryFilter(), now)
            { Actor = Player.ContentId, Deadline = now.AddMinutes(2) };
        nextRosterRead = adventureNext = default;
        houseEntryStatus = "Refreshing selected houses and qualifying entries…";
    }

    private void StopHouseEntries(string reason)
    {
        if (houseEntryRun is not {} run) return;
        houseEntryRun = null;
        houseEntryPreview = null;
        if (run.Phase == HouseEntryPhase.Login && assignedLogin?.Target.Id == run.Queue.Peek().Character.Id)
            CancelAssignedLogin(reason);
        if (run.Phase == HouseEntryPhase.Home && nativeWorldTrip?.Owner == "house-entries")
            StopNativeWorldTravel(reason);
        if (run.Phase is HouseEntryPhase.Yard or HouseEntryPhase.Entering && estateTrip != null)
            StopEstateTravel(reason);
        houseEntryStatus = reason + " " + run.Summary;
        PrintEquinox("House entries · " + houseEntryStatus);
    }

    private void FinishHouseStop(HouseEntryRun run, DateTimeOffset now, string reason, bool entered = false)
    {
        var stop = run.Queue.Dequeue();
        if (entered) run.Entered++; else run.Skipped++;
        houseEntryReport.Add(stop.Character.Name + " · " + HouseEntryPolicy.Label(stop.House) + " · " + reason);
        run.Phase = HouseEntryPhase.Ready;
        run.MissingSince = default;
        run.DoorCheck = default;
        run.ReturnedToYard = false;
        run.Next = now.AddSeconds(1);
        run.Deadline = now.AddMinutes(2);
        if (entered) nextRosterRead = adventureNext = default;
        houseEntryStatus = reason;
        if (run.Queue.Count == 0) StopHouseEntries("Run finished.");
    }

    // A paired FC member might enter while this character is travelling. Refresh once
    // at the door before the normal estate command interacts with it.
    private unsafe bool HouseEntryDoorReady(HouseEntryRun run, EstateTrip trip, DateTimeOffset now)
    {
        if (!config.SyncEnabled || run.Pairing != config.PairingKey || run.Board != adventureSelected ||
            run.Filter != HouseEntryFilter() || run.Actor != Player.ContentId)
        { StopHouseEntries("Character, Adventure, pairing or filters changed."); return false; }
        if (run.DoorCheck == default)
        {
            run.DoorCheck = now;
            nextRosterRead = adventureNext = default;
        }
        if (now - run.DoorCheck > TimeSpan.FromSeconds(45))
        { StopHouseEntries("Could not verify the selected house at the entrance."); return false; }
        if (!gate.OutsideSettled || !adventureFresh || adventureFetched < run.DoorCheck ||
            rosterReadFailed || rosterReceivedAt is not {} received || received < run.DoorCheck || config.SharedRoster == null)
        { estateTravelStatus = "Checking the latest entry and outdoor position"; return false; }
        var board = adventureBoards.FirstOrDefault(b => b.Id == run.Board && b.Generation == run.Generation);
        if (board == null) { StopHouseEntries("Adventure ended or was rebuilt."); return false; }
        var planned = run.Queue.Peek();
        var reason = HouseEntryPolicy.Recheck(planned, FilterAdventure(board),
            config.SharedRoster.People.SelectMany(p => p.Characters).ToArray(), now, WithLocalHouseEntry, out _);
        if (reason == null && (CurrentSharedCharacter()?.Id != planned.Character.Id ||
            !HouseEntryPolicy.Matches(planned.House, trip.Destination) ||
            !HouseEntryPolicy.Matches(planned.House, AddressOf(EstateDestinationHouse(trip.Property)))))
            reason = "Character or estate changed during travel";
        if (reason == null) return true;
        StopEstateTravel(reason);
        FinishHouseStop(run, now, reason);
        return false;
    }

    private unsafe void TickHouseEntries(DateTimeOffset now)
    {
        if (houseEntryRun is not {} run || now < run.Next) return;
        run.Next = now.AddMilliseconds(300);
        try
        {
            if (!config.SyncEnabled || run.Pairing != config.PairingKey || run.Board != adventureSelected ||
                run.Filter != HouseEntryFilter())
            { StopHouseEntries("Adventure, pairing or filters changed."); return; }
            if (now > run.Deadline)
            { StopHouseEntries("Timed out. " + houseEntryStatus); return; }
            if (HouseEntryConflict() is {} conflict) { StopHouseEntries(conflict); return; }
            if (Conditions[ConditionFlag.InCombat] || Conditions[ConditionFlag.BoundByDuty])
            { StopHouseEntries("Stopped for combat or duty."); return; }

            var board = adventureBoards.FirstOrDefault(b => b.Id == run.Board && b.Generation == run.Generation);
            if (adventureFresh && board == null) { StopHouseEntries("Adventure ended or was rebuilt."); return; }
            if (run.Phase == HouseEntryPhase.Login && assignedLogin != null)
            { houseEntryStatus = characterTravelStatus; return; }
            if (run.Phase == HouseEntryPhase.Login && assignedLoginError.Length > 0)
            { StopHouseEntries(assignedLoginError); return; }
            if (run.Phase == HouseEntryPhase.Home && nativeWorldTrip != null)
            { houseEntryStatus = nativeTravelStatus; return; }
            if (!Player.IsLoaded || Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51]) return;
            var current = CurrentSharedCharacter();
            if (current == null) return;
            if (run.Phase == HouseEntryPhase.Login)
            {
                if (current.Id != run.Queue.Peek().Character.Id) { StopHouseEntries("Unexpected character after login."); return; }
                run.Actor = Player.ContentId;
                run.Phase = HouseEntryPhase.Ready;
                run.Deadline = now.AddMinutes(2);
                nextRosterRead = adventureNext = default;
            }
            if (Player.ContentId != run.Actor) { StopHouseEntries("The active character changed."); return; }
            if (run.Phase == HouseEntryPhase.Home)
            {
                if (Player.CurrentWorld.RowId != Player.HomeWorld.RowId)
                { FinishHouseStop(run, now, nativeTravelStatus); return; }
                run.Phase = HouseEntryPhase.Ready;
                run.Deadline = now.AddMinutes(2);
            }
            if (run.Phase is HouseEntryPhase.Yard or HouseEntryPhase.Entering)
            {
                if (estateTrip != null) { houseEntryStatus = estateTravelStatus; return; }
                if (run.Phase == HouseEntryPhase.Yard)
                {
                    run.Phase = HouseEntryPhase.Ready;
                    run.Deadline = now.AddMinutes(2);
                }
                else
                {
                    run.Phase = HouseEntryPhase.Confirm;
                    run.Sent = now;
                }
            }
            if (run.Phase == HouseEntryPhase.Confirm)
            {
                var stop = run.Queue.Peek();
                var actor = run.Actor.ToString(CultureInfo.InvariantCulture);
                var visit = config.Houses.FindLast(v => HouseEntryPolicy.Confirmed(v, stop, actor, run.EntryStarted));
                if (visit != null)
                { FinishHouseStop(run, now, "Interior entry confirmed", true); return; }
                houseEntryStatus = "Waiting for the interior entry record · " + stop.House.Name;
                if (now - run.Sent >= TimeSpan.FromSeconds(10))
                    FinishHouseStop(run, now, "Entry unconfirmed · " + estateTravelStatus);
                return;
            }

            // Do not start a switch or a teleport from a stale copy of either source.
            var fresh = adventureFresh && !rosterReadFailed && rosterReceivedAt is {} received &&
                received >= run.Started && adventureFetched >= run.Started && now - received <= TimeSpan.FromSeconds(35);
            var state = run.Connection.Check(fresh, adventureFetched, now);
            if (state == AdventureConnectionState.Expired)
            { StopHouseEntries("Timed out refreshing the Adventure or housing records."); return; }
            if (state == AdventureConnectionState.Waiting || board == null || config.SharedRoster == null)
            { houseEntryStatus = "Waiting for the shared Adventure and housing records…"; return; }
            if (!HasRecentWorldStatus(now)) { houseEntryStatus = WorldStatusWait(now); return; }
            if (WorkflowWait(now) is {} wait) { houseEntryStatus = wait; return; }
            var selected = FilterAdventure(board);
            if (run.Phase == HouseEntryPhase.Refresh)
            {
                var plan = PlanHouseEntries(selected, current.Id, now);
                foreach (var step in plan.Stops) run.Queue.Enqueue(step);
                run.Recent = plan.Recent;
                run.Skipped = plan.Skipped.Length;
                houseEntryReport.AddRange(plan.Skipped);
                run.Total = run.Queue.Count;
                if (run.Total == 0) { StopHouseEntries("No selected houses ready."); return; }
                run.Deadline = now.AddMinutes(2);
                run.Phase = HouseEntryPhase.Ready;
            }

            var planned = run.Queue.Peek();
            var roster = config.SharedRoster.People.SelectMany(p => p.Characters).ToArray();
            var skip = HouseEntryPolicy.Recheck(planned, selected, roster, now, WithLocalHouseEntry, out var verified);
            if (verified == null) { FinishHouseStop(run, now, skip ?? "House unavailable"); return; }
            var (target, house) = verified;
            if (HouseEntryBlocked(target, current.Id) is {} reason) { FinishHouseStop(run, now, reason); return; }
            if (assignedLogin != null || WorkflowTravelActive() || independentMoving)
            { StopHouseEntries("Another journey started."); return; }
            if (target.Id != current.Id)
            {
                if (!StartAssignedCharacterSwitch(target, allowLinkedAccounts: true, adventureOwner: run))
                { FinishHouseStop(run, now, characterTravelStatus); return; }
                run.Phase = HouseEntryPhase.Login;
                run.Deadline = now.AddMinutes(6);
                houseEntryStatus = "Switching to " + target.Name;
                return;
            }
            if (Player.CurrentWorld.RowId != Player.HomeWorld.RowId)
            {
                if (!StartNativeWorldTravel(Player.HomeWorld.RowId, "house-entries") || nativeWorldTrip == null)
                { FinishHouseStop(run, now, nativeTravelStatus); return; }
                run.Phase = HouseEntryPhase.Home;
                run.Deadline = now.AddMinutes(12);
                houseEntryStatus = "Returning to " + target.World;
                return;
            }
            var destination = EstateTravelCommand.Parse(house.Type == "Private house" ? "epriv" : "efc")!.Value;
            var address = AddressOf(EstateDestinationHouse(destination.Property));
            if (address == null)
            {
                if (run.MissingSince == default) run.MissingSince = now;
                houseEntryStatus = "Checking estate ownership for " + target.Name;
                if (now - run.MissingSince >= TimeSpan.FromSeconds(20))
                    FinishHouseStop(run, now, "No verified estate for this character.");
                return;
            }
            if (address.WorldId != Player.HomeWorld.RowId || !HouseEntryPolicy.Matches(house, address))
            { FinishHouseStop(run, now, "Live plot differs from the selected house."); return; }
            // A login or reload indoors is observation only. Leave for the plot once
            // and re-enter through the real door so the standard detector can confirm it.
            var inside = ReadEstateInterior(HousingManager.Instance());
            var leave = SameEstate(inside, address) && inside is { Room: 0, Workshop: false };
            if (leave && run.ReturnedToYard)
            { FinishHouseStop(run, now, "Could not reach the yard for a fresh entry."); return; }
            if (leave)
            {
                run.ReturnedToYard = true;
                destination = EstateTravelCommand.Parse(destination.Property == 1 ? "priv" : "fc")!.Value;
            }
            run.EntryStarted = now;
            StartEstateTravelCommand(destination, refreshYard: true);
            if (estateTrip == null) { FinishHouseStop(run, now, estateTravelStatus); return; }
            run.Phase = leave ? HouseEntryPhase.Yard : HouseEntryPhase.Entering;
            run.Deadline = now.AddMinutes(6);
            houseEntryStatus = target.Name + " · " + HouseEntryPolicy.Label(house);
        }
        catch (Exception ex) { StopHouseEntries("House entries stopped. " + ex.Message); }
    }
}
