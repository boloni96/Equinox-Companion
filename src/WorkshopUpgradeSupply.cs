using W=EquinoxCompanion.WeeklySparePlan;
using X=EquinoxCompanion.SubmarineExchange;
namespace EquinoxCompanion;

// All quantities are local to one FC. A recorded copy can prevent a
// duplicate project but cannot authorize a pickup, trade or workshop move.
internal static class WorkshopUpgradeSupply
{
    internal sealed record Result(ushort[] Needed,ushort[] FromBags,ushort[] FromChest,ushort[] Missing)
    {
        internal bool Covered=>Missing.Length==0;
    }

    internal static Result Evaluate(WorkshopFitSelection[] fits,bool mixed,int[] bags,int[] chest)
    {
        if(fits.Length==0 || fits.Any(f=>f.Fc!=fits[0].Fc || !X.Valid(f.Fitted) || !X.Valid(f.Target)) ||
            fits.Select(f=>f.Slot).Distinct().Count()!=fits.Length || mixed && fits.Length!=4)
            throw new InvalidOperationException("Check the selected FC and submarine slots.");
        var needed=W.DeliveryChanges(fits,mixed);
        var inventory=bags.ToArray();
        var tabs=chest.ToArray();
        var carried=new List<ushort>();
        var stored=new List<ushort>();
        var missing=new List<ushort>();
        foreach(ushort id in needed){
            if(inventory[id]>0){inventory[id]--;carried.Add(id);}
            else if(tabs[id]>0){tabs[id]--;stored.Add(id);}
            else missing.Add(id);
        }
        return new(needed,carried.ToArray(),stored.ToArray(),missing.ToArray());
    }

    // Fixed builds are individual orders. Allocate complete sets first and
    // leave fractional stock for the actual selection at review time.
    internal static Dictionary<int,Result> Supplied(WorkshopFitSelection[] fits,int[] bags,int[] chest)
    {
        var inventory=bags.ToArray();
        var tabs=chest.ToArray();
        var supplied=new Dictionary<int,Result>();
        foreach(var f in fits.OrderBy(f=>SubmarineProgression.Upgrades(f.Fitted,f.Target).Count())){
            var result=Evaluate([f],false,inventory,tabs);
            if(!result.Covered)continue;
            supplied.Add(f.Slot,result);
            foreach(var id in result.FromBags)inventory[id]--;
            foreach(var id in result.FromChest)tabs[id]--;
        }
        return supplied;
    }

    // A lock represents a real allocation, including the copies in the
    // crafter's general stock. Member bags are consumed before crafter bags.
    internal static (int[] Bags,int[] Chest,int[] Members,int[] Reserved) Remaining(
        int[] bags,int[] chest,int[] members,IEnumerable<Result> locked)
    {
        var free=bags.ToArray();
        var tabs=chest.ToArray();
        var remote=members.ToArray();
        var held=new int[41];
        foreach(var claim in locked){
            foreach(var id in claim.FromBags){
                if(--free[id]<0)throw new InvalidOperationException("Refresh the FC bag counts.");
                if(remote[id]>0)remote[id]--;
                else held[id]++;
            }
            foreach(var id in claim.FromChest){
                if(--tabs[id]<0)throw new InvalidOperationException("Refresh the FC chest counts.");
                held[id]++;
            }
        }
        return (free,tabs,remote,held);
    }

    // Pick one snapshot of a tab. A pending operation invalidates its old
    // quantities. A newer empty tab must also supersede an older full tab.
    internal static uint[] Tab(FleetChestPage? local,DateTimeOffset at,StorageStack[]? stacks,
        DateTimeOffset now,IReadOnlyDictionary<uint,ushort> ids)
    {
        if(local?.PartsPending is {} pending && pending>=at)return [];
        if(local!=null && local.At>=at && (local.Parts!=null || local.At>at))
            return W.Fresh(local.At,now) && local.Parts is {Length:<=200} known &&
                known.All(ids.ContainsKey)?known:[];
        return W.Fresh(at,now) && stacks!=null?SubmarinePartVisits.Parts(stacks,ids)??[]:[];
    }
}
