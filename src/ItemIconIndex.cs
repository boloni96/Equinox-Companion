namespace EquinoxCompanion;

// Shared by the item lists on the UI thread. Keep only numeric IDs here.
// Dalamud owns the texture and its lifetime.
internal sealed class ItemIconIndex(Func<uint,uint> readIcon)
{
    private readonly Dictionary<uint,uint> fallback=[];

    internal static uint BaseItem(uint raw)=>raw<2_000_000?raw%500_000:0;

    internal uint Resolve(uint item,IReadOnlyDictionary<uint,uint>? catalog)
    {
        if(item==0)return 0;
        if(catalog!=null && catalog.TryGetValue(item,out uint icon) && icon!=0)return icon;
        if(!fallback.TryGetValue(item,out icon))fallback[item]=icon=readIcon(item);
        return icon;
    }
}
