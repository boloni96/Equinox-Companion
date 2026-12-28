namespace EquinoxCompanion;

// Only the last complete, settled scan of this character can vouch for a move.
// These item details are deliberately independent of the container and slot.
internal readonly record struct VentureGearMark(ulong Crafter,ushort Condition,byte Flags,
    ushort Spiritbond,uint Glamour,byte Dye1,byte Dye2,
    (ushort,ushort,ushort,ushort,ushort) Materia,(byte,byte,byte,byte,byte) Grades);

internal sealed class VentureGearWatch
{
    private readonly Dictionary<uint,(SupplyStamp Stamp,VentureGearMark Mark)> prior=[];
    private readonly Dictionary<uint,int> delta=[];
    private readonly HashSet<uint> interrupted=[];
    private ulong owner;
    private long seen;
    internal bool Watching(ulong character)=>character!=0 && character==owner && prior.Count!=0;

    // Count both sides of each raw change batch. Sorting can remove every
    // original slot at once. Only an unbalanced batch breaks continuity.
    internal void Change(uint item,int difference)
    {
        if(prior.ContainsKey(item))delta[item]=delta.GetValueOrDefault(item)+difference;
    }
    internal void FinishBatch()
    {
        foreach(var (item,net) in delta)
            if(net!=0)interrupted.Add(item);
        delta.Clear();
    }
    internal void Reset()
    {
        prior.Clear();delta.Clear();interrupted.Clear();owner=0;seen=0;
    }
    internal void Remember(ulong character,long now,SupplyStamp stamp,VentureGearMark? mark)
    {
        if(character==0)return;
        if(character!=owner || now<seen || now-seen>15)
        {
            Reset();
            owner=character;seen=now;
        }
        prior.Remove(stamp.Item);
        interrupted.Remove(stamp.Item);
        if(!stamp.Retired && mark is {} gear)prior[stamp.Item]=(stamp,gear);
    }
    internal bool Scan(ulong character,List<SupplyStamp> receipts,
        Dictionary<(int Bag,int Slot),uint> live,long now,Func<uint,int,int,VentureGearMark?> read)
    {
        if(character==0)return false;
        // The idle poll runs every five seconds. A long gap, relog or owner
        // change requires another observation before following a new position.
        if(character!=owner || now<seen || now-seen>15)Reset();
        owner=character;seen=now;
        bool CanMove(SupplyStamp stamp,int bag,int slot)=>
            !interrupted.Contains(stamp.Item) && prior.TryGetValue(stamp.Item,out var previous) &&
            previous.Stamp==stamp && read(stamp.Item,bag,slot)==previous.Mark;
        bool changed=VentureReceiptPolicy.Reconcile(receipts,live,now,CanMove);
        prior.Clear();interrupted.Clear();
        foreach(var stamp in receipts)
            if(!stamp.Retired)Remember(character,now,stamp,read(stamp.Item,stamp.Bag,stamp.Slot));
        return changed;
    }
}

internal static partial class VentureReceiptPolicy
{
    // Used only for conservative sale holds and already-checked rewards. Sale
    // approvals, price evidence and GC confirmations require the exact receipt.
    private sealed class RewardComparer : IEqualityComparer<SupplyStamp>
    {
        public bool Equals(SupplyStamp? x,SupplyStamp? y)=>ReferenceEquals(x,y) ||
            x!=null && y!=null && x.Item==y.Item && x.At==y.At && x.Quick==y.Quick && x.Retainer==y.Retainer;
        public int GetHashCode(SupplyStamp x)=>HashCode.Combine(x.Item,x.At,x.Quick,x.Retainer);
    }
    internal static readonly IEqualityComparer<SupplyStamp> SameReward=new RewardComparer();
    private static bool GearLocation(int bag,int slot)=>bag is >=0 and <=3 ? slot is >=0 and <35 :
        bag is (>=3200 and <=3203 or >=3205 and <=3209 or 3300 or 3500) && slot is >=0 and <100;

    private static SupplyStamp Moved(SupplyStamp stamp,int bag,int slot)=>
        stamp with{Bag=bag,Slot=slot,Moves=stamp.Moves+1,Retired=false,Ended=""};

