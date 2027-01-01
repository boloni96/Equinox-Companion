namespace EquinoxCompanion;

internal static class MaterialChestPolicy
{
    // The shared owner has already deducted their chest. A helper's chest
    // cannot supply that queue and must never trigger a separate journey.
    internal static bool NeedsLocalStorage(ulong buyer,ulong sharedOwner,bool pendingLocal,
        bool workshopEnabled,bool personalTargets,bool workshopOnly)
    {
        if(buyer==0 || sharedOwner!=0 && sharedOwner!=buyer)return false;
        return sharedOwner==buyer || pendingLocal ? workshopEnabled : !workshopOnly && personalTargets;
    }

    internal static bool Valid(DateTimeOffset at,StorageStack[]? stacks,DateTimeOffset now)=>
        WeeklySparePlan.Fresh(at,now) && stacks!=null &&
        stacks.All(s=>s.ItemId!=0 && s.Quantity>0);

    // Reuse the purchase check's exact rank, age, quantity and page rules.
    // A verified empty page is evidence, an absent page is not.
    internal static uint[] Missing(int tabs,DateTimeOffset now,
        Func<uint,(DateTimeOffset At,StorageStack[]? Stacks)> read)
    {
        var missing=new List<uint>();
        for(uint page=20000;page<20000+(tabs is >=1 and <=5?tabs:5);page++)
        {
            var result=read(page);
            if(!Valid(result.At,result.Stacks,now))missing.Add(page);
        }
        return missing.ToArray();
    }
}
