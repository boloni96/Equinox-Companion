namespace EquinoxCompanion;

internal sealed record BagStorageChoice(string Key,string Name);

// The collapsed picker needs only the selected label. A menu snapshot is for
// browsing, never authorization to transfer to a previously seen destination.
internal sealed class BagStoragePicker
{
    private ulong owner;
    private BagStorageChoice[]? visible;
    internal BagStorageChoice? Selected {get;private set;}

    internal void SetOwner(ulong character)
    {
        if(character==owner)return;
        owner=character;
        Selected=null;
        visible=null;
    }

    internal BagStorageChoice[] Options(bool open,Func<BagStorageChoice[]> read)
    {
        if(!open || owner==0){visible=null;return [];}
        if(visible!=null)return visible;
        visible=read();
        if(Selected is {} prior)Selected=visible.FirstOrDefault(row=>row.Key==prior.Key);
        return visible;
    }

    internal void Select(BagStorageChoice choice)
    {
        if(visible?.Contains(choice)==true)Selected=choice;
    }

    internal string? Recheck(ulong character,Func<BagStorageChoice[]> read)
    {
        SetOwner(character);
        if(Selected is not {} choice)return null;
        Selected=read().FirstOrDefault(row=>row.Key==choice.Key);
        return Selected?.Key;
    }

    internal static BagStorageChoice[] Build(DiscoveryReadIndex index,SharedRoster? roster,string actor)
    {
        if(string.IsNullOrEmpty(actor) || actor=="0")return [];
        var bags=index.StorageFor(actor)
            .Where(e=>e.Storage!=null && LocalStoragePolicy.View(e.Storage.Key,3))
            .Select(e=>new BagStorageChoice(e.Storage!.Key,e.Storage.Name));
        var houses=HousingStorageCatalog.ForCharacter(roster,index.HousingStorage(),actor)
            .SelectMany(home=>home.Locations)
            .Where(e=>uint.TryParse(e.Key.AsSpan(e.Key.LastIndexOf(':')+1),out var type) && LocalStoragePolicy.Storeroom(type))
            .Select(e=>new BagStorageChoice(e.Key,e.Name));
        return bags.Concat(houses).DistinctBy(e=>e.Key).OrderBy(e=>e.Name).ToArray();
    }
}
