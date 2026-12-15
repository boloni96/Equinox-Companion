using System.Numerics;

namespace EquinoxCompanion;

public enum VentureBellResult { Unknown, NoneHired, HiringLocked }
internal enum VentureAccess { Unknown, Locked, Unlocked }
internal enum VentureContinuation { Continue, Wait, Submarines }
internal enum VentureUnlockNext { Wait, StartHelper, Pause, Prepare }

internal static class VentureUnlockPolicy
{
    internal const uint Gridania=1432, Limsa=1433, Uldah=1434;
    internal static bool Supported(uint id)=>id is Gridania or Limsa or Uldah;
    internal static bool Candidate(bool flagged,bool emptyBell,bool held,int hired)=>
        flagged && !emptyBell && !held && hired>0;
    internal static VentureUnlockNext Next(VentureAccess access,bool busy,bool helperEnded,bool retry)=>
        busy || access==VentureAccess.Unknown ? VentureUnlockNext.Wait :
        access==VentureAccess.Unlocked ? VentureUnlockNext.Prepare :
        helperEnded && !retry ? VentureUnlockNext.Pause : VentureUnlockNext.StartHelper;

    // An accepted city version always wins, even when a closer offer is available.
    internal static uint Choose(uint territory,Func<uint,bool> accepted,Func<uint,bool> reachable)
    {
        uint[] cities=[Gridania,Limsa,Uldah];
        var active=cities.Where(accepted).ToArray();
        if(active.Length>0)return active.Length==1?active[0]:0;
        uint nearby=territory switch{132 or 133=>Gridania,128 or 129=>Limsa,130 or 131=>Uldah,_=>0};
        return nearby!=0 && reachable(nearby)?nearby:cities.FirstOrDefault(reachable);
    }

    internal static bool Encounter(uint quest,int sequence,uint territory,uint nextNpc)=>
        sequence==1 && (quest,territory,nextNpc) is
            (Gridania,152,1008951) or (Limsa,138,1005413) or (Uldah,145,1008799);

    internal static bool CanResume(bool fighting,bool npcPresent,bool sawFight,bool changed,bool confirmed)=>
        !fighting && npcPresent && (sawFight || changed || confirmed);

    internal static string Summary(int planned,int unlocked,int already,int checkedAtBell,int skipped,
        int assignments,int held)
    {
        int remaining=Math.Max(0,planned-checkedAtBell-skipped-held);
        return $"Unlock & prepare · {unlocked} unlocked · {checkedAtBell}/{planned} checked at the bell"+
            (already>0?$" · {already} already unlocked":"")+(skipped>0?$" · {skipped} characters skipped":"")+
            (held>0?$" · {held} awaiting review":"")+(assignments>0?$" · {assignments} assignments skipped":"")+
            (remaining>0?$" · {remaining} remaining":"");
    }
}

internal static class VentureBellPolicy
{
    internal static string SwitchStatus(string target,string world,bool returning,string? live,string? failure)
    {
        if(!string.IsNullOrWhiteSpace(failure))return target+" · "+failure;
        if(string.IsNullOrWhiteSpace(live))return (returning?"Returning to ":"Loading ")+target+" @ "+world;
        var detail=live.Contains(target,StringComparison.OrdinalIgnoreCase)?live:target+" · "+live;
        return returning?"Returning · "+detail:detail;
    }

    // A rebuilding display cache is not a confirmed submarine return.
    internal static VentureContinuation NextCharacter(int remaining,bool? fleetPriority)=>
        remaining<=0 || fleetPriority==false ? VentureContinuation.Continue :
        fleetPriority==true ? VentureContinuation.Submarines : VentureContinuation.Wait;

    internal const string UnlockQuest="An Ill-conceived Venture";
    internal static VentureAccess Access(bool journalReady,bool settled,Func<uint,bool> complete)
    {
        if(!journalReady || !settled)return VentureAccess.Unknown;
        // Gridania, Limsa Lominsa and Ul'dah are alternatives for the same unlock.
        if(complete(VentureUnlockPolicy.Gridania) || complete(VentureUnlockPolicy.Limsa) ||
            complete(VentureUnlockPolicy.Uldah))return VentureAccess.Unlocked;
        return VentureAccess.Locked;
    }

    internal static string UnlockSummary(IReadOnlyList<string> names)=>names.Count==0?"":
        $" · {names.Count} need {UnlockQuest} · "+string.Join(", ",names.Take(3))+
        (names.Count>3?$" +{names.Count-3}":"");

    public static VentureBellResult Notice(string? message, string? none = null, string? locked = null)
    {
        static string Plain(string? s) => string.Join(" ", (s ?? "").Split((char[]?)null,
            StringSplitOptions.RemoveEmptyEntries));
        string text = Plain(message);
        if (text.Length == 0) return VentureBellResult.Unknown;
        if (text == "You have not yet hired a retainer." || text == Plain(none)) return VentureBellResult.NoneHired;
        if (text == "You have not yet received approval to hire retainers." || text == Plain(locked))
            return VentureBellResult.HiringLocked;
        return VentureBellResult.Unknown;
    }

    public static string Label(VentureBellResult result) => result switch
    {
        VentureBellResult.NoneHired => "No retainers hired",
        VentureBellResult.HiringLocked => "Retainer hiring not unlocked",
        _ => ""
    };

    public static bool MatchesVisit(ulong owner, ulong current, uint territory, uint here, ulong bell,
        bool opening, bool listOpen) =>
        opening && bell != 0 && owner != 0 && owner == current && territory != 0 && territory == here && !listOpen;

    public static string ScanSummary(int planned, int checkedCharacters, int retainers, int empty, int locked, int skipped)
    {
        int pending = Math.Max(0, planned - checkedCharacters - skipped);
        return $"Scan · {checkedCharacters}/{planned} characters checked · {retainers} retainers" +
            (empty > 0 ? $" · {empty} without retainers" : "") +
            (locked > 0 ? $" · {locked} hiring locked" : "") +
            $" · {skipped} skipped" + (pending > 0 ? $" · {pending} remaining" : "");
    }

    // Shaded Bower. The bell is on the raised deck. Approach the ramp from
    // its foot instead of trying to cross the side of the platform. These
    // are destinations for the ordinary collision-checked walker, never inputs.
    private static readonly Vector3[] MarketRoute =
    [
        new(111.2f,10.5f,-112.5f), new(119.2f,12.1f,-110.5f),
        new(127.2f,13.0f,-105.5f), new(134.4f,13.5f,-104.1f),
        new(139.6f,13.6f,-101.6f), new(143.9f,13.6f,-96.5f),
        new(151.6f,15.5f,-96.1f), new(160.6f,15.5f,-96.0f),
        new(161.2f,15.5f,-114.5f)
    ];

    public static Vector3[] Approach(uint territory, Vector3 player, Vector3 bell)
    {
        if (territory != 133 || Vector3.DistanceSquared(bell, new(160.23f,15.67f,-136.37f)) > 9) return [];
        if (Vector3.DistanceSquared(player, new(102.2f,8.55f,-108.5f)) <= 64) return MarketRoute;
        // Rejoin from the market after gear shopping, without going back down.
        if (player.Y is >= 15 and <= 16.5f && player.X is >= 150 and <= 174 &&
            player.Z is >= -99 and <= -64) return MarketRoute[7..];
        return [];
    }

    public static bool Reached(Vector3 player, Vector3 point) =>
        MathF.Abs(player.Y - point.Y) < 1.2f && Vector3.DistanceSquared(player, point) <= 1.6f * 1.6f;
}
