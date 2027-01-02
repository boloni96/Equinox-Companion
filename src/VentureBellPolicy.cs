using System.Numerics;

namespace EquinoxCompanion;

public enum VentureBellResult { Unknown, NoneHired, HiringLocked }
internal enum VentureAccess { Unknown, Locked, Unlocked }
internal enum VentureContinuation { Continue, Wait, Submarines }
internal enum VentureUnlockNext { Wait, StartHelper, Pause, Prepare }
internal readonly record struct RescueUnit(ulong Id,uint Hp,float Distance,float Radius,bool Fresh);
internal enum RescueReceipt { Wait, Gone, Damaged, Retry, Unconfirmed }

internal static class VentureUnlockPolicy
{
    internal const uint Gridania=1432, Limsa=1433, Uldah=1434;
    internal static bool City(uint id)=>id is Gridania or Limsa or Uldah;
    internal static bool LocalApproach(uint quest,uint current,uint territory,uint npc,string kind,bool position)=>
        Supported(quest) && current!=0 && current==territory && npc!=0 && position &&
        kind is "AcceptQuest" or "CompleteQuest" or "Interact";
    internal static bool MayResumeRoute(uint quest,int blockedSequence,string failure,string stopped,
        bool accepted,int sequence,bool atOffer)=>
        City(quest) && failure.Length>0 && stopped=="Stopped: "+failure &&
        (accepted ? (blockedSequence,sequence) is (0,1) or (0,255) or (1,255) :
            blockedSequence==0 && sequence==0 && atOffer);
    // Each guild has an introductory conversation and a separate class unlock.
    internal static (uint Intro,uint Join) Guild(int job)=>job switch
    {
        16=>(192,597),17=>(193,3),18=>(1134,1107),_=>(0,0)
    };
    internal static bool Supported(uint id)=>City(id) || id is 192 or 597 or 193 or 3 or 1134 or 1107;
    internal static uint NextGuildQuest(int job,int level,Func<uint,bool> accepted,Func<uint,bool> complete)
    {
        var (intro,join)=Guild(job);
        if(level!=0 || join==0 || complete(join))return 0;
        return accepted(join) || complete(intro)?join:intro;
    }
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

    internal static bool Rescue(uint quest,int sequence,uint territory,uint npc,uint enemy,Vector3 marker)
    {
        if(!Encounter(quest,sequence,territory,npc))return false;
        return (quest,enemy) switch {
            (Gridania,12)=>Vector3.DistanceSquared(marker,new(-53.215f,-8.981f,297.152f))<.04f,
            (Limsa,397)=>Vector3.DistanceSquared(marker,new(248.493f,-11.839f,97.459f))<.04f,
            (Uldah,138)=>Vector3.DistanceSquared(marker,new(-240.098f,-37.803f,105.186f))<.04f,
            _=>false
        };
    }

    internal static bool RescueEnemy(uint quest,uint expected,uint actual,uint fate,uint icon,uint eventId,
        bool otherTarget,float distanceFromMarker,float distanceFromPlayer)=>
        City(quest) && expected!=0 && actual==expected && fate==0 && icon is not (60093 or 60732) &&
        !otherTarget && distanceFromMarker<=20 && distanceFromPlayer<=25 &&
        (eventId==(65536u|quest) || (eventId>>16)!=1 && icon!=0);

    // Only basic single-target actions. Reject adjusted buttons that turn into
    // another ability (e.g. a temporary area attack) rather than a direct upgrade.
    internal static uint RescueAction(uint job)=>job switch {
        1 or 19=>24, 3 or 21=>46, 4 or 22=>90, 5 or 23=>97, 6 or 24=>119, 7 or 25=>142,
        26 or 27=>163, 28=>17869, 29 or 30=>2247, 31=>2866, 32=>3624, 33=>3596, 34=>7486,
        35=>7503, 37=>16143, 38=>15989, 39=>24386, 40=>24283, 41=>34632, 42=>34650,
        _=>0
    };

