using System.Numerics;

namespace EquinoxCompanion;

// Journal owns the meeting decision. A detour never replaces a character's
// home world, a delivery manifest or the trade's inventory baselines.
internal sealed record DeliveryDetour(string LegId,int Attempt,string[] Blocked,string World,string Stop,bool Exhausted,long RetryAt=0,bool Refreshed=false)
{
    internal bool Matches(string id,int attempt)=>LegId==id && Attempt==attempt &&
        (Blocked is {Length:>0 and <=128} || Refreshed && Blocked is {Length:0});
    internal bool ValidChoice(string[] worlds,string[] stops)=>!Exhausted && !string.IsNullOrEmpty(World) &&
        !Blocked.Contains(World) && worlds.Contains(World) && stops.Contains(Stop);

    // The caller supplies the live actor matched to the current delivery partner.
    // A visible actor can still be outside trade range or behind a fence.
    internal static bool LocalApproach(string target,string? current,Vector3? self,Vector3? partner)=>
        !string.IsNullOrEmpty(target) && current==target && self is {} from && partner is {} to &&
        float.IsFinite(Vector3.DistanceSquared(from,to));

    // Close to the trade partner, solve for a reachable, visible position
    // within trade range without first detouring back to a mapped road.
    internal static bool ShortApproach(Vector3 self,Vector3 target) =>
        Vector3.DistanceSquared(self,target)<=16*16 && MathF.Abs(self.Y-target.Y)<1.2f;

    internal static bool Rejected(NativeTravelStage stage,bool selecting,bool committed,string text)=>
        NativeTravelPolicy.VisitRefused(stage,selecting,committed,text);

    internal static bool StillBlocked(string rejected,string? agreed,bool current,string? donorWorld) =>
        agreed!=null ? agreed==rejected : !current || string.IsNullOrEmpty(donorWorld) || donorWorld==rejected;

    internal static bool MayChangeVenue(bool ready,bool verified,bool paused,bool started,int armed,int baselines,
        int receipts,bool busy) =>
        ready && verified && !paused && !started && armed==0 && baselines==0 && receipts==0 && !busy;

    internal static string? PublicStop(uint id,string name)=>id switch{
        2=>"Gridania", 8=>"Limsa Lominsa", 9=>"Ul’dah",
        >0 when name=="Bentbranch Meadows"=>name, _=>null
    };
    internal static int Priority(string world,string dc,uint region,string carrier,string carrierDc,uint carrierRegion)=>
        world==carrier?0:dc==carrierDc?1:region==carrierRegion?2:region==4?3:4;
}
