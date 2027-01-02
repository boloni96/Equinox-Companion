namespace EquinoxCompanion;

internal sealed class FleetStartWarning
{
    internal const int Duration = 15;
    private ulong character;
    private DateTimeOffset deadline;
    internal bool Started=>deadline!=default;
    internal bool Begin(ulong current,DateTimeOffset now)
    {
        if(character==current && deadline!=default)return false;
        character=current;
        deadline=now.AddSeconds(Duration);
        return true;
    }
    internal int Remaining(DateTimeOffset now) => deadline==default ? 0 :
        Math.Clamp((int)Math.Ceiling((deadline-now).TotalSeconds),0,Duration);
    internal void Reset(){character=0;deadline=default;}
}

internal sealed class WorkflowLogoutGate
{
    private DateTimeOffset? clearSince, sent, rejected;
    internal bool Started => sent!=null;
    internal bool Rejected => rejected!=null;
    // The game may reject either the command or its later confirmation click.
    internal void Confirming(DateTimeOffset now) => sent=now;
    internal static int ExitChoice(IReadOnlyList<string> choices)
    {
        int exit=-1;
        for(int i=0;i<choices.Count;i++)
        {
            if(choices[i].Trim().TrimEnd('.') is not ("Cancel" or "Quit" or "Nothing"))continue;
            if(exit>=0)return -1;
            exit=i;
        }
        return exit;
    }
    internal int Retries { get; private set; }
    internal bool Ready(DateTimeOffset now,bool busy)
    {
        if(busy){clearSince=null;return false;}
        clearSince??=now;
        return now-clearSince.Value>=TimeSpan.FromSeconds(2);
    }
    internal void Sent(DateTimeOffset now){sent=now;rejected=null;clearSince=null;}
    internal void Observe(DateTimeOffset now,string text)
    {
        if(sent is {} at && now>=at && now-at<=TimeSpan.FromSeconds(3) &&
            text is "Unable to execute command while occupied." or "Unable to execute command while gathering.") rejected??=now;
    }
    internal bool Retry(DateTimeOffset now,bool busy)
    {
        if(!Ready(now,busy) || rejected is not {} at || now-at<TimeSpan.FromSeconds(6))return false;
        if(Retries>=2)throw new InvalidOperationException("Game still occupied after two logout retries.");
        Retries++;
        Sent(now);
        return true;
    }
    internal static bool ManagementMenu(IReadOnlyList<string> options) =>
        options.Count==3 && options[0]=="Airship Management" && options[1]=="Submersible Management" && options[2]=="Cancel";
}

internal enum RepairBudget { Unknown, Insufficient, Funded }

internal static class SubmarineVoyagePolicy
{
    internal static uint[] FindPlannerRoute((uint Id,long XP,int Fuel)[] rows,(int Seconds,int Range)[,] legs,
        uint[] required,int range,int seconds,int fuel)
    {
        var used = new bool[rows.Length];
        var match = rows.Select(x=>required.Contains(x.Id)).ToArray();
        uint[] path = new uint[5], best = [];
        double bestRate = -1;
        void Visit(int from,int depth,int distance,int time,int tanks,long xp,int missing)
        {
            if (depth == 5 || 5-depth < missing) return;
            for (var i=1;i<rows.Length;i++)
            {
                if (used[i]) continue;
                var leg = legs[from,i];
                int d = distance+leg.Range, t = time+leg.Seconds, f = tanks+rows[i].Fuel;
                if (d>range || t>seconds || f>fuel) continue;
                long totalXp = xp+rows[i].XP;
                var left = missing-(match[i]?1:0);
                path[depth] = rows[i].Id;
                var rate = (double)totalXp/t;
                if (left==0 && rate>bestRate) { bestRate=rate; best=path[..(depth+1)]; }
                used[i]=true;
                Visit(i,depth+1,d,t,f,totalXp,left);
                used[i]=false;
            }
        }
        Visit(0,0,0,43200,0,0,required.Length);
        return best;
    }

