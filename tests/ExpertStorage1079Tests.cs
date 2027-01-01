using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Destination=EquinoxCompanion.GearStorageDestination;

internal static class ExpertStorage1079Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool pass,string message)
        {
            if(!pass)throw new InvalidOperationException("Expert storage · "+message);
            checks++;
        }

        // An HQ venture reward, plus a plain
        // no-seals copy and two offers still awaiting market evaluation.
        var hq=new SupplyGearState(true,0,0,0,false,false,false,false);
        var sleeves=new SupplyPiece(14739,3,16,hq.Block(),new(14739,3,16,1000,true,"Retainer"),true)
            {Rarity=2,GearState=hq,OtherStorage=Destination.Dresser};
        SupplyPiece Reward(uint id,int slot,uint rarity,string block,Destination destination=Destination.Dresser)=>
            new(id,1,slot,block,new(id,1,slot,123,true),true){Rarity=rarity,OtherStorage=destination};
        var cap=Reward(17462,33,1,"Rarity · no Expert Delivery");
        var green=Reward(99001,1,2,"Check home market");
        var blue=Reward(99002,2,3,"Above ceiling",Destination.Armoire);
        var ready=Reward(99003,3,3,"");
        var all=new[]{sleeves,cap,green,blue,ready};
        Check(sleeves.Verified && sleeves.CanStoreSelected && !sleeves.CanStoreOther,"verified HQ manual storage");
        Check(hq.Block()=="HQ" && !sleeves.CanDeliver && !sleeves.StoreReward,"no automatic permission");
        Check(all.Where(p=>p.NonGcStorage).SequenceEqual(new[]{sleeves,cap}),"exclude prices and eligible GC gear");
        Check(all.Count(p=>p.MatchesRarity(0))==5,"all rarities");
        Check(all.Count(p=>p.MatchesRarity(1))==4,"green and blue");
        Check(all.Count(p=>p.MatchesRarity(2))==2 && all.Count(p=>p.MatchesRarity(3))==2,"individual filters");
        Check(all.Where(p=>p.MatchesRarity(2) && p.NonGcStorage).Single()==sleeves,"green blocked only");
        Check(cap.MatchesRarity(4) && (cap with{Rarity=4}).MatchesRarity(5) &&
            (cap with{Rarity=7}).MatchesRarity(6) && !cap.MatchesRarity(7),"other rarities");
        Check(green.RarityLabel=="Green" && blue.RarityLabel=="Blue","label matches filter");
        Check((green with{GearState=default(SupplyGearState) with{Bond=1}}).NonGcStorage,"spiritbond");
        var dyed=default(SupplyGearState) with{Dye2=7};
        Check(!dyed.CanStore(true) && dyed.CanStore(false) && dyed.Block()=="dyed","respect second dye and preference");
        Check(!(blue with{GearState=dyed}).CanStoreSelected && (green with{GearState=dyed}).NonGcStorage,"dye dresser only");
        foreach(var unsafeState in new[]{hq with{Materia=true},hq with{Applied=true},hq with{Special=true},hq with{Repair=true}})
            Check(!(sleeves with{GearState=unsafeState}).CanStoreSelected && !unsafeState.CanStore(false),"protected copy");
        Check(!(sleeves with{CollectionStored=true}).CanStoreSelected,"already recorded");
        Check(!(sleeves with{OtherStorage=Destination.Skip}).CanStoreSelected,"exclusion");
        Check(!(sleeves with{VerifiedLocations=[(3,16),(3,17)]}).CanStoreSelected,"duplicate copies");
        Check(!(sleeves with{Receipt=sleeves.Receipt! with{Retired=true}}).CanStoreSelected,"retired receipt");

        var review=new VenturePopupPolicy.StorageReview(42,410,[sleeves,cap]);
        Check(review.Matches(42,410,[cap,sleeves]),"same selection reordered");
        Check(!review.Matches(42,410,[cap]) && !review.Matches(42,411,[cap,sleeves]) &&
            !review.Matches(43,410,[cap,sleeves]),"filter, world or owner changed");
        Check(VentureRewardPolicy.SelectedStorageMatch(sleeves,review.Pieces),"route accepts reviewed exact reward");
        foreach(var changed in new[]{sleeves with{Receipt=null},sleeves with{Receipt=sleeves.Receipt! with{Moves=2}},
            sleeves with{Receipt=sleeves.Receipt! with{At=123}},sleeves with{Slot=5},sleeves with{GearState=default},
            sleeves with{OtherStorage=Destination.Armoire},sleeves with{CollectionStored=true}})
        {
            Check(!review.Matches(42,410,[cap,changed]),"review invalidated");
            Check(!VentureRewardPolicy.SelectedStorageMatch(changed,review.Pieces),"copy changed on arrival");
        }
        var other=cap with{Receipt=null};
        Check(VenturePopupPolicy.ValidStorageBatch([other]) && VentureRewardPolicy.SelectedStorageMatch(other,[other]),
            "other gear still works");
        Check(!VenturePopupPolicy.ValidStorageBatch([sleeves,other]),"cannot mix sources");
        Check(!VenturePopupPolicy.ValidStorageBatch([sleeves,sleeves]) &&
            !VenturePopupPolicy.ValidStorageBatch([other,other with{Id=1111}]),"duplicate item or slot");
        Check(!VenturePopupPolicy.ValidStorageBatch([]) && !VenturePopupPolicy.ValidStorageBatch(null),"empty");
        Console.WriteLine($"PASS Expert storage 1079 · {checks} checks");
    }
}
