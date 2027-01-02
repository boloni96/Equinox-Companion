namespace EquinoxCompanion;

// A preparation hint permits a head start only. The final venue still comes
// from the checked offer, even if the donor moves during the withdrawal.
internal static class CollectionTravelPolicy
{
    internal static bool CanDeferHome(bool refused,bool retried,bool committed,bool sameDonor,
        bool beforeOffer,bool idle) => refused && retried && !committed && sameDonor && beforeOffer && idle;

    internal static CollectionStorageSource Accessible(CollectionStorageSource requested,bool homeDeferred) =>
        homeDeferred ? requested & (CollectionStorageSource.Armoury | CollectionStorageSource.Saddlebag |
            CollectionStorageSource.PremiumSaddlebag) : requested;

    internal enum TeleportReadiness { Wait, Locked, Available }
    internal static TeleportReadiness Ready(bool? unlocked,bool pending) =>
        pending || !unlocked.HasValue ? TeleportReadiness.Wait :
        unlocked.Value ? TeleportReadiness.Available : TeleportReadiness.Locked;

    internal readonly record struct Target(string World,string Venue,uint Zone);
    internal enum Step { Wait, Visit, Estate, Market, Teleport }

    internal static Target? Resolve(string leg,int attempt,string hintLeg,int hintAttempt,string venue,
        DateTimeOffset seen,DateTimeOffset now,string home,string? location,uint zone)
    {
        if(string.IsNullOrWhiteSpace(leg) || hintLeg!=leg || attempt<0 || hintAttempt!=attempt ||
           seen>now || now-seen>=TimeSpan.FromSeconds(12) || string.IsNullOrWhiteSpace(home))return null;
        return venue switch{
            "world" or "estate"=>new Target(home,venue,0),
            "current" when !string.IsNullOrWhiteSpace(location) && zone is >0 and <65536
                =>new Target(location,venue,zone),
            _=>null
        };
    }

    // Never follow a changing hint across multiple worlds or pay for another
    // teleport. A failed early attempt leaves the ordinary meeting logic intact.
    internal static Step Next(Target target,string current,uint zone,bool allowVisit,string? visitAttempted,bool localAttempted)
    {
        if(localAttempted || string.IsNullOrWhiteSpace(current) || zone==0 ||
           visitAttempted!=null && visitAttempted!=target.World)return Step.Wait;
        if(current!=target.World)return allowVisit && visitAttempted==null ? Step.Visit : Step.Wait;
        if(target.Venue=="estate")return Step.Estate;
        if(target.Venue!="current" || target.Zone==zone)return Step.Wait;
        return target.Zone==133 ? Step.Market : Step.Teleport;
    }

    internal static SharedHouse? Estate(string world,string fc,IEnumerable<SharedHouse> houses)
    {
        if(!ulong.TryParse(fc,out var id) || id==0)return null;
        var matches=houses.Where(h=>h.Type=="Free Company house" && h.World==world && h.FcId==fc &&
            !string.IsNullOrWhiteSpace(h.District) && h.Ward is >=1 and <=30 && h.Plot is >=1 and <=60)
            .DistinctBy(h=>(h.District,h.Ward,h.Plot)).Take(2).ToArray();
        return matches.Length==1 ? matches[0] : null;
    }
}