    internal static (double Vendor,double Mixed)? EstimateLoot(uint[] sectors,ILookup<uint,VoyageLootStop> samples,
        Func<uint,long> npc,Func<uint,long> market)
    {
        if (sectors.Length == 0 || sectors.Any(id=>!samples.Contains(id))) return null;
        return (sectors.Sum(id=>samples[id].Average(stop=>stop.Items.Sum(x=>npc(x.Key)*x.Value))),
            sectors.Sum(id=>samples[id].Average(stop=>stop.Items.Sum(x=>Math.Max(npc(x.Key),market(x.Key))*x.Value))));
    }

    internal static int RoleOrder(SharedCharacter character) => SharedCharacterGrouping.Group(character) switch
    {
        "Regulars" => 0, "Floaters" => 1, _ => 2
    };

    // Known sector discovery relationships from AutoRetainer's VoyageCalculator/Unlocks.
    // Unknown relationships and map placeholders are excluded.
    private static readonly (byte Child, byte Parent)[] DiscoveryRoutes =
    [
        (3, 1), (4, 2), (5, 2), (6, 3), (7, 4), (8, 7), (9, 5),
        (10, 5), (11, 9), (12, 8), (13, 8), (14, 10), (15, 14), (16, 11),
        (17, 16), (18, 12), (19, 15), (20, 19), (21, 19), (22, 21), (23, 14),
        (24, 23), (25, 20), (26, 25), (27, 26), (28, 27), (29, 27), (30, 28),
        (32, 30), (33, 32), (34, 33), (35, 34), (36, 35), (37, 34), (38, 37),
        (39, 38), (40, 38), (41, 40), (42, 39), (43, 42), (44, 40), (45, 41),
        (46, 45), (47, 43), (48, 36), (49, 47), (50, 45), (51, 42), (53, 49),
        (54, 53), (55, 53), (56, 55), (57, 55), (58, 56), (59, 57), (60, 57),
        (61, 59), (62, 59), (63, 61), (64, 61), (65, 62), (66, 65), (67, 64),
        (68, 66), (69, 64), (70, 65), (71, 69), (72, 70), (74, 72), (75, 74),
        (76, 74), (77, 76), (78, 75), (79, 75), (80, 76), (81, 77), (82, 81),
        (83, 79), (84, 83), (85, 83), (86, 81), (87, 82), (88, 84), (89, 85),
        (90, 87), (91, 88), (92, 88), (93, 89), (95, 93), (96, 95), (97, 95),
        (98, 96), (99, 97), (100, 96), (101, 97), (102, 101), (103, 98), (104, 100),
        (105, 101), (106, 104), (107, 105), (108, 106), (109, 107), (110, 103), (111, 106),
        (112, 109), (113, 108), (114, 111), (116, 114), (117, 116), (118, 116), (119, 117),
        (120, 118), (121, 117), (122, 118), (123, 122), (124, 121), (125, 122), (126, 123),
        (127, 124), (128, 124), (129, 128), (130, 127), (131, 129), (132, 127), (133, 129),
        (134, 132), (135, 133), (137, 135), (138, 137), (139, 137), (140, 139), (141, 138),
        (142, 140), (143, 142), (144, 143), (145, 141), (147, 144), (149, 144),
    ];

    internal static readonly byte[] SlotSectors = [10, 15, 20];

    // Follow the discovery chain back to the closest sector the FC can sail to.
    internal static byte SlotProgressStop(byte milestone, uint rank, Func<byte,bool> unlocked, Func<uint,int> requiredRank)
    {
        if (milestone == 0 || requiredRank(milestone) > rank) return 0;
        var stop = milestone;
        while (!unlocked(stop))
        {
            stop = Array.Find(DiscoveryRoutes, edge => edge.Child == stop).Parent;
            if (stop == 0) return 0;
        }
        return stop;
    }