    // Index the entire inventory before changing any receipt. Cycles, swaps and
    // sorts work even when every old slot is occupied by a different reward.
    internal static bool Reconcile(List<SupplyStamp> receipts,Dictionary<(int Bag,int Slot),uint> live,long now,
        Func<SupplyStamp,int,int,bool>? canMove=null)
    {
        bool changed=receipts.RemoveAll(s=>s.Retired && s.At<now-RecoverySeconds)>0;
        if(!receipts.Any(s=>!s.Retired))return changed;
        var unique=new Dictionary<uint,(int Bag,int Slot)>();
        var duplicates=new HashSet<uint>();
        foreach(var (location,id) in live)
            if(id!=0 && !unique.TryAdd(id,location))duplicates.Add(id);
        var tracked=new HashSet<uint>();
        foreach(var r in receipts)
            if(!r.Retired && !tracked.Add(r.Item))duplicates.Add(r.Item);
        for(int i=0;i<receipts.Count;i++)
        {
            var r=receipts[i];
            if(r.Retired)continue;
            string reason;
            if(r.Item==0 || r.At<=0 || r.At>now || !GearLocation(r.Bag,r.Slot) ||
                !live.ContainsKey((r.Bag,r.Slot)))reason="Invalid receipt";
            else if(duplicates.Contains(r.Item))reason="Duplicate";
            else if(!unique.TryGetValue(r.Item,out var pos) || !GearLocation(pos.Bag,pos.Slot))reason="Removed";
            else if(pos==(r.Bag,r.Slot))continue;
            else if(canMove?.Invoke(r,pos.Bag,pos.Slot)==true)
            {
                receipts[i]=Moved(r,pos.Bag,pos.Slot);
                changed=true;
                continue;
            }
            else reason="Move unconfirmed";
            receipts[i]=r with{Retired=true,Ended=reason};
            changed=true;
        }
        return changed;
    }

    // Older versions used one retirement flag for all outcomes. Offer review
    // only for a single recent return with independent retainer history, and
    // only if a unique, eligible piece is now in a different location.
    internal static SupplyStamp[] RelinkCandidates(IReadOnlyList<SupplyStamp> receipts,
        IReadOnlyList<SupplyPiece> preview,string name,IEnumerable<VentureLog> history,long now)
    {
        if(string.IsNullOrWhiteSpace(name) || preview.Count==0)return [];
        var possible=receipts.Where(r=>r.Retired && r.Ended is "" or "Move unconfirmed" &&
            r.Item!=0 && r.At>0 && r.At<=now && r.At>=now-RecoverySeconds && GearLocation(r.Bag,r.Slot)).ToArray();
        if(possible.Length==0)return [];
        var events=history.Where(x=>x.Character==name && x.Item!=0 && x.Quantity==1 &&
            x.At>=now-RecoverySeconds-1 && x.At<=now).ToLookup(x=>x.Item);
        var pieces=preview.ToLookup(p=>p.Id);
        var ids=receipts.ToLookup(s=>s.Item);
        return possible.Where(r=>{
            if(ids[r.Item].Count()!=1 || pieces[r.Item].Count()!=1)return false;
            var p=pieces[r.Item].First();
            if(!p.Relinkable || p.Receipt!=null || p.OtherHq || !GearLocation(p.Bag,p.Slot) ||
                (p.Bag,p.Slot)==(r.Bag,r.Slot))return false;
            var log=events[r.Item].Where(x=>x.At>=r.At-1 && x.At<=r.At+1).ToArray();
            if(log.Length!=1 || events[r.Item].Any(x=>x.At>r.At+1))return false;
            var retainer=RewardRetainer(r,name,log);
            return retainer.Length>0 && log[0].Message.StartsWith(retainer+" · 1 × ",StringComparison.Ordinal);
        }).ToArray();
    }

    internal static bool TryRelink(List<SupplyStamp> receipts,SupplyStamp original,SupplyPiece reviewed,
        IReadOnlyList<SupplyPiece> live,string name,IEnumerable<VentureLog> history,long now)
    {
        if(!reviewed.Relinkable || reviewed.Receipt!=null || reviewed.OtherHq || reviewed.Id!=original.Item ||
            !RelinkCandidates(receipts,live,name,history,now).Contains(original))return false;
        var current=live.Single(p=>p.Id==original.Item);
        if(!current.SameDrop(reviewed) || current.RelinkCrafter!=reviewed.RelinkCrafter)return false;
        int index=receipts.IndexOf(original);
        if(index<0)return false;
        receipts[index]=Moved(original,current.Bag,current.Slot);
        return true;
    }
}
