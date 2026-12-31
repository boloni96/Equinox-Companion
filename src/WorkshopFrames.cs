namespace EquinoxCompanion;

// Normal project, one-for-one supplier token, modified project. All identifiers
// here are Item rows, not submarine component rows or the shop's display index.
internal sealed record FrameRecipe(uint Normal,uint Frame,uint Modified);
internal sealed record FrameDemand(FrameRecipe Recipe,int Quantity);
internal sealed record FrameStock(ulong Holder,uint Item,int Quantity,bool Bound=false);
internal sealed record FramePull(ulong Holder,uint Item,int Quantity,bool Bound);
internal sealed record FrameCost(FrameRecipe Recipe,int Quantity,bool Bound,int KeepBound=0,int KeepPlain=0);
internal sealed record FrameReserve(HashSet<uint> Local,Dictionary<uint,int> Outbound)
{
    internal Dictionary<uint,int> Home {get;init;}=[];
    internal int HomeCount(uint item)=>Math.Max(Local.Contains(item)?1:0,Home.GetValueOrDefault(item));
}
internal sealed record FrameAllocation(FramePull[] Pulls,FrameCost[] Trades,FrameCost[] Missing,
    Dictionary<uint,int> Park,bool AnotherPass);

internal static class WorkshopFrames
{
    internal const ulong Bags=0,Chest=1;
    internal const uint FirstFrame = 26508, LastFrame = 26527;
    internal static bool IsFrame(uint itemId) => itemId is >= FirstFrame and <= LastFrame;

    internal static bool Valid(FrameRecipe r)=>r.Normal>0 && r.Modified>0 && IsFrame(r.Frame) &&
        r.Normal!=r.Modified && r.Normal!=r.Frame && r.Modified!=r.Frame;
    internal static bool Price(FrameRecipe recipe,uint output,int quantity,uint cost,int price,int currencies)=>
        Valid(recipe) && output==recipe.Frame && quantity==1 && cost==recipe.Normal && price==1 && currencies==1;

    // One loose bound copy per exact normal part, across all surveyed holders.
    // Leave it in the company chest first so another operator can borrow it.
    internal static FrameStock[] Spendable(FrameStock[] surveyed,FrameReserve? reserve=null)
    {
        var stock=surveyed.ToArray();
        foreach(var g in Enumerable.Range(0,stock.Length).Where(i=>stock[i].Bound && stock[i].Quantity>0)
            .GroupBy(i=>stock[i].Item)){
            int i=g.OrderBy(n=>stock[n].Holder==Chest?0:
                (stock[n].Holder==Bags)==(reserve?.HomeCount(g.Key)>0)?1:2).First();
            stock[i]=stock[i] with{Quantity=stock[i].Quantity-1};
        }
        if(reserve==null)return stock;
        // A loose local bound copy can do both jobs. A bound retainer copy
        // cannot be borrowed at dispatch. Remote deliveries require tradables.
        foreach(uint item in reserve.Local.Union(reserve.Home.Keys).Union(reserve.Outbound.Keys)){
            var copies=Enumerable.Range(0,stock.Length).Where(i=>stock[i].Item==item && surveyed[i].Quantity>0).ToArray();
            int home=reserve.HomeCount(item);
            // Protect usable local copies before any stored fallback. The
            // single bound copy already set aside above counts exactly once.
            foreach(var i in copies.OrderBy(i=>stock[i].Holder>Chest).ThenByDescending(i=>stock[i].Bound)
                .ThenByDescending(i=>stock[i].Holder==Chest).ThenBy(i=>stock[i].Quantity-surveyed[i].Quantity)){
                if(home<=0 || stock[i].Holder>Chest && reserve.Home.GetValueOrDefault(item)==0)break;
                int keep=Math.Min(home,surveyed[i].Quantity);
                stock[i]=stock[i] with{Quantity=Math.Min(stock[i].Quantity,surveyed[i].Quantity-keep)};
                home-=keep;
            }
            int left=reserve.Outbound.GetValueOrDefault(item);
            foreach(var i in copies.Where(i=>!stock[i].Bound).OrderBy(i=>stock[i].Holder==Bags?0:stock[i].Holder==Chest?2:1)){
                if(left<=0)break;
                int count=Math.Min(left,stock[i].Quantity);
                stock[i]=stock[i] with{Quantity=stock[i].Quantity-count};
                left-=count;
            }
        }
        return stock;
    }

