using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed class FleetWatch(string personId, string pairing)
    {
        public readonly string PersonId = personId, Pairing = pairing;
        public readonly Dictionary<(string Fc,string Vessel,long Return),DateTimeOffset> RetryAfter = new();
        public readonly Dictionary<string,(DateTimeOffset At,Dictionary<string,long> Timers)> WorkshopTimers = new();
        public FleetTour? Run;
        public bool Preparing;
        public readonly FleetStartWarning Warning=new();
        public DateTimeOffset NextCheck;
        public string Status = "Checking recorded voyage timers";
    }

    private FleetWatch? fleetWatch;

    private void DrawFleetWatchButton()
    {
        bool enabled = fleetWatch != null;
        string label = enabled ? "Stop Always ON Submarines" : "Start Always ON Submarines";
        SameLineIfFits(ButtonWidth(label));
        ImGui.BeginDisabled(!enabled && (fleetRun != null || fleetTour != null || voyageStart != null));
        if (ImGui.Button(label))
        {
            if (enabled) StopFleetWatch();
            else if (Player.IsLoaded && CurrentSharedCharacter() is {} current &&
                config.SharedRoster?.People.FirstOrDefault(p => p.Characters.Any(c => c.Id == current.Id)) is {} person)
            {
                fleetWatch = new(person.Id,config.PairingKey);
                LogVoyage("", $"Always ON enabled for {person.Name}. Checking recorded timers.", true);
            }
            else fleetMessage = "Log in to a paired character to start Always ON Submarines.";
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Always ON Submarines visits configured fleets when voyages return. It waits for an active Auto Ventures round to finish. With Always ON Ventures enabled for the same person, it checks each operator’s ready retainers before switching characters. AutoRetainer stays paused until you turn this off. Artisan and GatherBuddy Reborn can work between voyages and resume on the original character.");
    }

    private void StopFleetWatch()=>StopFleetWatch("manual stop");

    private void StopFleetWatch(string reason)
    {
        var watch = fleetWatch;
        fleetWatch = null;
        if (watch == null) return;
        if (watch.Preparing) voyageStart = null;
        if (watch.Run != null && watch.Run == fleetTour) StopAllFleets();
        LogVoyage("", "Always ON monitoring stopped · "+reason, true);
        PrintEquinox("Always ON Submarines stopped.");
    }

    private bool PrepareWatchedFleet(FleetWatch watch,int returned,DateTimeOffset now)
    {
        string? reason;
        if(!Player.IsLoaded || Player.ContentId==0 || Conditions[ConditionFlag.BoundByDuty] ||
            Conditions[ConditionFlag.InDutyQueue] || (Conditions[ConditionFlag.Crafting] && !ArtisanInstalled()) ||
            Conditions[ConditionFlag.TradeOpen] || Conditions[ConditionFlag.Unconscious] || Conditions[ConditionFlag.InCombat] || HelperInCutscene() ||
            Conditions[ConditionFlag.BetweenAreas] || Conditions[ConditionFlag.BetweenAreas51] ||
           Conditions[ConditionFlag.LoggingOut])
            reason="Waiting for the current game activity to finish";
        else if(VisibleFollowAddon("SelectYesno"))
        {
            if(AtSummoningBell)ObserveBellExit(now);
            reason=AtSummoningBell?bellExitStatus:"Waiting for you to resolve the open confirmation";
        }
        else if(CurrentIndicatorWork(includeWaitingFleet:false,allowGatherHandoff:true) is {} work)
            reason="Waiting for "+work.Label;
        else if(localStorageRunning || WorkflowTravelActive())
            reason="Waiting for storage or travel to finish";
        else
        {
            if(watch.Warning.Begin(Player.ContentId,now))
                PrintEquinox($"Always ON Submarines will start in {FleetStartWarning.Duration} seconds.");
            var remaining=watch.Warning.Remaining(now);
            if(remaining>0)
            {
                watch.Status=$"{returned} returned · starting in {remaining}s";
                watch.NextCheck=now.AddSeconds(1);
                return false;
            }
            reason = ArtisanDepartureWait(now) ?? PauseGatheringForFleet(watch,now) ?? WorkflowWait(now,leaveBell:true);
            if(reason==null)return true;
            watch.Status=$"{returned} returned · {reason}";
            var promptWait=reason.Contains("craft",StringComparison.OrdinalIgnoreCase) ||
                reason.Contains("Quick Synthesis Quit button",StringComparison.Ordinal);
            watch.NextCheck=now.AddMilliseconds(reason is NodeWait or SettleWait || reason.StartsWith("GatherBuddy ·") || promptWait?250:2000);
            return false;
        }
        watch.Warning.Reset();
        if(gatheringPausedFor==watch)gatheringPausedFor=null;
        watch.Status=$"{returned} returned · {reason}";
        watch.NextCheck=now.AddSeconds(2);
        return false;
    }

    private List<(string Fc,string Vessel,long Return)> WatchReturns(FleetWatch watch, SharedPerson person,
        SubmarineDisplayIndex index, DateTimeOffset now, out long? next,out DateTimeOffset? retry,FleetTour? active=null)
    {
        List<(string Fc,string Vessel,long Return)> due = [];
        next = null;
        retry = null;
        foreach (var group in person.Characters.Where(c => c.FcMember != false && c.FcId.Length > 0 && c.FcId != "0").GroupBy(c => c.FcId))
        {
            if (!group.Any(c => FleetOperator(c).Voyages)) continue;
            foreach (var (name,time) in RecordedTourTimers(active?.WorkshopTimers??watch.WorkshopTimers,index,group.Key,now))
            {
                if (time > now.ToUnixTimeSeconds()) next = Math.Min(next ?? long.MaxValue,time);
                else if (SubmarineVoyagePolicy.WatchReturnDue(time,now,watch.RetryAfter.GetValueOrDefault((group.Key,name,time))))
                    due.Add((group.Key,name,time));
                else if(time>0 && watch.RetryAfter.TryGetValue((group.Key,name,time),out var attempt) && attempt>now &&
                    (retry==null || attempt<retry.Value))
                    retry=attempt;
            }
        }
        return due;
    }

    private void TickFleetWatch(DateTimeOffset now)
    {
        if(gatherStorageTrip!=null)return;
        RestoreFleetGathering(now);
        if (fleetWatch is not {} watch) return;
        if (watch.Pairing != config.PairingKey) { StopFleetWatch("pairing changed"); return; }
        if (watch.Preparing && watch.Run==null && fleetTour==null && fleetRun==null &&
            (voyageStart==null || now>=watch.NextCheck))
        {
            // Pairing can time out or reject a stale start callback after both
            // tools have paused. Don't carry its ownership into another start.
            voyageStart=null;
            DeferWatchedStart(watch,now,"Voyage settings unavailable");
            return;
        }
        if (VentureBusy && !WaitingForVentureFleet || watch.Run != null || now < watch.NextCheck || fleetTour != null || fleetRun != null || voyageStart != null) return;
        watch.NextCheck = now.AddSeconds(10);
        var current = CurrentSharedCharacter();
        var person = config.SharedRoster?.People.FirstOrDefault(p => p.Id == watch.PersonId);
        if (!Player.IsLoaded || current == null || person == null || !person.Characters.Any(c => c.Id == current.Id))
        {
            watch.Warning.Reset();
            gatheringPausedFor = null;
            watch.Status = "Waiting for the selected person to log in";
            return;
        }
        var index = GetFleetView()?.Index;
        if (index == null || submarineDisplayCache.Busy)
        {
            // A storage refresh during the last swing must not hide the gap before the next node.
            if(watch.Warning.Started)watch.NextCheck=now.AddMilliseconds(250);
            watch.Status = "Reading recorded voyage timers";
            return;
        }
        var due = WatchReturns(watch,person,index,now,out var next,out var retry);
        if (due.Count == 0)
        {
            watch.Warning.Reset();
            gatheringPausedFor = null;
            watch.Status = retry is {} pending && (next==null || pending.ToUnixTimeSeconds()<=next.Value)
                ? $"Returned voyage pending · retry at {pending.ToLocalTime():HH:mm:ss}" : next is long time ? "Waiting · next submarine " + VoyageTimer(time) : "Waiting for a recorded voyage return";
            return;
        }
        watch.Status = $"{due.Count} returned · waiting to start";
        if (!PrepareWatchedFleet(watch,due.Count,now)) return;
        watch.Preparing = true;
        watch.NextCheck = now.AddMinutes(1);
        WithPairedVoyages(() =>
        {
            watch.Preparing = false;
            if (fleetWatch != watch)return;
            if (CurrentSharedCharacter()?.Id != current.Id || GetFleetView()?.Index is not {} fresh || submarineDisplayCache.Busy)
            {DeferWatchedStart(watch,DateTimeOffset.UtcNow,"Refreshing character and fleet records");return;}
            var latest = config.SharedRoster?.People.FirstOrDefault(p => p.Id == watch.PersonId);
            if (latest == null) {DeferWatchedStart(watch,DateTimeOffset.UtcNow,"Waiting for shared roster");return;}
            var start = DateTimeOffset.UtcNow;
            var ready = WatchReturns(watch,latest,fresh,start,out _,out _);
            if (ready.Count == 0) { gatheringPausedFor = null; watch.Warning.Reset(); return; }
            if (!PrepareWatchedFleet(watch,ready.Count,start)) return;
            var companies = ready.Select(r => r.Fc).ToHashSet();
            watch.Warning.Reset();
            StartFleetTour(latest,latest.Characters.Where(c => companies.Contains(c.FcId)),alwaysOn:true);
            if (fleetTour is not {} tour)
            {
                DeferWatchedStart(watch,start,fleetMessage);
                return;
            }
            watch.Run = tour;
            tour.CatchingUp = true;
            tour.StartedAt = ready.Min(r => r.Return);
            foreach (var pair in watch.WorkshopTimers) tour.WorkshopTimers[pair.Key] = pair.Value;
            foreach (var returned in ready) tour.Rechecked.Add(returned);
            CompleteWatchedRound(tour,latest);
            PrintEquinox("Always ON Submarines will start working now!");
        });
    }

    private void DeferWatchedStart(FleetWatch watch,DateTimeOffset now,string reason)
    {
        watch.Preparing=false;
        watch.Warning.Reset();
        if(gatheringPausedFor==watch)gatheringPausedFor=null;
        if(PausedAutoVentures is {} paused)paused.FleetStartFailed=true;
        watch.NextCheck=now.AddMinutes(1);
        watch.Status=$"{reason} · retry at {watch.NextCheck.ToLocalTime():HH:mm:ss}";
        LogVoyage("","Always ON start delayed · "+watch.Status,true);
    }

    private void FinishWatchedFleet(FleetTour tour, string returnStatus)
    {
        if (fleetWatch is not {} watch || watch.Run != tour) return;
        gatheringPausedFor = null;
        watch.Run = null;
        foreach (var pair in tour.WorkshopTimers) watch.WorkshopTimers[pair.Key] = pair.Value;
        var now = DateTimeOffset.UtcNow;
        foreach (var expired in watch.RetryAfter.Where(p => p.Value <= now).Select(p => p.Key).ToArray())
            watch.RetryAfter.Remove(expired);
        foreach (var attempted in tour.Rechecked) watch.RetryAfter[attempted] = now.AddMinutes(10);
        if (returnStatus.Length > 0)
        {
            watch.Status=returnStatus;
            watch.NextCheck=now.AddMinutes(1);
            PrintEquinox("Always ON Submarines · " + returnStatus);
            return;
        }
        watch.NextCheck = default;
        watch.Status = "Waiting for the next voyage";
        LogVoyage("", watch.Status, true);
        PrintEquinox("Always ON Submarines finished working! Waiting for the next one!");
    }
}
