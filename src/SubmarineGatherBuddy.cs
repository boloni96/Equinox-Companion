using System.Text.Json;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private const string GatherBuddyIpc = "GatherBuddyReborn.";
    private FleetWatch? gatheringPausedFor;
    private DateTimeOffset gatherRestoreCheck;

    private bool GatherBuddyLoaded() => Pi.InstalledPlugins.Any(p => p.IsLoaded && p.InternalName == "GatherBuddyReborn");
    private bool AutoGatherEnabled() => Pi.GetIpcSubscriber<bool>(GatherBuddyIpc+"IsAutoGatherEnabled").InvokeFunc();
    private void EnableAutoGather(bool enabled) =>
        Pi.GetIpcSubscriber<bool,object>(GatherBuddyIpc+"SetAutoGatherEnabled").InvokeAction(enabled);

    private string? PauseGatheringForFleet(FleetWatch? watch)
    {
        if (!GatherBuddyLoaded()) return null;
        try
        {
            if (!AutoGatherEnabled()) return null;
            // Disabling AutoGather deletes a temporary gathering list owned by another routine.
            var state = Pi.GetIpcSubscriber<string>(GatherBuddyIpc+"Automation.GetState");
            if (state.HasFunction)
            {
                using var json = JsonDocument.Parse(state.InvokeFunc());
                var root = json.RootElement;
                if (!root.GetProperty("ok").GetBoolean()) return "Waiting for GatherBuddy Reborn status";
                if (root.GetProperty("autoGather").GetProperty("active").GetBoolean() ||
                    root.GetProperty("vulcan").GetProperty("active").GetBoolean())
                    return "Waiting for GatherBuddy Reborn’s temporary list or crafting queue";
            }
            if (config.FleetGatherResumeCharacter != 0 && config.FleetGatherResumeCharacter != Player.ContentId)
                return "Waiting for the original gathering character";
            EnableAutoGather(false);
            config.FleetGatherResumeCharacter = Player.ContentId;
            gatheringPausedFor = watch;
            SaveConfiguration();
            if (AutoGatherEnabled()) return "Waiting for GatherBuddy Reborn to pause";
            PrintEquinox(watch==null?"GatherBuddy Reborn paused for Auto Ventures.":"GatherBuddy Reborn paused for Always ON Submarines.");
            return null;
        }
        catch (Exception) { return "Waiting for GatherBuddy Reborn to confirm its state"; }
    }

    private void RestoreFleetGathering(DateTimeOffset now)
    {
        if (VentureBusy || config.FleetGatherResumeCharacter == 0 || Conditions[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedSummoningBell] || (gatheringPausedFor != null && gatheringPausedFor == fleetWatch) ||
            now < gatherRestoreCheck) return;
        gatherRestoreCheck = now.AddSeconds(3);
        if (!Player.IsLoaded || Player.ContentId != config.FleetGatherResumeCharacter || FollowTransitionBusy() ||
            fleetTour != null || fleetRun != null || !GatherBuddyLoaded()) return;
        try
        {
            if (!AutoGatherEnabled()) EnableAutoGather(true);
            if (!AutoGatherEnabled()) return;
            config.FleetGatherResumeCharacter = 0;
            gatheringPausedFor = null;
            SaveConfiguration();
            PrintEquinox("GatherBuddy Reborn resumed on your gathering character.");
        }
        catch (Exception) { /* Retry after the plugin or character finishes loading. */ }
    }
}
