namespace EquinoxCompanion;

// Delivery drafts refer to saved plans by ID. The label is only a hint when
// a plan is missing. No local slot, category rule or link is sent to Journal.
public sealed record DeliveryPlanLink(string Id,string Label,string Scope="");
public sealed record DeliveryOrganizerChoice(DeliveryPlanLink[] Links,bool AllCopies=false);
public sealed record DeliveryKeep(uint ItemId,bool Hq,int Quantity);
public sealed record DeliveryOrganizerGuard(string Session,string Source,string Scope,DeliveryKeep[] Keep);

internal readonly record struct DeliveryPlanGoal(uint Id,long Normal,long High,long Any);

internal sealed record DeliveryOrganizerLoad(DeliveryItem[] Items,DeliveryItem[] Reserve)
{
    internal DeliveryKeep[] Keep {get;init;}=[];
    internal DeliveryPlanGoal[] Goals {get;init;}=[];
    internal bool Same(DeliveryOrganizerLoad other)=>
        Items.SequenceEqual(other.Items) && Reserve.SequenceEqual(other.Reserve) &&
        Keep.SequenceEqual(other.Keep) && Goals.SequenceEqual(other.Goals);

    // Allocate against the remaining pool at this particular stop. For a
    // top-up, subtract copies already owned before limiting by carrier stock.
    internal DeliveryItem[] AtStop(Func<TradeItemKey,int> available,Func<TradeItemKey,int> held)
    {
        List<DeliveryItem> result=[];
        foreach(var goal in Goals)
        {
            var nq=new TradeItemKey(goal.Id,false);
            var hq=new TradeItemKey(goal.Id,true);
            int haveN=held(nq),haveH=held(hq);
            int canN=available(nq),canH=available(hq);
            long n=Math.Min(canN,Math.Max(0,goal.Normal-haveN));
            long h=Math.Min(canH,Math.Max(0,goal.High-haveH));
            long gap=Math.Max(0,goal.Any-haveN-haveH-n-h);
            n+=Math.Min(canN-n,gap);
            h+=Math.Min(canH-h,Math.Max(0,goal.Any-haveN-haveH-n-h));
            // Retain already-satisfied targets for the normal stocked-stop
            // check and the second carrier's personal reservation.
            long normal=n>0?haveN+n:Math.Min(haveN,Math.Max(goal.Normal,goal.Any-haveH-h));
            long high=h>0?haveH+h:Math.Min(haveH,Math.Max(goal.High,goal.Any-normal));
            if(normal>0)result.Add(new(goal.Id,false,checked((int)normal)));
            if(high>0)result.Add(new(goal.Id,true,checked((int)high)));
        }
        if(result.Count>100 || result.Any(i=>i.Quantity>999999))
            throw new InvalidOperationException("This recipient needs a smaller delivery. Select up to 100 item and quality combinations.");
        return result.ToArray();
    }
}

internal static class DeliveryOrganizerPolicy
{
    internal static RetrievalPreset[] Resolve(DeliveryOrganizerChoice choice,IReadOnlyList<RetrievalPreset> local,
        LinkedPlanIndex shared,string scope)
    {
        if(choice.Links is not {Length:>0 and <=25})
            throw new InvalidOperationException("Select 1 to 25 Organizer plans.");
        var plans=new List<RetrievalPreset>();
        foreach(var link in choice.Links)
        {
            if(link==null || string.IsNullOrEmpty(link.Id))throw new InvalidOperationException("Reselect the Organizer plan.");
            if(link.Scope=="")
            {
                var matches=local.Where(p=>p.PlanId==link.Id).Take(2).ToArray();
                if(matches.Length!=1)
                    throw new InvalidOperationException(link.Label+" · local plan unavailable. Reselect or remove it.");
                plans.Add(matches[0]);
                continue;
            }
            if(string.IsNullOrEmpty(scope) || link.Scope!=scope || shared.Find(link.Id) is not {} row)
                throw new InvalidOperationException(link.Label+" · shared plan unavailable. Wait for sync or remove it.");
            if(row.Error.Length>0)throw new InvalidOperationException(row.Label+" · "+row.Error);
            if(row.Plan==null)throw new InvalidOperationException("Loading "+row.Label+"…");
            plans.Add(row.Plan);
        }
        return plans.ToArray();
    }

    private sealed class Target
    {
        internal long Any,Normal,High;
        internal int KeepNormal,KeepHigh;
        internal void Include(RetrievalQuality quality,long goal,int keep)
        {
            if(quality==RetrievalQuality.Any)Any=Math.Max(Any,goal);
            else if(quality==RetrievalQuality.NqOnly)Normal=Math.Max(Normal,goal);
            else if(quality==RetrievalQuality.HqOnly)High=Math.Max(High,goal);
            else throw new InvalidOperationException("Review the plan’s quality filter.");
            if(quality!=RetrievalQuality.HqOnly)KeepNormal=Math.Max(KeepNormal,keep);
            if(quality!=RetrievalQuality.NqOnly)KeepHigh=Math.Max(KeepHigh,keep);
        }
    }

