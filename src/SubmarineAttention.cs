namespace EquinoxCompanion;
public readonly record struct SubmarineOperatorRights(bool Voyages, bool Registration, bool VerifiedVoyages)
{
    // The rank permission is independent of whether this character can travel and operate the panel.
    public bool? RegistrationRight {get; init;}
    public string RegistrationLabel=>RegistrationRight switch {true=>"Register yes",false=>"Register no",null=>"Register unverified"};

    public static SubmarineOperatorRights Resolve(bool floater, bool? voyageAccess, bool? registrationAccess)
    {
        bool voyages = voyageAccess == true || (!floater && voyageAccess == null);
        return new(voyages, voyages && registrationAccess == true, voyageAccess == true) {RegistrationRight=registrationAccess};
    }
}
public sealed record FleetAttention(int Level,string Text,int OpenSlots=0,bool VoyageComplete=false)
{
    public FleetChestStockView Chest { get; init; }

    // Unlocks belong to the FC. Permission only determines who can act on them.
    public FleetAttention ForOperator(SubmarineOperatorRights rights)
    {
        if(OpenSlots>0)
            return this with {Text=Text+" · "+rights.RegistrationLabel+
                (rights.RegistrationRight==true && !rights.Registration?" · check operator access":"")};
        return rights.Voyages?this:new(0,"Submarine operator unavailable");
    }
}
public static class SubmarineAttention
{
    // 3 maintenance, 2 dispatch/registration, 1 sailing/complete, 0 unknown.
    public static FleetAttention Evaluate(long[] returns,bool?[] repairs,SubmarineSupplyView? supplies,int? slots,long now,int fuel=50,int kits=10,int space=20,FleetChestStockView chest=default)
    {
        var reasons=new List<string>();
        // A supply reading or FC membership does not establish a working fleet.
        // A recorded vessel is workshop evidence, including for non-owner members.
        if(returns.Length>0){
            if(repairs.Take(returns.Length).Any(x=>x==true))reasons.Add("Repair needed");
            if(supplies?.Ceruleum is {} c&&c+chest.UsableTanks<Math.Max(1,fuel))reasons.Add(c+chest.Tanks>=Math.Max(1,fuel)?"Tank withdrawal restricted":"Low ceruleum");
            if(supplies?.RepairKits is {} k&&k+chest.UsableKits<Math.Max(1,kits))reasons.Add(k+chest.Kits>=Math.Max(1,kits)?"Repair kit withdrawal restricted":"Low repair kits");
            if(supplies?.InventorySpace is {} i&&i<Math.Max(1,space))reasons.Add("Inventory space needed");
        }
        var available=slots is >=1 and <=4?Math.Max(0,slots.Value-returns.Length):0;
        if(reasons.Count>0)return new(3,string.Join(" · ",reasons)+(available>0?$" · {available} new submarine slot(s)":""),available);
        if(returns.Any(t=>t<=0))return new(2,"Needs dispatch"+(available>0?$" · {available} new submarine slot(s)":""),available);
        if(available>0)return new(2,$"{available} new submarine slot(s) available",available);
        if(returns.Any(t=>t>0&&t<=now))return new(1,"Voyage Complete",VoyageComplete:true);
        if(returns.Length>0)return new(1,"All recorded submarines voyaging");
        return new(0,"No recorded submarines · no maintenance reminders");
    }
    public static int Combine(IEnumerable<int> levels)=>levels.DefaultIfEmpty(0).Max();
}
