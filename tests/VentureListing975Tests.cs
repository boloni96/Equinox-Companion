using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Policy=EquinoxCompanion.VentureRewardPolicy;
using Slots=System.Collections.Generic.Dictionary<(int Bag,int Slot),uint>;

internal static class VentureListing975Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Venture listing · "+why);
            checks++;
        }

        // Stage only the spear. Six other rewards must stay in the Armoury.
        var now=DateTimeOffset.FromUnixTimeSeconds(1798470000);
        var stamp=new SupplyStamp(101,3500,1,now.ToUnixTimeSeconds(),true,"Scout");
        var spear=new SupplyPiece(stamp.Item,stamp.Bag,stamp.Slot,"",stamp,true);
        var source=(spear.Bag,spear.Slot);
        var destination=(Bag:3,Slot:34);
        var before=new Slots
        {
            [source]=spear.Id,[(3500,3)]=102,[(3201,9)]=103,[(3500,17)]=104,
            [(3209,11)]=105,[(3206,8)]=106,[(3300,12)]=107,
            [(0,0)]=0,[(1,24)]=0,[(2,7)]=88,[destination]=0,[(3500,2)]=0
        };
        var staged=new Slots(before){[source]=0,[destination]=spear.Id};
        Check(Policy.ReturnedToInventory(spear,before,staged)==destination,
            "accept the game's last bag slot even with earlier empty slots");
        Check(Policy.ReturnedToInventory(spear,before,new Slots(before){[source]=0,[(0,0)]=spear.Id})==(0,0) &&
            Policy.ReturnedToInventory(spear,before,new Slots(before){[source]=0,[(3500,2)]=spear.Id})==null,
            "the first bag slot is valid, another Armoury slot is not");
        Check(Policy.ReturnedToInventory(spear,before,before)==null &&
            Policy.ReturnedToInventory(spear,before,new Slots(staged){[source]=spear.Id})==null,
            "unchanged or copied gear is not a move");
        var duplicate=new Slots(before){[(0,0)]=spear.Id};
        Check(Policy.ReturnedToInventory(spear,duplicate,new Slots(staged){[(0,0)]=spear.Id})==null &&
            Policy.ReturnedToInventory(spear,before,new Slots(staged){[(1,24)]=spear.Id})==null,
            "reject duplicates before or after the move");
        Check(Policy.ReturnedToInventory(spear,before,new Slots(staged){[(3500,3)]=0,[(1,24)]=102})==null &&
            Policy.ReturnedToInventory(spear,before,new Slots(staged){[destination]=0,[(2,7)]=spear.Id})==null,
            "reject a second move or an overwritten bag item");
        Check(Policy.ReturnedToInventory(spear with{Receipt=null},before,staged)==null &&
            Policy.ReturnedToInventory(spear with{Receipt=stamp with{Retired=true}},before,staged)==null,
            "only a live verified receipt can follow a move");

        var sent=spear with{Bag=destination.Bag,Slot=destination.Slot,
            Receipt=stamp with{Bag=destination.Bag,Slot=destination.Slot}};
        var cap=new MarketStock(3,201,"Cap",false,1,46511,now,Materia:"");
        var listing=new MarketStock(5,spear.Id,"Spear",false,1,95926,now,Materia:"");
        MarketStock[] stock=[cap],observed=[cap,listing];
        var gone=new Slots(staged){[destination]=0};
        var restored=new Slots(before);
        bool Listed(Slots live,MarketStock[] reopened)=>
            Policy.ListingConfirmed(stock,observed,reopened,sent,listing.Price,live);
        bool Reversed(Slots live,MarketStock[] reopened)=>
            Policy.ReversedTransfer(spear,sent,before,live,stock,reopened);

        Check(Policy.Posted(stock,observed,spear.Id,listing.Price,true) &&
            !Listed(restored,[cap]) && Reversed(restored,[cap]),
            "optimistic sale reversed to the original Armoury slot with all six other pieces intact");
        Check(Listed(gone,[cap,listing]) && !Reversed(gone,[cap,listing]),
            "a confirmed listing cannot also be a reversal");
        Check(!Listed(restored,[cap,listing]) && !Reversed(restored,[cap,listing]) &&
            !Listed(gone,[cap]) && !Reversed(gone,[cap]),
            "conflicting inventory and market evidence stays unresolved");
        Check(!Reversed(staged,[cap]) && !Reversed(new Slots(restored){[destination]=88},[cap]) &&
            !Reversed(new Slots(restored){[(3201,9)]=0},[cap]),
            "a staged item, reused destination or changed neighbour prevents reversal");
        var partial=new Slots(restored);
        partial.Remove((0,0));
        Check(!Reversed(partial,[cap]) && !Reversed(new Slots(gone){[(3500,2)]=spear.Id},[cap]),
            "an incomplete snapshot or the same spear in another slot stays unresolved");
        Check(!Reversed(restored,[cap with{Price=cap.Price+1}]) &&
            !Reversed(restored,[cap,listing with{ItemId=202}]),
            "repricing or another new listing changes the retainer's original stock");
        Check(!Policy.ReversedTransfer(spear,sent,duplicate,new Slots(duplicate),stock,[cap]) &&
            !Policy.ReversedTransfer(spear,sent with{Receipt=sent.Receipt! with{At=stamp.At+1}},
                before,restored,stock,[cap]),
            "an identical item or a different venture stamp cannot restore the receipt");
        Console.WriteLine($"PASS 975 venture listings · {checks} transfer and receipt checks");
    }
}