    // Limit the work to copies the supplier could actually offer. In particular,
    // a whole furniture category can have thousands of entries in the catalogue.
    internal static DeliveryOrganizerLoad Build(RetrievalPreset[] plans,bool allCopies,
        IReadOnlyDictionary<TradeItemKey,int> stock,Func<uint,uint> category,
        Func<uint,bool> gear,Func<uint,int> garden)
    {
        if(plans.Length is <1 or >25)throw new InvalidOperationException("Select 1 to 25 Organizer plans.");
        var ids=stock.Where(p=>p.Key.Item>1 && p.Value>0).Select(p=>p.Key.Item).ToHashSet();
        Dictionary<uint,Target> targets=[];
        HashSet<uint> excluded=[];
        foreach(var plan in plans)
        {
            var categories=plan.SendCategories??[];
            if(plan.Items.Length==0 && categories.Length==0)
                throw new InvalidOperationException(plan.Name+" · empty Organizer plan. Select another plan.");
            if(plan.Entrust!=null)excluded.UnionWith(plan.Entrust.Protected);
            void Include(uint id,int quantity,int keep)
            {
                long goal=(long)quantity*plan.Multiplier;
                if(quantity<=0 || plan.Multiplier<=0 || goal>RetainerRetrieval.MaxQuantity || keep<0)
                    throw new InvalidOperationException(plan.Name+" · review the quantity or Keep amount.");
                if(!targets.TryGetValue(id,out var target))targets[id]=target=new();
                // Entrust rows have a placeholder count. Their actual rule is Keep.
                target.Include(plan.Quality,allCopies || plan.Entrust!=null?int.MaxValue:goal,keep);
            }
            if(plan.Items.Length>0)
            {
                var listed=PlanItemScope.Filter(plan.Items.Where(i=>ids.Contains(i.ItemId)),
                    plan.FilterPlanCategories??(categories.Length>0),categories,category);
                foreach(var item in listed)
                    Include(item.ItemId,item.Quantity,plan.Entrust?.Keep.GetValueOrDefault(item.ItemId)??0);
            }
            else
            {
                var allowed=categories.ToHashSet();
                foreach(uint id in ids)
                {
                    uint cat=category(id);
                    if(cat!=0 && allowed.Contains(cat))Include(id,plan.CategoryWithdrawQuantity,
                        plan.Entrust?.CategoryKeep.GetValueOrDefault(cat)??plan.CategoryKeepQuantity);
                }
            }
        }

        List<DeliveryItem> items=[],reserve=[];
        List<DeliveryKeep> floors=[];
        List<DeliveryPlanGoal> goals=[];
        foreach(var (id,target) in targets.OrderBy(p=>p.Key))
        {
            if(excluded.Contains(id) || gear(id))continue;
            int gardening=Math.Max(0,garden(id));
            int Available(bool hq,int keep)=>Math.Max(0,stock.GetValueOrDefault(new(id,hq))-Math.Max(gardening,keep));
            int nq=Available(false,target.KeepNormal),hq=Available(true,target.KeepHigh);
            // Satisfy specific qualities first. Any is one combined goal, so
            // a duplicate list never asks for the same copies a second time.
            long normal=Math.Min(nq,target.Normal),high=Math.Min(hq,target.High);
            long extra=Math.Min(nq-normal,Math.Max(0,target.Any-normal-high));
            normal+=extra;
            high+=Math.Min(hq-high,Math.Max(0,target.Any-normal-high));
            if(normal+high==0)continue;
            // "All" and Entrust refer to the usable snapshot, never an
            // unlimited top-up. Keep numeric goals intact even for a short load.
            goals.Add(new(id,target.Normal==int.MaxValue?nq:target.Normal,
                target.High==int.MaxValue?hq:target.High,
                target.Any==int.MaxValue?(long)nq+hq:target.Any));
            void Add(bool quality,long amount,int keep)
            {
                // Later recipients may need the other quality after this
                // preview's preferred quality runs out.
                if(keep>0 && stock.GetValueOrDefault(new(id,quality))>0)
                {
                    floors.Add(new(id,quality,keep));
                    if(keep>gardening)reserve.Add(new(id,quality,keep-gardening));
                }
                if(amount<=0)return;
                if(items.Count>=100 || amount>999999)
                    throw new InvalidOperationException("More than 100 item and quality combinations or 999,999 units per entry. Narrow the selection before delivery.");
                items.Add(new(id,quality,(int)amount));
            }
            Add(false,normal,target.KeepNormal);
            Add(true,high,target.KeepHigh);
        }
        return new(items.ToArray(),reserve.ToArray()){Keep=floors.ToArray(),Goals=goals.ToArray()};
    }

    internal static DeliveryItem[] Reserves(IEnumerable<DeliveryOrganizerLoad> loads)=>
        loads.SelectMany(l=>l.Reserve).GroupBy(i=>(i.ItemId,i.Hq))
            .Select(g=>g.MaxBy(i=>i.Quantity)!).OrderBy(i=>i.ItemId).ThenBy(i=>i.Hq).ToArray();

    internal static DeliveryItem[] LiveReserve(DeliveryKeep[] saved,DeliveryItem[]? existing,Func<uint,int> garden)
    {
        // Garden needs can change after a session is created. Preserve the
        // original Keep floor without charging the current garden amount twice.
        var rows=(existing??[]).ToDictionary(i=>new TradeItemKey(i.ItemId,i.Hq),i=>i.Quantity);
        foreach(var keep in saved)
        {
            var key=new TradeItemKey(keep.ItemId,keep.Hq);
            int extra=keep.Quantity-garden(key.Item);
            if(extra>rows.GetValueOrDefault(key))rows[key]=extra;
        }
        return rows.Select(p=>new DeliveryItem(p.Key.Item,p.Key.Hq,p.Value)).ToArray();
    }
}
