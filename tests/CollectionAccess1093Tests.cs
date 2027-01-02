using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Source = EquinoxCompanion.CollectionStorageSource;
using Ready = EquinoxCompanion.CollectionTravelPolicy.TeleportReadiness;

internal static class CollectionAccess1093Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int count=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Collection travel recovery · "+reason);
            count++;
        }
        Check(CollectionTravelPolicy.Ready(null,false)==Ready.Wait,"unknown shard");
        Check(CollectionTravelPolicy.Ready(null,true)==Ready.Wait,"unknown and pending");
        Check(CollectionTravelPolicy.Ready(true,true)==Ready.Wait,"existing teleport");
        Check(CollectionTravelPolicy.Ready(false,true)==Ready.Wait,"wait for existing teleport");
        Check(CollectionTravelPolicy.Ready(false,false)==Ready.Locked,"confirmed lock");
        Check(CollectionTravelPolicy.Ready(true,false)==Ready.Available,"verified unlock");
        bool Defer(bool refused=true,bool retried=true,bool committed=false,bool assigned=true,bool beforeOffer=true,bool idle=true)=>
            CollectionTravelPolicy.CanDeferHome(refused,retried,committed,assigned,beforeOffer,idle);
        Check(Defer(),"two uncommitted refusals before storage");
        Check(!Defer(refused:false),"interrupted or unverified");
        Check(!Defer(retried:false),"still has a retry");
        Check(!Defer(committed:true),"game accepted transfer");
        Check(!Defer(assigned:false),"different handoff or actor");
        Check(!Defer(beforeOffer:false),"offer already made");
        Check(!Defer(idle:false),"storage or trade active");
        for(int i=0;i<=63;i++){
            var selected=(Source)i;
            Check(CollectionTravelPolicy.Accessible(selected,false)==selected,"preserve selection on normal arrival");
            var accessible=CollectionTravelPolicy.Accessible(selected,true);
            Check( (accessible&~selected)==0 &&
                (accessible&(Source.FcChest|Source.Indoor|Source.Outdoor))==0 &&
                accessible==(selected&(Source.Saddlebag|Source.PremiumSaddlebag|Source.Armoury)),
                "limit deferred visit to the donor's selected portable sources");
        }
        Console.WriteLine($"Collection travel recovery · {count} checks passed");
    }
}