    // Never rely on the order in which a shop consumes identical item IDs.
    // Offer only one binding class per item per visit. Surplus saleable copies
    // stay on the owner's retainer until the bound exchanges are confirmed.
    internal static FrameAllocation Allocate(FrameDemand[] demand,FrameStock[] stock,bool convertOnly,bool boundOnly,FrameReserve? reserve=null)
    {
        if(demand.Length==0 || demand.Any(d=>!Valid(d.Recipe)||d.Quantity is <=0 or >999) ||
            demand.SelectMany(d=>new[]{d.Recipe.Frame,d.Recipe.Normal,d.Recipe.Modified}).Distinct().Count()!=3*demand.Length ||
            stock.Any(s=>s.Quantity<0))throw new ArgumentException("Check frame recipes and quantities.");
        var surveyed=stock;
        stock=Spendable(surveyed,reserve);
        var pulls=new List<FramePull>();var trades=new List<FrameCost>();var missing=new List<FrameCost>();
        var park=new Dictionary<uint,int>();bool again=false;
        int Take(uint item,int wanted,bool bound){
            int left=wanted;
            // Prefer bags, then personal retainers, then shared stock within
            // the same binding class. Bound shared parts still precede new ones.
            foreach(var s in stock.Where(s=>s.Item==item && s.Bound==bound).OrderBy(s=>s.Holder==Chest?ulong.MaxValue:s.Holder)){
                if(left==0)break;
                int take=Math.Min(left,s.Quantity);
                if(take>0 && s.Holder!=Bags)pulls.Add(new(s.Holder,item,take,bound));
                left-=take;
            }
            return wanted-left;
        }
        foreach(var d in demand){
            var r=d.Recipe;
            int needed=d.Quantity;
            if(!convertOnly)needed-=Take(r.Frame,needed,false);
            if(needed==0)continue;
            int LooseBound(FrameStock[] source)=>source.Where(s=>s.Holder==Bags && s.Bound && s.Item==r.Normal).Sum(s=>s.Quantity);
            int keep=LooseBound(surveyed)-LooseBound(stock);
            int LoosePlain(FrameStock[] source)=>source.Where(s=>s.Holder==Bags && !s.Bound && s.Item==r.Normal).Sum(s=>s.Quantity);
            int keepPlain=LoosePlain(surveyed)-LoosePlain(stock);
            int bound=Take(r.Normal,needed,true);
            var plain=stock.Where(s=>s.Item==r.Normal && !s.Bound).Sum(s=>s.Quantity);
            if(bound>0){
                trades.Add(new(r,bound,true,keep));
                int loose=LoosePlain(surveyed);
                if(loose>0)park[r.Normal]=loose;
                needed-=bound;
                if(!boundOnly && needed>0 && plain>0){
                    again=true;
                    needed=Math.Max(0,needed-plain);
                }
            }else if(!boundOnly){
                int count=Take(r.Normal,needed,false);
                if(count>0){
                    trades.Add(new(r,count,false,KeepPlain:keepPlain));
                    // A protected bound part must never share a shop selection
                    // with a saleable copy. Park it and retrieve it after the trip.
                    if(keep>0)park[r.Normal]=keep;
                }
                needed-=count;
            }
            if(needed>0)missing.Add(new(r,needed,boundOnly));
        }
        return new(pulls.ToArray(),trades.ToArray(),missing.ToArray(),park,again);
    }

    internal static bool Isolated(FrameCost offer,int normal,int bound)=>
        offer.Quantity>0 && normal>=offer.Quantity+offer.KeepBound+offer.KeepPlain && (offer.Bound?bound==normal:bound==0);
    internal static bool BoundInBags(FrameDemand[] demand,IReadOnlyDictionary<uint,int> received,
        Func<uint,(int Total,int Bound)> held)=>demand.Length>0 && demand.All(d=>{
            int need=d.Quantity-received.GetValueOrDefault(d.Recipe.Modified);
            if(need<=0)return true;
            var counts=held(d.Recipe.Normal);
            return Isolated(new(d.Recipe,need,true,1),counts.Total,counts.Bound);
        });
    internal static bool Confirmed(FrameCost offer,int before,int bound,int frames,int after,int afterBound,int afterFrames)=>
        Isolated(offer,before,bound) && after==before-1 && afterBound==bound-(offer.Bound?1:0) && afterFrames==frames+1;

