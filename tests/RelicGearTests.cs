using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class RelicGearTests
{
    [ModuleInitializer] internal static void Run()
    {
        int count=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Relic protection · "+label);
            count++;
        }
        var cfg=new SupplySettings(Enabled:true,Deliver:true,SaleLimit:25000,ArmouryRewards:true)
            {ListRewards=true,KeepAppearances=false,ManualArmoury=true,BagGear=true};
        var sample=new SupplyPiece(6261,3500,35,"",new(6261,3500,35,123,true),true,1,1500)
            {PriceCandidate=true};
        // Even a stale selection with an empty exclusion string and a fresh
        // price cannot authorize either route once a protected ID is present.
        Check(RelicGearPolicy.Series(6261)=="Zodiac" && RelicGearPolicy.Series(1006261)=="Zodiac" &&
            !sample.Automatic && !sample.Approves(sample) && !VentureRewardPolicy.Candidate(sample,cfg),
            "Artemis Bow Zenith protected with first copies off");
        Check(VentureReceiptPolicy.DeliveryBlock(sample,true,[sample],true,[sample],1000,1000,90000)!=null &&
            VentureMarket.Candidates([sample],25000,null).Length==0,"verified relic never goes to GC or Seller");
        var other=sample with{Receipt=null,OtherStorage=GearStorageDestination.Dresser};
        Check(VentureReceiptPolicy.DeliveryBlock(other,true,[other],false,[other],1000,1000,90000)!=null &&
            VentureRewardPolicy.OtherStorageMatch(other,[other]),"manual GC selection blocked independently of storage");
        var ring=other with{Id=8575,Rarity=4};
        Check(ring.RelicProtected && !ring.Approves(ring) && !RelicGearPolicy.Protected(99999,4,false) &&
            RelicGearPolicy.Protected(99999,4,true),"purple equipment fallback including Eternity Ring");
        foreach(uint id in new uint[]{1665,7887,2306,6266,10064,13624,16063,17742,17832,21942,22005,24792,
            30245,32686,32792,33479,38419,40951,47027,47890,51021,51950,2327,10142,29612,31724,
            33154,38715,41201,45679,51788})
            Check(RelicGearPolicy.Protected(id,3,true),"stage, shield, armor or tool "+id);
        foreach(uint id in new uint[]{9052,39630,42886,17741,17833,21941,22306,30227,32687,51022,51951})
            Check(!RelicGearPolicy.Protected(id,3,true),"ordinary gear outside relic ranges "+id);
        Check(Enumerable.Range(1,53000).Count(id=>RelicGearPolicy.Series((uint)id)!=null)==1980,
            "known stage count including unfinished weapons, shields and upgrade sets");
        var ordinary=sample with{Id=9052,Receipt=sample.Receipt! with{Item=9052}};
        Check(ordinary.Automatic && ordinary.Approves(ordinary) && VentureRewardPolicy.Candidate(ordinary,cfg),
            "ordinary venture rewards keep their existing permissions");
        Console.WriteLine($"PASS relic protection · {count} checks");
    }
}
