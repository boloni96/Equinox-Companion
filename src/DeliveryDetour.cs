namespace EquinoxCompanion;

// Journal owns the meeting decision. A detour never replaces a character's
// home world, a delivery manifest or the trade's inventory baselines.
internal sealed record DeliveryDetour(string LegId,int Attempt,string[] Blocked,string World,string Stop,bool Exhausted,long RetryAt=0,bool Refreshed=false)
{
    internal bool Matches(string id,int attempt)=>LegId==id && Attempt==attempt &&
        (Blocked is {Length:>0 and <=128} || Refreshed && Blocked is {Length:0});
    internal bool ValidChoice(string[] worlds,string[] stops)=>!Exhausted && !string.IsNullOrEmpty(World) &&
        !Blocked.Contains(World) && worlds.Contains(World) && stops.Contains(Stop);

    internal static bool Rejected(NativeTravelStage stage,bool selecting,bool committed,string text)=>
        !committed && (stage==NativeTravelStage.WorldConfirm || stage==NativeTravelStage.WorldList && selecting) &&
        text.Trim().Equals("This World is experiencing congestion. Character movement is limited at this time.",StringComparison.OrdinalIgnoreCase);

    internal static string? PublicStop(uint id,string name)=>id switch{
        2=>"Gridania", 8=>"Limsa Lominsa", 9=>"Ul’dah",
        >0 when name=="Bentbranch Meadows"=>name, _=>null
    };
    internal static int Priority(string world,string dc,uint region,string carrier,string carrierDc,uint carrierRegion)=>
        world==carrier?0:dc==carrierDc?1:region==carrierRegion?2:region==4?3:4;
}
