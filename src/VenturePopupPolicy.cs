using System.Numerics;

namespace EquinoxCompanion;

internal static class VenturePopupPolicy
{
    // Neither the trigger's position nor last frame's wrapped content determines
    // the next width. The parent viewport can start on a secondary display.
    internal static (Vector2 Center,float Width,float MaxHeight) Bounds(
        Vector2 origin,Vector2 size,float font,float columns)=>
        (origin+size*.5f,
         MathF.Max(1,MathF.Floor(MathF.Min(font*columns,size.X*.94f))),
         MathF.Max(1,MathF.Floor(size.Y*.9f)));

    internal sealed class StorageReview(ulong owner,uint home,SupplyPiece[] chosen)
    {
        internal readonly SupplyPiece[] Pieces=chosen.ToArray();
        private static (uint,int,int,bool,GearStorageDestination) Key(SupplyPiece piece)=>
            (piece.Id,piece.Bag,piece.Slot,piece.OtherHq,piece.OtherStorage);
        private readonly HashSet<(uint,int,int,bool,GearStorageDestination)> keys=
            chosen.Where(p=>p.CanStoreOther).DistinctBy(p=>p.Id).Select(Key).ToHashSet();
        internal bool Matches(ulong character,uint world,SupplyPiece[] current)=>
            owner!=0 && home!=0 && character==owner && world==home &&
            Pieces.Length>0 && keys.Count==Pieces.Length && current.Length==Pieces.Length &&
            current.All(p=>p.CanStoreOther) && keys.SetEquals(current.Select(Key));
    }
}
