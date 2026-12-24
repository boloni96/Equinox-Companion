namespace EquinoxCompanion;

public sealed record HouseEntryStop(SharedCharacter Character, SharedHouse House);
public sealed record HouseEntryPlan(HouseEntryStop[] Stops, int Recent, string[] Skipped);

public static class HouseEntryPolicy
{
    private static bool Same(string? a, string? b) =>
        string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string District(string? value)
    {
        var s = (value ?? "").Trim();
        return s.StartsWith("The ", StringComparison.OrdinalIgnoreCase) ? s[4..] : s;
    }

    // The checklist and the housing warning have different boundaries.
    public static bool Due(SharedHouse house, DateTimeOffset now) =>
        !house.Paused && HousingStatus.Band(house.LastEntry, now) is
            HousingBand.Warning or HousingBand.Urgent or HousingBand.Overdue;

    public static bool Matches(SharedHouse house, Address? address) =>
        address is { Apartment: false, Workshop: false, Room: 0, Ward: > 0, Plot: > 0 } &&
        Same(house.World, address.WorldName) && Same(District(house.District), District(address.DistrictName)) &&
        house.Ward == address.Ward && house.Plot == address.Plot &&
        (string.IsNullOrWhiteSpace(house.GameHouseId) || Same(house.GameHouseId, address.HouseId));

    public static bool SameTarget(HouseEntryStop planned, HouseEntryStop current) =>
        planned.Character.Id == current.Character.Id && Same(planned.Character.World, current.Character.World) &&
        Same(planned.Character.Name, current.Character.Name) && planned.Character.AccountId == current.Character.AccountId &&
        (string.IsNullOrEmpty(planned.Character.ContentId) || planned.Character.ContentId == current.Character.ContentId) &&
        planned.House.Id == current.House.Id && planned.House.Type == current.House.Type &&
        planned.House.FcId == current.House.FcId && Same(planned.House.World, current.House.World) &&
        Same(District(planned.House.District), District(current.House.District)) &&
        planned.House.Ward == current.House.Ward && planned.House.Plot == current.House.Plot &&
        (string.IsNullOrEmpty(planned.House.GameHouseId) || Same(planned.House.GameHouseId, current.House.GameHouseId));

    public static bool Confirmed(HouseObservation visit, HouseEntryStop stop, string actor, DateTimeOffset started) =>
        visit.Kind == "house.entered" && visit.ObservedAt >= started && visit.Actor.ContentId == actor &&
        Same(visit.Actor.Name, stop.Character.Name) && Same(visit.Actor.HomeWorldName, stop.Character.World) &&
        Matches(stop.House, visit.Address);

    public static string Label(SharedHouse h) =>
        (h.Type == "Private house" ? "Private" : "FC") + $" · {h.World} · {h.District} W{h.Ward} P{h.Plot}";

    public static bool Eligible(SharedCharacter c, SharedHouse h, SharedCharacter[] roster) =>
        !string.IsNullOrWhiteSpace(h.World) && !string.IsNullOrWhiteSpace(h.District) &&
        h.Ward is > 0 and <= 60 && h.Plot is > 0 and <= 60 &&
        SharedHousingEligibility.CountsForCharacter(c, h, roster) &&
        (h.Type == "Private house" || h.Type == "Free Company house" && c.FcMember != false &&
         !string.IsNullOrWhiteSpace(c.FcId) && c.FcId != "0" && c.FcId == h.FcId);

    // Only actual visit tasks may authorize travel. A gardening task on the same plot
    // or an unselected FC member elsewhere in the roster cannot add a destination.
    public static IEnumerable<(string House, string Character)> Selected(AdventureBoard board)
    {
        foreach (var stop in board.Stops)
        foreach (var task in stop.Tasks)
        {
            if (!AdventurePolicy.IsHouseVisit(task)) continue;
            var id = AdventurePolicy.TaskHouseId(task);
            if (id.Length == 0) continue;
            var ids = stop.CharacterIds ?? [];
            if (task.Rule?.Cid is { Length: > 0 } cid)
            {
                if (ids.Length == 0 || ids.Contains(cid)) yield return (id, cid);
            }
            else foreach (var visitor in ids) yield return (id, visitor);
        }
    }

    public static string? Recheck(HouseEntryStop planned, AdventureBoard selected, SharedCharacter[] roster,
        DateTimeOffset now, Func<SharedHouse,SharedHouse> latest, out HouseEntryStop? stop)
    {
        stop = null;
        var people = roster.Where(c => c.Id == planned.Character.Id).Take(2).ToArray();
        if (people.Length != 1) return "Character unavailable or ambiguous";
        var target = people[0];
        var matches = target.Houses.Where(h => h.Id == planned.House.Id).Take(2).ToArray();
        if (matches.Length != 1) return "House unavailable or ambiguous";
        var house = matches[0];
        if (!Selected(selected).Contains((house.Id, target.Id)) ||
            !SameTarget(planned, new(target, house)) || !Eligible(target, house, roster))
            return "Selection, owner or address changed";
        if (!Due(latest(house), now)) return "Already visited or no longer due";
        stop = new(target, house);
        return null;
    }

    public static HouseEntryPlan Build(AdventureBoard board, SharedCharacter[] roster,
        string current, DateTimeOffset now, Func<SharedCharacter,string?> blocked,
        Func<SharedHouse,SharedHouse> latest)
    {
        var characters = roster.GroupBy(c => c.Id).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First());
        var skipped = new List<string>();
        var steps = new List<HouseEntryStop>();
        var recent = 0;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in Selected(board).Distinct().GroupBy(pair => pair.House))
        {
            var candidates = new List<HouseEntryStop>();
            foreach (var pair in group)
            {
                if (!characters.TryGetValue(pair.Character, out var c)) continue;
                foreach (var h in c.Houses.Where(h => h.Id == pair.House && Eligible(c, h, roster)))
                    candidates.Add(new(c, latest(h)));
            }
            if (candidates.Count == 0)
            {
                skipped.Add(group.Key + " · No verified owner or linked FC member in this selection.");
                continue;
            }
            var house = candidates.MaxBy(x => x.House.LastEntry)!.House;
            var label = Label(house);
            if (candidates.Any(x => x.House.Paused)) { skipped.Add(label + " · Paused"); continue; }
            if (house.LastEntry is null || house.LastEntry > now)
            {
                skipped.Add(label + " · No verified entry date");
                continue;
            }
            if (!Due(house, now)) { recent++; continue; }
            var options = candidates.OrderByDescending(x => x.Character.Id == current)
                .ThenByDescending(x => x.Character.FcMaster).ThenBy(x => x.Character.Id, StringComparer.Ordinal);
            string? reason = null;
            HouseEntryStop? chosen = null;
            foreach (var option in options)
            {
                reason = blocked(option.Character);
                if (reason == null) { chosen = option; break; }
            }
            if (chosen == null) { skipped.Add(label + " · " + reason); continue; }
            var key = $"{house.World}/{District(house.District)}/{house.Ward}/{house.Plot}";
            if (visited.Add(key)) steps.Add(chosen);
        }
        return new(steps.OrderByDescending(x => x.Character.Id == current)
            .ThenBy(x => x.Character.Id, StringComparer.Ordinal).ThenBy(x => x.House.LastEntry).ToArray(),
            recent, skipped.ToArray());
    }
}
