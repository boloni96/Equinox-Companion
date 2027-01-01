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

    internal readonly record struct StorageKey(uint Item,int Bag,int Slot,bool Hq,GearStorageDestination Destination,
        SupplyStamp? Receipt,SupplyGearState State);
    internal static StorageKey Key(SupplyPiece piece)=>
        new(piece.Id,piece.Bag,piece.Slot,piece.OtherHq,piece.OtherStorage,piece.Receipt,piece.GearState);
    internal static bool ValidStorageBatch(SupplyPiece[]? chosen)=>chosen is {Length:>0} &&
        chosen.All(p=>p.CanStoreSelected && p.Verified==chosen[0].Verified) &&
        chosen.DistinctBy(p=>p.Id).Count()==chosen.Length &&
        chosen.DistinctBy(p=>(p.Bag,p.Slot)).Count()==chosen.Length;

    internal sealed class StorageReview(ulong owner,uint home,SupplyPiece[] chosen)
    {
        internal readonly SupplyPiece[] Pieces=chosen.ToArray();
        private readonly HashSet<StorageKey> keys=ValidStorageBatch(chosen)?chosen.Select(Key).ToHashSet():[];
        internal bool Matches(ulong character,uint world,SupplyPiece[] current)=>
            owner!=0 && home!=0 && character==owner && world==home &&
            Pieces.Length>0 && keys.Count==Pieces.Length && current.Length==Pieces.Length &&
            current.All(p=>p.CanStoreSelected) && keys.SetEquals(current.Select(Key));
    }
}