    internal static bool CanStrike(bool enabled,ulong id,ISet<ulong> sent,uint job,uint adjusted)
    {
        if(!enabled || id is 0 or 0xE0000000 || sent.Contains(id))return false;
        uint basic=RescueAction(job);
        return basic!=0 && (basic==adjusted || (basic,adjusted) is
            (97,16495) or (119,127 or 3568 or 7431 or 16533 or 25859) or (163,172 or 3579) or
            (17869,3584 or 7435 or 16541 or 25865) or (2866,7411) or (3596,3598 or 7442 or 16555 or 25871) or
            (7503,7524 or 37004) or (24283,24306 or 24312) or (34650,34651 or 34652 or 34653 or 34654 or 34655));
    }

    // Selecting an actor never consumes a shot. Only reselect on a new
    // attempt, so a manual change of target cannot start a targeting loop.
    internal static bool SelectForStrike(ulong id,ulong? current,int attempt,ISet<(ulong,int)> selected)=>
        id is not (0 or 0xE0000000) && current!=id && attempt is 1 or 2 && selected.Add((id,attempt));

    internal static Vector3? RescueStep(Vector3 from,Vector3 target,Vector3 marker,uint range)
    {
        if(range is not (562 or 565 or 566) || !float.IsFinite(Vector3.DistanceSquared(from,target)) ||
            !float.IsFinite(Vector3.DistanceSquared(from,marker)) || Vector3.DistanceSquared(from,marker)>12*12 ||
            Vector3.DistanceSquared(target,marker)>20*20 || MathF.Abs(from.Y-target.Y)>3)return null;
        var direction=target-from;
        direction.Y=0;
        if(direction.LengthSquared() is <6.25f or >625)return null;
        var step=from+1.25f*Vector3.Normalize(direction);
        return Vector3.DistanceSquared(step,marker)<=12*12 ? step : null;
    }

    internal const uint RainOfDeath=117;
    // Rain is centred on the enemy, not the player. Keep a margin for
    // moving enemies and for hitboxes just outside the eight-yalm area.
    internal static RescueUnit[] RainTargets(uint job,int level,bool enabled,bool tried,ulong center,
        IEnumerable<RescueUnit> nearby)
    {
        if(!enabled || tried || job!=23 || level<45 || center is 0 or 0xE0000000)return [];
        var targets=new List<RescueUnit>();
        foreach(var unit in nearby)
        {
            if(!float.IsFinite(unit.Distance) || !float.IsFinite(unit.Radius) ||
                unit.Radius<0 || unit.Distance<0)return [];
            if(unit.Distance>9+unit.Radius)continue;
            if(!unit.Fresh || unit.Hp==0 || unit.Id is 0 or 0xE0000000 || unit.Distance>7.5f ||
                targets.Any(x=>x.Id==unit.Id))return [];
            targets.Add(unit);
        }
        return targets.Count>=2 && targets.Any(x=>x.Id==center && x.Distance<.1f)?targets.ToArray():[];
    }

    // A raw range probe may disagree with the targeted hotbar check on a
    // weapon-range shot. Only accept a close, visible, verified bow target
    // with both the selected-target check and the action status ready.
    internal static bool RescueReady(uint job,uint action,uint raw,uint status,bool targetedRange,
        bool sight,float distance) =>
        status==0 && (raw==0 || raw is 565 or 566 && (job is 5 or 23 && action is 97 or 16495 || job==23 && action==RainOfDeath) &&
            targetedRange && sight && distance is >=0 and <=15);

    internal static bool CanResume(bool fighting,bool npcPresent,bool sawFight,bool changed,bool confirmed)=>
        !fighting && npcPresent && (sawFight || changed || confirmed);

    // A successful request can still be rejected by the server. Permit one
    // retry only on an explicit rejection with unchanged HP on the same actor.
    internal static RescueReceipt Receipt(TimeSpan elapsed,bool rejected,bool present,bool dead,
        uint before,uint hp,int requests)
    {
        if(!present || dead || hp==0)return RescueReceipt.Gone;
        if(hp<before)return RescueReceipt.Damaged;
        if(rejected && elapsed.TotalSeconds>=1.5)
            return requests==1 && hp==before ? RescueReceipt.Retry : RescueReceipt.Unconfirmed;
        return elapsed.TotalSeconds>=6 ? RescueReceipt.Unconfirmed : RescueReceipt.Wait;
    }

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
    internal static int RetainerTarget(int configured,int observed)=>
        configured is >=1 and <=10 ? configured : Math.Clamp(observed,2,10);

