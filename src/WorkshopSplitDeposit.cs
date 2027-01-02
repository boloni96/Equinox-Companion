namespace EquinoxCompanion;

// Freeze the post-gather counts once. A later bag change must never enlarge
// a request, or make an unrelated withdrawal look like a confirmed deposit.
internal sealed record WorkshopSplitDeposit(WorkshopMaterialFloor[] Start,
    Dictionary<uint,int> Normal,Dictionary<uint,int> High)
{
    internal static WorkshopSplitDeposit Capture(WorkshopMaterialFloor[] before,ChestStack[] bags,
        IReadOnlyDictionary<uint,int> limits,IReadOnlySet<uint> excluded)
    {
        var floors=before.ToDictionary(f=>f.Item);
        var normal=new Dictionary<uint,int>();
        var high=new Dictionary<uint,int>();
        var start=new List<WorkshopMaterialFloor>();
        var slots=bags.Where(s=>s.Item!=0).ToLookup(s=>s.Item);
        foreach(var (id,limit) in limits)
        {
            if(limit<=0 || id==0 || excluded.Contains(id) || WorkshopFrames.IsFrame(id))continue;
            if(!floors.TryGetValue(id,out var floor) || floor.Nq<0 || floor.Hq<0)
                throw new InvalidOperationException("Missing pre-gather bag counts. Check materials before continuing.");
            var rows=slots[id];
            int nq=rows.Sum(s=>s.Hq?0:s.Quantity),hq=rows.Sum(s=>s.Hq?s.Quantity:0);
            // A separate, verified gathering-storage trip may already have
            // reduced one of these totals. Never claim any part of that loss.
            int send=Math.Clamp(nq-floor.Nq,0,limit);
            int sendHigh=Math.Clamp(hq-floor.Hq,0,limit-send);
            if(send==0 && sendHigh==0)continue;
            // The Organizer chooses live slots. Require every copy of each
            // requested quality to be transferable, not just the first stack.
            if(rows.Any(s=>(s.Hq?sendHigh:send)>0 && (!s.CanDeposit || s.Quantity<=0 ||
                (CrystalStorage.IsItem(id)?s.Container!=2001 || s.Slot!=(int)id-2 || s.Hq ||
                    s.Quantity>9999:s.Container>3))))
                throw new InvalidOperationException("Check protected or unavailable stacks before storing gathered materials.");
            if(send>0)normal.Add(id,send);
            if(sendHigh>0)high.Add(id,sendHigh);
            start.Add(new(id,nq,hq));
        }
        return new(start.ToArray(),normal,high);
    }

    internal Dictionary<uint,int> Request(int pass)=>pass==0?Normal:High;

    internal int Units=>checked(Normal.Values.Sum()+High.Values.Sum());

    // A smaller request must still reconcile every original bag count.
    // Copy receipts because Organizer clears them at the next quality pass.
    internal WorkshopSplitDeposit Limit(IReadOnlyDictionary<uint,int> normal,IReadOnlyDictionary<uint,int> high)
    {
        static Dictionary<uint,int> Restrict(Dictionary<uint,int> plan,IReadOnlyDictionary<uint,int> fit)
        {
            if(fit.Any(p=>p.Value<=0 || p.Value>plan.GetValueOrDefault(p.Key)) ||
                plan.Any(p=>CrystalStorage.IsItem(p.Key) && fit.GetValueOrDefault(p.Key)!=p.Value))
                throw new InvalidOperationException("Gathered material quantities changed. Check the current load.");
            return new(fit);
        }
        return new(Start,Restrict(Normal,normal),Restrict(High,high));
    }

    // An in-flight move is checked by the Organizer. At every settled point
    // compare both qualities against the original counts and actual receipts.
    internal bool Matches(ChestStack[] bags,int pass,IReadOnlyDictionary<uint,int>? receipts=null)
    {
        if(pass is <0 or >2 || receipts!=null && receipts.Any(x=>
            pass==2 || x.Value<=0 || x.Value>Request(pass).GetValueOrDefault(x.Key)))return false;
        foreach(var first in Start)
        {
            int sent=receipts?.GetValueOrDefault(first.Item)??0;
            int nq=first.Nq-(pass==0?sent:Normal.GetValueOrDefault(first.Item));
            int hq=first.Hq-(pass==0?0:pass==1?sent:High.GetValueOrDefault(first.Item));
            foreach(var row in bags)
            {
                if(row.Item!=first.Item)continue;
                if(row.Hq)hq-=row.Quantity;else nq-=row.Quantity;
            }
            if(nq!=0 || hq!=0)return false;
        }
        return true;
    }
}
