using K=EquinoxCompanion.SubmarineKits;
using Use=EquinoxCompanion.WorkshopPurpose;

namespace EquinoxCompanion;

// A completed group limits what may be requested. Only the actual stock
// checks can supply it, and this snapshot never marks a shipment delivered.
internal sealed class WorkshopDeliveryBoundary
{
    private readonly WorkshopQueueSave queue;
    private readonly RetrievalEntry[] items;
    private readonly WorkshopUpgradeBatch[] receipts;
    private readonly int completed;
    private readonly ulong owner;
    private readonly string name;
    private readonly Dictionary<string,Dictionary<uint,int>> cargo=[];
    private readonly HashSet<string> unfinished=[];
    private readonly Dictionary<uint,int> bridges=[];
    internal int Packs=>bridges.Values.Sum();
    internal int Companies=>cargo.Count;

    private WorkshopDeliveryBoundary(WorkshopQueueSave q)
    {
        queue=q;items=q.Items.ToArray();receipts=q.UpgradeBatches.ToArray();
        completed=q.Completed;owner=q.Character;name=q.Name;
    }

    internal static bool Split(WorkshopQueueSave q)=>q.Items.Any(e=>!string.IsNullOrEmpty(e.WorkshopGroup)) &&
        q.Completed!=q.Items.Sum(e=>(long)e.Quantity);

    internal static bool Settled(WorkshopQueueSave q)
    {
        if(q.Character==0 || q.Completed<=0 || q.FrameBases!=0 ||
            q.BatchCheckpoint!=null || !WorkshopQueueBook.CanSwitch(q))return false;
        int remaining=q.Completed;
        for(int i=0;i<q.Items.Length-1;i++){
            remaining-=q.Items[i].Quantity;
            if(remaining<=0)return remaining==0 && q.Items[i].WorkshopGroup!=q.Items[i+1].WorkshopGroup;
        }
        return false;
    }

    internal bool Matches(WorkshopQueueSave? q)=>q!=null && ReferenceEquals(q,queue) && q.Character==owner &&
        name==q.Name && q.Completed==completed && Settled(q) && items.SequenceEqual(q.Items) &&
        receipts.SequenceEqual(q.UpgradeBatches);

    internal static WorkshopDeliveryBoundary Read(WorkshopQueueSave q,Func<ushort,uint> item)
    {
        if(!Split(q) || !Settled(q) || q.Items.Any(e=>string.IsNullOrWhiteSpace(e.WorkshopGroup)))
            throw new InvalidOperationException("Finish and store the current group before delivering.");
        // Rebuild from the saved receipts. A label alone is not proof of an
        // FC assignment, and compressed rows still count as individual copies.
        int kits=Math.Max(1,WorkshopPartPlan.GroupLength(q.Items,0)/4);
        // A frame discovered missing during a live exchange adds work to
        // the count, never to the original shipping receipt.
        var entries=q.Items.SelectMany(e=>Enumerable.Repeat(e with{Quantity=1},e.Quantity)).ToArray();
        var actual=entries.Where(e=>!e.ExtraFrameOriginal).ToArray();
        int prepared=entries.Take(q.Completed).Count(e=>!e.ExtraFrameOriginal);
        var plan=WorkshopGroupedPlan.Build(new(){Items=actual,UpgradeBatches=q.UpgradeBatches},item,kits);
        foreach(var extra in entries.Where(e=>e.ExtraFrameOriginal)){
            if(extra.Purpose!=Use.FrameOriginal || !Enumerable.Range(1,20).Any(n=>item((ushort)n)==extra.ItemId &&
                actual.Any(p=>p.WorkshopGroup==extra.WorkshopGroup && p.Purpose==Use.Upgrade &&
                    p.ItemId==item((ushort)(n+20)))))
                throw new InvalidOperationException("Invalid extra frame original in this group.");
        }
        if(!actual.SequenceEqual(plan.Items) || !plan.Groups.Any(g=>g.End==prepared))
            throw new InvalidOperationException("Wait for a complete group with unchanged workshop receipts.");
        var result=new WorkshopDeliveryBoundary(q);
        foreach(var group in plan.Groups){
            if(group.End>prepared){
                if(group.Fc.Length>0)result.unfinished.Add(group.Fc);
                continue;
            }
            var copies=plan.Items[group.Start..group.End];
            if(group.Kits>0){
                foreach(var bridge in copies.Where(e=>e.ItemId==K.Shark || e.ItemId==K.Unkiu))
                    result.bridges[bridge.ItemId]=result.bridges.GetValueOrDefault(bridge.ItemId)+1;
            }else if(group.Fc.Length>0){
                var limits=copies.Where(e=>e.Purpose is Use.Upgrade or Use.WeeklySpare)
                    .GroupBy(e=>e.ItemId).ToDictionary(g=>g.Key,g=>g.Count());
                if(limits.Count>0)result.cargo.Add(group.Fc,limits);
            }
        }
        return result;
    }

    internal bool Allows(string fc)=>cargo.ContainsKey(fc);
    internal DeliveryItem[] Limit(string fc,DeliveryItem[] requested)=>
        cargo.TryGetValue(fc,out var limits)?Limit(requested,limits):[];

    private static DeliveryItem[] Limit(DeliveryItem[] requested,Dictionary<uint,int> limits)=>
        requested.Where(i=>!i.Hq).GroupBy(i=>i.ItemId)
            .Select(g=>new DeliveryItem(g.Key,false,Math.Min(g.Sum(i=>i.Quantity),limits.GetValueOrDefault(g.Key))))
            .Where(i=>i.Quantity>0).OrderBy(i=>i.ItemId).ToArray();

    // Older registration orders have no persisted recipient. Offer complete
    // packs against current eligible open slots, never a different bridge.
    internal HashSet<(string Fc,int Number)> Pick(IEnumerable<K.Slot> eligible)
    {
        var available=new Dictionary<uint,int>(bridges);
        var selected=new HashSet<(string Fc,int Number)>();
        foreach(var slot in eligible.OrderBy(s=>s.Fc,StringComparer.Ordinal).ThenBy(s=>s.Number)){
            uint bridge=slot.Upgrade?K.Unkiu:K.Shark;
            if(slot.Number is <1 or >4 || slot.Supplied || slot.Holder is not {Registration:true} ||
                unfinished.Contains(slot.Fc) || available.GetValueOrDefault(bridge)<=0 ||
                !selected.Add((slot.Fc,slot.Number)))continue;
            available[bridge]--;
        }
        return selected;
    }

    internal static DeliveryItem[] KitLimit(DeliveryItem[] requested,K.Slot[] slots)
    {
        var limits=new Dictionary<uint,int>{{K.Hull,slots.Length},{K.Stern,slots.Length},{K.Bow,slots.Length},
            {K.Shark,slots.Count(s=>!s.Upgrade)},{K.Unkiu,slots.Count(s=>s.Upgrade)},
            {K.Credit,slots.Sum(s=>s.Cost)}};
        return Limit(requested,limits);
    }
}