    internal static byte[] ForecastSectors(IEnumerable<byte> recorded,IEnumerable<int> visited) =>
        recorded.Concat(visited.Where(id=>id is >0 and <=255).Select(id=>(byte)id))
            .Append((byte)1).Append((byte)2).Where(id=>id>0).Distinct().Order().ToArray();

    // Work back from each missing stop to the nearest known sector. Plans
    // such as Jade B+C share a parent, so show that next step only once.
    internal static uint[] DiscoverySteps(IEnumerable<uint> missing,Func<byte,bool> unlocked)
    {
        var steps=new List<uint>();
        foreach(var id in missing){
            if(id is 0 or >255 || unlocked((byte)id))continue;
            var step=SlotProgressStop((byte)id,uint.MaxValue,unlocked,_=>0);
            if(step!=0 && !steps.Contains(step))steps.Add(step);
        }
        return steps.ToArray();
    }

    internal sealed record DiscoveryMove(uint Stop,uint Child,uint Target,int NeedRank);

    // Resolve one confirmed parent on every departure. Never count an attempted
    // trip as a discovery, mix maps on a voyage, or rewrite the saved plan.
    internal static DiscoveryMove? NextDiscovery(uint[] saved,int rank,Func<byte,bool> unlocked,
        Func<uint,(uint Map,int Rank)> info,Func<uint,bool> reachable)
    {
        if(rank<=0 || saved.Length is <1 or >5 || saved.Distinct().Count()!=saved.Length ||
            saved.Any(id=>id is 0 or >255 || info(id).Map==0) ||
            saved.Select(id=>info(id).Map).Distinct().Count()!=1)return null;
        DiscoveryMove? training=null;
        foreach(var target in saved){
            byte child=(byte)target;
            if(unlocked(child))continue;
            for(int i=0;i<DiscoveryRoutes.Length;i++){
                var parent=Array.Find(DiscoveryRoutes,edge=>edge.Child==child).Parent;
                if(parent==0 || info(parent).Map==0)break;
                if(!unlocked(parent)){child=parent;continue;}
                var required=Math.Max(info(parent).Rank,info(child).Rank);
                var move=new DiscoveryMove(parent,child,target,required);
                if(required<=rank){
                    if(reachable(parent))return move;
                }else if(training==null || required<training.NeedRank)training=move;
                break;
            }
        }
        return training;
    }

    internal static IEnumerable<uint> CurrentUnlockTargets(uint parent,uint rank,Func<byte,bool> unlocked,Func<uint,int> requiredRank) =>
        DiscoveryChildren(parent).Where(id=>!unlocked((byte)id) && requiredRank(id)<=rank);

    internal static IEnumerable<uint> DiscoveryChildren(uint parent) =>
        DiscoveryRoutes.Where(e => e.Parent == parent).Select(e => (uint)e.Child);

    // Time and range are integer costs per leg. Survey costs are constant for
    // a fixed set of stops, and the game adds no final travel leg back to port.
    internal static uint[] FastestOrder(uint[] stops, uint port, int range,
        Func<uint,uint,(int Seconds, int Distance)> leg)
    {
        if (stops.Length is < 1 or > 5 || stops.Distinct().Count() != stops.Length) return [];
        var path = new uint[stops.Length];
        uint[] best = [];
        long bestTime = long.MaxValue;
        void Visit(uint from, int depth, int used, long time, int distance)
        {
            if (distance > range || time >= bestTime) return;
            if (depth == stops.Length)
            {
                bestTime = time;
                best = (uint[])path.Clone();
                return;
            }
            for (int i = 0; i < stops.Length; i++)
            {
                if ((used & (1 << i)) != 0) continue;
                var next = stops[i];
                var cost = leg(from, next);
                path[depth] = next;
                Visit(next, depth + 1, used | (1 << i), time + cost.Seconds, distance + cost.Distance);
            }
        }
        Visit(port, 0, 0, 0, 0);
        return best;
    }