    internal static FrameDemand[] Batch(WorkshopQueueSave q,IReadOnlyDictionary<uint,FrameRecipe> recipes,int limit)
    {
        var totals=new Dictionary<uint,int>();
        int count=Math.Min(limit,WorkshopPartPlan.GroupLength(q));
        foreach(var e in q.Items.SelectMany(e=>Enumerable.Repeat(e,e.Quantity)).Skip(q.Completed).Take(count)){
            if(!recipes.ContainsKey(e.ItemId))break;
            totals[e.ItemId]=totals.GetValueOrDefault(e.ItemId)+1;
        }
        return totals.Select(x=>new FrameDemand(recipes[x.Key],x.Value)).ToArray();
    }

    // Insert prerequisite projects ahead of their consumers. If a matching
    // normal is already queued, advance it instead of appending a second one.
    internal static void InsertBases(WorkshopQueueSave q,RetrievalEntry[] bases)
    {
        if(q.PendingCollection!=0 || q.ReadyToCollect!=0 || q.PendingDeposit!=0 || bases.Length==0 ||
            bases.Any(e=>e.Quantity<=0 || e.ItemId==0) || bases.Sum(e=>(long)e.Quantity)>999)
            throw new InvalidOperationException("Finish the current project and check frame quantities before inserting bases.");
        var assignments=WorkshopPartPlan.Assignments(q);
        var pending=q.Items.SelectMany(e=>Enumerable.Repeat(e,e.Quantity))
            .Select((e,i)=>e with{Quantity=1,Purpose=assignments[i].Purpose}).Skip(q.Completed).ToList();
        var originals=new List<RetrievalEntry>();
        int available=WorkshopPartPlan.GroupLength(q);
        bool grouped=q.Items.Any(e=>!string.IsNullOrEmpty(e.WorkshopGroup));
        if(grouped&&available==0)throw new InvalidOperationException("The current group has no projects left.");
        string group=pending.FirstOrDefault()?.WorkshopGroup??"";
        foreach(var e in bases){
            if(grouped&&!string.IsNullOrEmpty(e.WorkshopGroup)&&e.WorkshopGroup!=group)
                throw new InvalidOperationException("The frame original belongs to another workshop group.");
            for(int i=0;i<e.Quantity;i++){
                int at=pending.FindIndex(0,available,p=>p.ItemId==e.ItemId &&
                    p.Purpose is WorkshopPurpose.General or WorkshopPurpose.FrameOriginal);
                var source=at>=0&&grouped?pending[at]:e;
                if(at>=0){pending.RemoveAt(at);available--;}
                if(!grouped&&at<0)break;
                if(!grouped)continue;
                var moved=source with{Quantity=1,Purpose=WorkshopPurpose.FrameOriginal,WorkshopGroup=group,
                    ExtraFrameOriginal=at<0 || source.ExtraFrameOriginal};
                if(originals.Count>0&&(originals[^1] with{Quantity=1})==moved)
                    originals[^1]=originals[^1] with{Quantity=originals[^1].Quantity+1};
                else originals.Add(moved);
            }
            if(!grouped)originals.Add(e with{Purpose=WorkshopPurpose.FrameOriginal});
        }
        var completed=new List<RetrievalEntry>();int left=q.Completed;
        foreach(var e in q.Items){
            if(left==0)break;
            completed.Add(e with{Quantity=Math.Min(left,e.Quantity)});
            left-=completed[^1].Quantity;
        }
        var items=completed.Concat(originals).Concat(pending).ToArray();
        if(left!=0 || items.Sum(e=>e.Quantity)>999)throw new InvalidOperationException("There is no queue room for the required normal parts.");
        q.Items=items;
        q.FrameBases=bases.Sum(e=>e.Quantity);
    }
}