    internal static int HiredCount(VentureBellResult result,int rows,int hired)=>
        result==VentureBellResult.NoneHired ? 0 :
        result==VentureBellResult.HiringLocked || Math.Max(rows,hired) is <=0 or >10 ? -1 : Math.Max(rows,hired);

    internal static int MissingRetainers(int hired,int target)=>
        hired<0 || target is <1 or >10 ? 0 : Math.Max(0,target-hired);

    internal static string SwitchStatus(string target,string world,bool returning,string? live,string? failure)
    {
        if(!string.IsNullOrWhiteSpace(failure))return target+" · "+failure;
        if(string.IsNullOrWhiteSpace(live))return (returning?"Returning to ":"Loading ")+target+" @ "+world;
        var detail=live.Contains(target,StringComparison.OrdinalIgnoreCase)?live:target+" · "+live;
        return returning?"Returning · "+detail:detail;
    }

    // A rebuilding display cache is not a confirmed submarine return.
    internal static bool WaitForTimers(DateTimeOffset? until,DateTimeOffset now)=>!until.HasValue || now<until.Value;
    internal static string WithNextRetry(string status,IEnumerable<(string Name,DateTimeOffset After)> retries,DateTimeOffset now)
    {
        var next=retries.Where(r=>r.After>now).OrderBy(r=>r.After).FirstOrDefault();
        if(next.Name==null)return status;
        return $"{next.Name} · retry after {next.After.ToLocalTime():HH:mm:ss} · {status}";
    }
    internal static VentureContinuation NextCharacter(int remaining,bool? fleetPriority)=>
        remaining<=0 || fleetPriority==false ? VentureContinuation.Continue :
        fleetPriority==true ? VentureContinuation.Submarines : VentureContinuation.Wait;

    // A suspended quote still belongs to the front character, even on a
    // one-character run. A finished bell visit can leave the queue as usual.
    internal static int AfterBell(int queued,bool unfinishedGear)=>Math.Max(0,queued-(unfinishedGear?0:1));
    internal static bool SafeToRequote(bool sameFleet,bool reviewed,int paid,bool moving,bool interrupted)=>
        sameFleet && !reviewed && paid==0 && !moving && !interrupted;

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

    // The southern stalls are around a divider, not straight across the deck.
    // Use the public aisle in either direction. The walker checks each segment
    // against live geometry and the final approach uses the actual NPC.
    private static readonly Vector3[] VendorLane =
    [
        new(164.5f,15.5f,-93.5f), new(166.6f,15.5f,-90.1f),
        new(167.8f,15.5f,-87.5f), new(166.8f,15.5f,-84.7f),
        new(164.4f,15.5f,-81.5f), new(162.5f,15.5f,-75.9f),
        new(160.4f,15.7f,-72.5f), new(158.3f,15.7f,-70.5f)
    ];

    private static int Nearest(Vector3[] route,Vector3 at)
    {
        int best=0;
        for(int i=1;i<route.Length;i++)
            if(Vector3.DistanceSquared(at,route[i])<Vector3.DistanceSquared(at,route[best]))best=i;
        return best;
    }

    public static Vector3[] VendorApproach(uint territory,Vector3 player,uint npc,Vector3 target)
    {
        if(territory!=133 || npc is <1000215 or >1000218 ||
            target.X is <150 or >176 || target.Y is <14 or >17 || target.Z is <-88 or >-60 ||
            Vector3.DistanceSquared(player,target)<=12*12)return [];
        var aisle=VendorLane[..(Nearest(VendorLane,target)+1)];
        Vector3[] route=[..MarketRoute[..^1],..aisle];
        if(Vector3.DistanceSquared(player,new(102.2f,8.55f,-108.5f))<=64)
            return route;
        // Coming from the public bell, stay on the raised market deck.
        if(player is {X:>=153 and <=168,Y:>=15 and <=16.5f,Z:>=-140 and <-99})
            return player.Z<-117 ? [MarketRoute[8],MarketRoute[7],..aisle] : [MarketRoute[7],..aisle];
        int join=Nearest(route,player);
        if(Vector3.DistanceSquared(player,route[join])>36 || MathF.Abs(player.Y-route[join].Y)>1.2f)return [];
        return route[join..];
    }