    internal static HashSet<uint> DiscoveryParents(Func<byte,bool> unlocked) =>
        DiscoveryRoutes.Where(edge => !unlocked(edge.Child) && unlocked(edge.Parent))
            .Select(edge => (uint)edge.Parent).ToHashSet();

    internal static RepairBudget RepairFunding(uint cost, uint carried) =>
        cost == 0 ? RepairBudget.Unknown : carried < cost ? RepairBudget.Insufficient : RepairBudget.Funded;

    // The fleet reserve is a shopping target. Only broken parts must be funded to launch.
    internal static int? BrokenPartCost(ReadOnlySpan<int> condition, ReadOnlySpan<int> costs)
    {
        if (condition.Length != 4 || costs.Length != 4) return null;
        int total = 0;
        for (int i = 0; i < 4; i++)
        {
            if (condition[i] < 0) return null;
            if (condition[i] > 0) continue;
            if (costs[i] <= 0) return null;
            total += costs[i];
        }
        return total;
    }

    // Called only after at least one broken part has been observed. If its exact
    // cost has not loaded yet, an empty bag is still a definite shortage.
    internal static RepairBudget VesselRepairFunding(int? cost, int held) =>
        cost is int required ? RepairFunding((uint)required, (uint)held) :
        held == 0 ? RepairBudget.Insufficient : RepairBudget.Unknown;

    internal static bool RepairMaterialsRejected(string text) =>
        text.Contains("Unable to repair vessel", StringComparison.OrdinalIgnoreCase) &&
        NormalizeRepairText(text.Replace("\uE0BB", "")).Equals(
            "Unable to repair vessel. Insufficient sets of magitek repair materials.", StringComparison.OrdinalIgnoreCase);

    internal const string AlwaysOnMarker = " · [Always ON]";
    internal static bool IsAlwaysOnEntry(string entry) => entry.EndsWith(AlwaysOnMarker,StringComparison.Ordinal);

    internal static bool IsActivityError(string entry)
    {
        // Saved rows have a date and character, then an optional vessel before the message.
        var fields = entry.Split(" · ", 5, StringSplitOptions.None);
        static bool Failure(string field) => field is "Route mismatch" or "Skipped" or "Timed out" or "Workshop skipped"
            or "Always ON could not start" or "Always ON sync failed" or "Character or activity changed." or "Left the FC workshop." or "FC identity changed."
            || field.StartsWith("Skipped ", StringComparison.Ordinal);
        return (fields.Length >= 3 && Failure(fields[2])) || (fields.Length >= 4 && Failure(fields[3]));
    }

    internal static bool RegistrationOffer(string entry, int registered)
    {
        if (registered is < 0 or >= 4) return false;
        int required = 2 * registered + 1;
        return new[] { "Dive credits required", "Dive credit required" }.Any(label =>
            entry.Trim().Equals($"Outfit and register a submersible. ({label}: {required})", StringComparison.OrdinalIgnoreCase));
    }

    internal static string EnglishRepairPrompt(string component, uint cost, uint held)
    {
        if (string.IsNullOrWhiteSpace(component) || cost == 0 || held < cost) return "";
        var materials = held == 1 ? "your last set of magitek repair materials"
            : $"{cost} of your {held} sets of magitek repair materials";
        return $"Use {materials} to repair your vessel's {component}?";
    }

