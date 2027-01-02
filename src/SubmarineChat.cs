using Dalamud.Game.Text.SeStringHandling;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private DateTimeOffset nextFleetChatCheck;
    private string fleetChatPairing = "";
    private readonly Dictionary<(string Fc, string? Vessel), (long Return, string State)> fleetChatStates = new();

    private void PrintFleetChat(string text, ushort color) =>
        PrintEquinox(new SeStringBuilder().AddUiForeground(color).AddText("Submarines · " + text).AddUiForegroundOff().Build());

    private void UpdateFleetChat(DateTimeOffset now)
    {
        if (!config.NotifySubmarines || !Player.IsLoaded || now < nextFleetChatCheck) return;
        nextFleetChatCheck = now.AddSeconds(15);
        if (fleetChatPairing != config.PairingKey)
        {
            fleetChatStates.Clear();
            fleetChatPairing = config.PairingKey;
        }
        var character = CurrentSharedCharacter();
        if (character == null || config.SharedRoster?.People.FirstOrDefault(p => p.Characters.Contains(character)) is not {} person) return;
        var view = GetFleetView();
        if (view == null || submarineDisplayCache.Busy) return;
        foreach (var group in person.Characters.Where(c => c.FcMember != false && c.FcId.Length > 0 && c.FcId != "0").GroupBy(c => c.FcId))
        {
            var fc = group.Key;
            var operators = group.Where(c => FleetOperator(c).Voyages).ToArray();
            if (operators.Length == 0) continue;
            var owner = operators.FirstOrDefault(c => c.Id == character.Id) ?? operators[0];
            var label = $"{owner.Name} @ {owner.World}";
            var direct = view.Index.Direct.GetValueOrDefault(fc);
            var cache = view.Index.CompanyCaches.GetValueOrDefault(fc);
            if (direct == null && cache == null) continue;
            void Notice(string? vessel, long time, string state, ushort color)
            {
                var key = (fc, vessel);
                if (fleetChatStates.TryGetValue(key, out var old) && old == (time, state)) return;
                fleetChatStates[key] = (time, state);
                if (state.Length > 0) PrintFleetChat(label + " · " + (vessel == null ? "" : vessel + " · ") + state, color);
            }

            var names = (direct?.Submarines.Select(s => s.Name) ?? [])
                .Union(cache?.Data.Submarines.Select(s => s.Name) ?? [], StringComparer.OrdinalIgnoreCase);
            foreach (var name in names)
            {
                var live = direct?.Submarines.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                var saved = cache?.Data.Submarines.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                var time = live?.ReturnTime ?? saved?.ReturnTime ?? -1;
                if (live != null && saved != null && cache!.ImportedAt > direct!.At && saved.ReturnTime > time)
                    time = saved.ReturnTime;
                if (time < 0) continue;
                bool repair = live?.NeedsRepair == true && live.ReturnTime == time;
                if (time > now.ToUnixTimeSeconds()) Notice(name, time, "", 35);
                else if (time > 0) Notice(name, time, repair ? "Voyage complete · repair needed" : "Voyage complete", repair ? (ushort)32 : (ushort)43);
                else Notice(name, 0, repair ? "Repair needed before dispatch" : "Ready for dispatch", repair ? (ushort)32 : (ushort)25);
            }
            var cost = operators.Any(c => FleetOperator(c).Registration) ? view.Index.NextRegistrationCost(fc) : null;
            Notice(null, cost ?? 0, cost is int credits ? $"New submarine slot available · {credits} Dive Credit{(credits == 1 ? "" : "s")}" : "", 541);
        }
    }

    private void AnnounceVoyageAction(string who, string vessel, string message)
    {
        if (!config.NotifySubmarines || !Player.IsLoaded) return;
        ushort color;
        if (message.StartsWith("Dispatched ·")) color = 35;
        else if (message.StartsWith("Plan unreachable ·")) color = 32;
        else if (message.StartsWith("Registered ·")) color = 541;
        else if (message.StartsWith("Repaired ") || message.Contains(" · fleet run finished.")) color = 43;
        else if (message.StartsWith("Skipped") || message.StartsWith("Timed out") || message.StartsWith("Route mismatch")
            || message.StartsWith("Workshop skipped") || message.StartsWith("Workshop approach blocked")) color = 17;
        else return;
        PrintFleetChat(who + " · " + (vessel.Length > 0 ? vessel + " · " : "") + message, color);
    }
}
