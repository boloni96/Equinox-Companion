namespace EquinoxCompanion;

internal static partial class VentureReceiptPolicy
{
    internal static bool AwaitingReward(Dictionary<(int Bag,int Slot),uint> before,
        Dictionary<(int Bag,int Slot),uint>? after,uint item,int amount)=>
        after==null || after.Values.Count(x=>x==item)-before.Values.Count(x=>x==item)<amount;

    // The result panel tells us the item and how many were awarded. Only the
    // delta into previously empty slots can create receipts, never the name.
    internal static bool RecordDrops(List<SupplyStamp> receipts,Dictionary<(int Bag,int Slot),uint> before,
        Dictionary<(int Bag,int Slot),uint> after,uint item,int amount,long now,bool quick,string retainer,
        Func<uint,int,int,VentureGearMark?> read)
    {
        if(item==0 || now<=0 || amount<1 || before.Count!=after.Count ||
            before.Keys.Any(k=>!after.ContainsKey(k)))return false;
        var prior=receipts.Where(r=>!r.Retired && r.Item==item).ToArray();
        if(!DistinctReceipts(prior) || prior.Length!=before.Values.Count(id=>id==item) ||
            prior.Any(r=>r.At<=0 || r.At>now || before.GetValueOrDefault((r.Bag,r.Slot))!=item ||
                after.GetValueOrDefault((r.Bag,r.Slot))!=item || read(item,r.Bag,r.Slot)==null))return false;
        (int Bag,int Slot)[] added;
        if(prior.Length==0 && amount==1)
        {
            if(!NewReward(before,after,item,out var location))return false;
            added=[location];
        }
        else added=after.Where(kv=>kv.Value==item && before[kv.Key]!=item).Select(kv=>kv.Key).ToArray();
        if(added.Length!=amount || added.Any(p=>before[p]!=0 || !GearLocation(p.Bag,p.Slot) ||
            read(item,p.Bag,p.Slot)==null))return false;
        receipts.RemoveAll(r=>r.Item==item && r.Retired);
        foreach(var p in added)
            receipts.Add(new(item,p.Bag,p.Slot,now,quick,retainer){Drop=Guid.NewGuid()});
        return true;
    }

    private static bool DistinctReceipts(SupplyStamp[] stamps)=>stamps.Length<2 ||
        (stamps.DistinctBy(s=>(s.Bag,s.Slot)).Count()==stamps.Length &&
         stamps.Distinct(SameReward).Count()==stamps.Length &&
         stamps.Where(s=>s.Drop!=Guid.Empty).Select(s=>s.Drop).Distinct().Count()==stamps.Count(s=>s.Drop!=Guid.Empty));

    internal sealed record VerifiedGroup(SupplyStamp Reserved,(int Bag,int Slot)[] Locations);

    internal static Dictionary<uint,VerifiedGroup> VerifiedGroups(List<SupplyStamp>? stamps,
        Dictionary<(int Bag,int Slot),uint> live,Dictionary<uint,int> counts,long now)
    {
        var result=new Dictionary<uint,VerifiedGroup>();
        if(stamps==null)return result;
        foreach(var group in stamps.Where(s=>!s.Retired && counts.GetValueOrDefault(s.Item)>1).GroupBy(s=>s.Item))
        {
            var all=group.ToArray();
            if(counts[group.Key]!=all.Length || !DistinctReceipts(all) ||
                all.Any(s=>s.At<=0 || s.At>now || !GearLocation(s.Bag,s.Slot) ||
                           live.GetValueOrDefault((s.Bag,s.Slot))!=s.Item))continue;
            var keep=all.OrderBy(s=>s.At).ThenBy(s=>s.Retainer,StringComparer.Ordinal).ThenBy(s=>s.Drop).First();
            result[group.Key]=new(keep,all.Select(s=>(s.Bag,s.Slot)).OrderBy(p=>p.Bag).ThenBy(p=>p.Slot).ToArray());
        }
        return result;
    }
}