    private static string NormalizeRepairText(string value)
    {
        var clean = value.Replace('’', (char)39).Replace('‑', '-').Replace('‐', '-')
            .Replace("\u00ad", "").Replace("\u200b", "");
        return string.Join(" ", clean.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Replace("- ", "-").Replace("-class", "class", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool MatchesRepairPrompt(string? actual, string expected) =>
        !string.IsNullOrWhiteSpace(actual) && !string.IsNullOrWhiteSpace(expected)
        && string.Equals(NormalizeRepairText(actual), NormalizeRepairText(expected), StringComparison.OrdinalIgnoreCase);

    internal static bool MatchesEnglishRepair(string actual, string component, uint cost)
    {
        if (cost == 0 || string.IsNullOrWhiteSpace(component)) return false;
        if (cost == 1 && MatchesRepairPrompt(actual, EnglishRepairPrompt(component, 1, 1))) return true;
        var question = NormalizeRepairText(actual);
        var prefix = $"Use {cost} of your ";
        const string kits = " sets of magitek repair materials";
        if (!question.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        int end = question.IndexOf(kits, prefix.Length, StringComparison.OrdinalIgnoreCase);
        if (end < 0 || !uint.TryParse(question.AsSpan(prefix.Length, end - prefix.Length),
                System.Globalization.NumberStyles.AllowThousands, System.Globalization.CultureInfo.InvariantCulture, out var held)
            || held < cost) return false;
        return MatchesRepairPrompt(question[end..], kits + $" to repair your vessel's {component}?");
    }

    internal static bool IsPanelId(uint id) => id is 2005274 or 2005275 or 2005276 or 2007820 or 2011587;
    internal static bool IsPanelName(string name, string localized) =>
        !string.IsNullOrWhiteSpace(localized) && name.Trim().Equals(localized.Trim(), StringComparison.OrdinalIgnoreCase);

    internal static bool IsVesselEntry(string choice, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        int offset = choice.IndexOf(name, StringComparison.Ordinal);
        return offset >= 0 && (offset == 0 || !char.IsLetterOrDigit(choice[offset - 1]))
            && (offset + name.Length == choice.Length || !char.IsLetterOrDigit(choice[offset + name.Length]));
    }

    internal static (int Fuel,int Kits) RoundSupplyGoals(IEnumerable<(int Fuel,int[] Parts)> costs,int fuelReserve,int kitReserve)
    {
        int fuel=0,kits=0;
        foreach(var cost in costs)
        {
            fuel+=cost.Fuel;
            kits+=cost.Parts.Sum();
        }
        return (Math.Max(fuel,Math.Clamp(fuelReserve,1,100000)),Math.Max(kits,Math.Clamp(kitReserve,1,100000)));
    }

    internal static int EntrustableReward(uint item,int held,int tracked,bool registrationPart) =>
        registrationPart || item is 10155 or 10373 or 22317 ? 0 :
        item is >=22500 and <=22507 ? held : Math.Clamp(tracked,0,held);

    internal enum ChestVisit { NoRestock, AfterReports, Now }
    internal static ChestVisit SupplyVisit(int missingItems,bool pendingReports) =>
        missingItems==0 ? ChestVisit.NoRestock : pendingReports ? ChestVisit.AfterReports : ChestVisit.Now;

    internal static bool InterruptedApproach(string reason) =>
        reason.EndsWith("Navigation stopped by your movement.",StringComparison.Ordinal) ||
        reason.EndsWith("Saved route stopped by your movement.",StringComparison.Ordinal);
    internal static bool WatchReturnDue(long returns,DateTimeOffset now,DateTimeOffset retryAfter) =>
        returns > 0 && returns <= now.ToUnixTimeSeconds() && now >= retryAfter;

    internal static bool ReturnedDuringRound(long started,long now,long returns) =>
        returns > 0 && returns >= started && returns <= now;

    internal static bool PendingReport(long returns,long now,bool collected) =>
        !collected && returns>0 && returns<=now;

    internal static bool Ready(long registered, long returns, long now) =>
        registered > 0 && returns <= now;

    internal static bool Fits(string summary)
    {
        var parts = summary.Split('/');
        return parts.Length == 2 && int.TryParse(parts[0], out var needed)
            && int.TryParse(parts[1], out var available) && needed > 0 && needed <= available;
    }
}