    public static Vector3[] Approach(uint territory, Vector3 player, Vector3 bell)
    {
        if (territory != 133 || Vector3.DistanceSquared(bell, new(160.23f,15.67f,-136.37f)) > 9) return [];
        if (Vector3.DistanceSquared(player, new(102.2f,8.55f,-108.5f)) <= 64) return MarketRoute;
        // Rejoin from the market after gear shopping, without going back down.
        if (player.Y is >= 15 and <= 16.5f && player.X is >= 150 and <= 174 &&
            player.Z is >= -99 and <= -64)
        {
            if(player.Z<=-94)return MarketRoute[7..];
            return [..VendorLane.Take(Nearest(VendorLane,player)+1).Reverse(),..MarketRoute[7..]];
        }
        // Resume from the ramp if shopping was deferred on the way up.
        int join=Nearest(MarketRoute,player);
        if(join<7 && Vector3.DistanceSquared(player,MarketRoute[join])<=25 &&
            MathF.Abs(player.Y-MarketRoute[join].Y)<=1.2f)return MarketRoute[join..];
        return [];
    }

    public static bool Reached(Vector3 player, Vector3 point) =>
        MathF.Abs(player.Y - point.Y) < 1.2f && Vector3.DistanceSquared(player, point) <= 1.6f * 1.6f;
}

// Local route recovery owns no quest progress and never changes the batch.
internal sealed class VentureRouteRecovery(uint quest,int sequence,int step,uint territory,Vector3 goal)
{
    internal bool Matches(uint id,int seq,int index,uint zone,Vector3 destination)=>
        id==quest && seq==sequence && index==step && zone==territory && Vector3.DistanceSquared(goal,destination)<4;
    internal int Attempts { get; private set; }
    private int stationary;
    internal int FailuresHere(Vector3 position)=>Vector3.DistanceSquared(Origin,position)<=4?stationary:0;
    internal bool AvoidShortcut { get; private set; }
    internal bool FlightTried { get; private set; }
    internal Vector3 Origin { get; private set; }
    internal DateTimeOffset RecheckAt { get; private set; }
    // Switch between coarse live floor checks, the terrain mesh, map bends
    // with fine probes, and a narrower search independent of the map.
    internal int Strategy=>Attempts==0?0:(Attempts-1)%4;
    internal void Failed(DateTimeOffset now,Vector3 origin,bool shortcut,bool flight)
    {
        stationary=FailuresHere(origin)+1;
        Origin=origin;
        Attempts++;
        AvoidShortcut|=shortcut;
        FlightTried|=flight;
        RecheckAt=now.AddMilliseconds(Attempts<=2?350:Math.Min(6000,500*Attempts));
    }
    internal bool Ready(DateTimeOffset now,Vector3 position)=>now>=RecheckAt || Vector3.DistanceSquared(Origin,position)>1;
    internal bool TryFlight(bool rescue,bool unlocked,bool airborne,float distance)
    {
        if(airborne)return true;
        if(!rescue || !unlocked || FlightTried || distance<=12)return false;
        FlightTried=true;
        return true;
    }
}

// Automatic retainer adventures can change estates only before requesting
// a list. Existing bell sessions and seller actions own their own receipts.
internal enum MissingBellAction { Wait, TryPrivate, Skip }
internal sealed class MissingEstateBell
{
    private DateTimeOffset? first;
    private DateTimeOffset last;
    private bool house;

    internal void Reset() => first = null;

    internal MissingBellAction Observe(bool privateHouse, bool idle, bool beforeInteraction,
        ulong startBell, DateTimeOffset now)
    {
        if (!idle || !beforeInteraction || startBell != 0)
        {
            Reset();
            return MissingBellAction.Wait;
        }
        if (first == null || privateHouse != house || now < last || now - last > TimeSpan.FromSeconds(2))
        {
            first = now;
            house = privateHouse;
        }
        last = now;
        if (now - first.Value < TimeSpan.FromSeconds(15)) return MissingBellAction.Wait;
        Reset();
        return privateHouse ? MissingBellAction.Skip : MissingBellAction.TryPrivate;
    }
}
