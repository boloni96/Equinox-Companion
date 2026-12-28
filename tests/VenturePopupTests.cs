using System.Numerics;
using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class VenturePopupTests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Venture popup · "+why);
            checks++;
        }

        var origin=new Vector2(-1920,40);
        var desktop=new Vector2(1920,1000);
        var normal=VenturePopupPolicy.Bounds(origin,desktop,16,30);
        Check(normal.Center==new Vector2(-960,540) && normal.Width==480 && normal.MaxHeight==900,
            "center within the work area including the taskbar offset");
        var large=VenturePopupPolicy.Bounds(origin,desktop,24,30);
        Check(large.Center==normal.Center && large.Width==720,"scale width with the font");
        var narrow=new Vector2(375,240);
        var small=VenturePopupPolicy.Bounds(origin,narrow,30,36);
        Check(small.Width>0 && small.Width<narrow.X && small.MaxHeight>0 && small.MaxHeight<narrow.Y &&
            small.Center==origin+narrow*.5f,"large text on a small display stays inside the viewport");
        Check(small==VenturePopupPolicy.Bounds(origin,narrow,30,36),"bounds do not depend on prior wrapped text");

        var cabinet=new SupplyPiece(101,0,2,"",null,true){OtherStorage=GearStorageDestination.Armoire};
        var dresser=new SupplyPiece(102,3201,9,"",null,true){OtherStorage=GearStorageDestination.Dresser};
        SupplyPiece[] chosen=[cabinet,dresser];
        var review=new VenturePopupPolicy.StorageReview(42,410,chosen);
        chosen[0]=dresser;
        Check(review.Pieces[0]==cabinet && review.Matches(42,410,[dresser,cabinet]),
            "the frozen selection survives a reordered preview");
        Check(!review.Matches(43,410,[cabinet,dresser]) && !review.Matches(42,411,[cabinet,dresser]),
            "reject a character or home world change");
        Check(!review.Matches(42,410,[cabinet]) && !review.Matches(42,410,[cabinet,cabinet]) &&
            !review.Matches(42,410,[cabinet,dresser,cabinet with{Id=103}]),"reject filtered, duplicate or extra items");
        Check(!review.Matches(42,410,[cabinet with{Slot=3},dresser]) &&
            !review.Matches(42,410,[cabinet,dresser with{Bag=0}]) &&
            !review.Matches(42,410,[cabinet,dresser with{OtherHq=true}]),"reject slot, bag or quality changes");
        Check(!review.Matches(42,410,[cabinet with{OtherStorage=GearStorageDestination.Dresser},dresser]) &&
            !review.Matches(42,410,[cabinet,dresser with{OtherStorage=GearStorageDestination.Skip}]),
            "recheck the destination of each reviewed piece");
        Check(!review.Matches(42,410,[cabinet with{Receipt=new(101,0,2,123,true)},dresser]) &&
            !new VenturePopupPolicy.StorageReview(42,410,[]).Matches(42,410,[]),
            "reject a newly identified venture reward or an empty review");
        Console.WriteLine($"PASS venture popups · {checks} layout and storage review checks");
    }
}
