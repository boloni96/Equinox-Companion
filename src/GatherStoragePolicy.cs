namespace EquinoxCompanion;

public sealed record GatherStorageSettings(bool Enabled=false,string Materials="Entrust Everything",
    string Crystals="Crystals",int FreeSlots=2,int CrystalLimit=9999);

internal static class GatherStoragePolicy
{
    internal const string Gathered="*gatherable*";
    internal static bool MaterialDue(GatherStorageSettings cfg,int room)=>cfg.Enabled &&
        cfg.Materials.Length>0 && room<=Math.Clamp(cfg.FreeSlots,0,10);
    internal static bool CrystalDue(GatherStorageSettings cfg,ChestStack row)=>cfg.Enabled &&
        cfg.Crystals.Length>0 && CrystalStorage.IsItem(row.Item) && row.Quantity>=Math.Clamp(cfg.CrystalLimit,9000,9999);

    // Apply the selected preset without changing the open Organizer plan.
    // Transfer all listed stock above Keep. A withdrawal quantity is not a keep amount.
    internal static StorageRoute[] Routes(GatherStorageSettings cfg,ChestStack[] bags,ChestStack[] crystals,
        IEnumerable<RetrievalPreset> plans,Func<uint,uint> category,Func<uint,bool> material,
        IReadOnlySet<uint> protectedIds)
    {
        var routes=new List<StorageRoute>();
        void Add(string name,bool crystal,ChestStack[] stock){
            var preset=!crystal && name==Gathered?null:
                plans.SingleOrDefault(p=>string.Equals(p.Name.Trim(),name.Trim(),StringComparison.OrdinalIgnoreCase))
                ??throw new InvalidOperationException("Select the saved "+name+" plan under GBR storage.");
            var src=stock.Where(s=>s.Quantity>0 && s.Item!=0 && !protectedIds.Contains(s.Item) &&
                (crystal?CrystalDue(cfg,s):!CrystalStorage.IsItem(s.Item) && material(s.Item))).ToArray();
            var categories=preset?.SendCategories??[];
            var listed=preset==null?src.Select(s=>s.Item).Distinct().ToArray():
                PlanItemScope.Filter(preset.Items,preset.FilterPlanCategories??(categories.Length>0),categories,category)
                    .Select(e=>e.ItemId).ToArray();
            var quality=preset?.Quality??RetrievalQuality.Any;
            var selection=preset?.Entrust??new EntrustSelection([],[],[]);
            var amounts=selection.Amounts(listed,src,quality,category,[]);
            if(amounts.Count==0)throw new InvalidOperationException((crystal?"Crystal cap":"Bags full")+
                " · no eligible stock in "+(name==Gathered?"gathered materials":name)+". Review Keep and protected items.");
            var to=preset?.DestinationRetainer??0;
            routes.Add(new(StorageRouting.Bags,to==0?StorageAutoRouting.AllRetainers:to,[],amounts.Keys.ToArray(),
                Quality:quality,Amounts:amounts));
        }
        if(MaterialDue(cfg,bags.Count(s=>s.Item==0)))Add(cfg.Materials,false,bags);
        if(crystals.Any(s=>CrystalDue(cfg,s)))Add(cfg.Crystals,true,crystals);
        return routes.ToArray();
    }

    internal static bool RecoverFullStop(bool sawRunning,string status,int free,string previous,string current,long left)=>
        sawRunning && free==0 && string.Equals(status.Trim(),"Inventory is full",StringComparison.OrdinalIgnoreCase) &&
        previous.Length>0 && previous==current && left>0;

    internal static bool CountsSettled(IReadOnlyDictionary<uint,uint> before,IReadOnlyDictionary<uint,int> moved,
        Func<uint,uint> count)=>moved.Count>0 && moved.All(p=>p.Value>0 && before.TryGetValue(p.Key,out var n) &&
            count(p.Key)>=(long)n+p.Value);
}
