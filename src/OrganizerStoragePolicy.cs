namespace EquinoxCompanion;
public sealed record OrganizerDresserSnapshot(DateTimeOffset At,ArmoirePiece[] Pieces,uint[] Stored,bool CabinetKnown=true)
{
    // Older snapshots only contain pieces accepted by the cabinet.
    public uint[]? DresserItems {get;init;}
    public DateTimeOffset? CabinetAt {get;init;}
    // Older snapshots include appearances but cannot tell how many slots
    // they occupy. Several pieces can share one outfit slot.
    public int? DresserUsed {get;init;}
    public int? DresserCapacity {get;init;}
}
public static class OrganizerStoragePolicy
{
    public static (int Used,int Capacity) DresserUsage(ReadOnlySpan<uint> slots)
    {
        int used=0;
        foreach(uint id in slots)if(id!=0)used++;
        return (used,slots.Length);
    }
    public static bool Cosmetic(int equipLevel,uint itemLevel,bool bonuses)=>equipLevel<=1&&itemLevel<=1&&!bonuses;
    public static bool ExtendWait(int attempts)=>attempts<2;
    public static string Phase(int phase)=>phase switch {0=>"loading storage",1=>"choosing next item",2=>"waiting for withdrawal receipt",3=>"waiting for armoire receipt",_=>"checking storage"};
}
