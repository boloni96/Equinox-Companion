using A=EquinoxCompanion.SubmarineJobOptimizer;
using K=EquinoxCompanion.SubmarineKits;
using P=EquinoxCompanion.SubmarineProgression;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

// Plan one reusable pool per company. Both pairs and both weeks draw from
// that pool, since a completed exchange leaves its temporary component loose.
internal static class WeeklySparePlan
{
    // The company's rank unlocks tabs. The operator's role independently
    // controls which of those tabs can be used for restocking.
    internal static int ChestTabs(int rank)=>rank switch{
        >=1 and <=2=>1,>=3 and <=9=>3,>=10 and <=14=>4,>=15 and <=30=>5,_=>0
    };

    internal readonly record struct ChestScope(int Rank,int? Rights)
    {
        internal int Unlocked=>ChestTabs(Rank);
        // Unknown permissions allow a preview only. The rank cap must never
        // count as evidence of permission, even when every tab was recorded.
        internal int? Mask=>Unlocked==0?Rights:(Rights??31)&((1<<Unlocked)-1);
        internal bool Verified(int count,int expected,int oldTabs,DateTimeOffset? rightsAt,DateTimeOffset now)=>
            Rights.HasValue && expected>0 && count==expected && oldTabs==0 && Fresh(rightsAt,now);
        internal string Coverage(int count,int expected)
        {
            if(expected==0)return "No withdrawal access";
            if(Unlocked==0)return $"FC tabs recorded · {count} · FC rank unknown";
            if(!Rights.HasValue)return $"FC tabs recorded · {count} · FC rank {Rank}";
            return expected==Unlocked?$"FC tabs {count}/{expected} · FC rank {Rank}":
                $"FC withdrawal tabs {count}/{expected} · {Unlocked} unlocked at FC rank {Rank}";
        }
    }

    // Stored evidence is shared by the forecast and workshop preview. Keep
    // the live overlay, access checks, freshness and stock reservations outside
    // this cache. A history rebuild advances GatherStorageRevision even if the
    // replacement lists have exactly the same length.
    internal sealed class RecordedPages
    {
        private WeakReference<SharedItemLocation[]>? shared;
        private DiscoveryReadIndex? index;
        private long revision;
        private int members,companies;
        private Pages? saved;

        internal Pages Read(SharedItemLocation[]? locations,DiscoveryReadIndex reads)
        {
            var actors=reads.Kind("character.updated");
            var profiles=reads.Kind("company.observed");
            bool same=locations==null?shared==null:shared!=null &&
                shared.TryGetTarget(out var source) && ReferenceEquals(source,locations);
            if(saved!=null && same && ReferenceEquals(index,reads) &&
                revision==reads.GatherStorageRevision && members==actors.Count && companies==profiles.Count)
                return new(saved);

            var pages=new Pages();
            foreach(var p in locations??[])pages.Observe(p.Key,p.At,p.Items,p.Stacks);
            foreach(var e in actors)
                if(e.Character is {FcMember:not false,FreeCompany:{} company} && company.WorldId==e.Actor.HomeWorldId)
                    pages.ObserveCompany(company,e.At);
            foreach(var e in profiles)pages.ObserveCompany(e.Company,e.At);
            foreach(var e in reads.AllStorage())
                if(e.Storage is {} p)pages.Observe(p.Key,e.At,p.Items,p.Stacks);
            shared=locations==null?null:new(locations);
            index=reads;
            revision=reads.GatherStorageRevision;
            members=actors.Count;
            companies=profiles.Count;
            saved=pages;
            return new(pages);
        }
    }

    internal sealed class Pages
    {
        private readonly Dictionary<string,(DateTimeOffset At,StorageStack[]? Stacks)> latest=[];
        private readonly Dictionary<string,(DateTimeOffset At,string World,int Rank)> profiles=[];
        internal Pages() {}
        // Published observations are immutable. A live overlay owns its maps
        // so a newer tab on another character cannot leak back into the cache.
        internal Pages(Pages source)
        {
            latest=new(source.latest);
            profiles=new(source.profiles);
        }

        internal void ObserveCompany(FreeCompanyDetails? company,DateTimeOffset at)
        {
            // Member counts can still be loading when the FC rank is known.
            if(SyncValidation.CompleteCompany(company) is not {} fc ||
                fc.Profile is not {Rank:>=1 and <=30,Source:"company-profile" or "member-list"} p ||
                string.IsNullOrWhiteSpace(p.HomeWorld) ||
                profiles.TryGetValue(fc.Id,out var last) && last.At>at)return;
            profiles[fc.Id]=(at,p.HomeWorld,(int)p.Rank);
        }

        internal ChestScope Scope(string fc,string world,int? rights,DateTimeOffset now,
            IReadOnlyDictionary<string,FleetChestPage>? local=null)
        {
            if(!profiles.TryGetValue(fc,out var p) || !Fresh(p.At,now) ||
                !string.Equals(p.World,world,StringComparison.OrdinalIgnoreCase))return new(0,rights);
            // A later page can reveal a rank-up before the next profile capture.
            for(int i=ChestTabs(p.Rank);i<5;i++){
                var key=$"fc:{fc}:{20000+i}";
                if(latest.TryGetValue(key,out var page) && page.At>=p.At && page.Stacks!=null ||
                   local?.GetValueOrDefault(key) is {} recorded && (recorded.At>=p.At || recorded.PartsPending>=p.At))
                    return new(0,rights);
            }
            return new(p.Rank,rights);
        }

        internal (DateTimeOffset At,StorageStack[]? Stacks) Latest(string key)=>latest.GetValueOrDefault(key);
        internal void Observe(string key,DateTimeOffset at,uint[] items,StorageStack[]? stacks)
        {
            if(!key.StartsWith("fc:",StringComparison.Ordinal) || at==default ||
                latest.TryGetValue(key,out var prior) && prior.At>at)return;
            if(stacks==null && items.Length==0)stacks=[];
            if(stacks!=null && !DeliveryBagIndex.CompleteStacks(items,stacks))stacks=null;
            latest[key]=(at,stacks);
        }

        internal Dictionary<int,Dictionary<uint,int>> RegistrationTabs(string fc,DateTimeOffset now)
        {
            var tabs=new Dictionary<int,Dictionary<uint,int>>();
            for(int i=0;i<5;i++){
                if(!latest.TryGetValue($"fc:{fc}:{20000+i}",out var page) ||
                    page.Stacks==null || !Fresh(page.At,now))continue;
                var items=tabs[i]=new();
                foreach(var stack in page.Stacks.Where(s=>!s.Hq && SubmarineKits.Items.Contains(s.ItemId)))
                    items[stack.ItemId]=items.GetValueOrDefault(stack.ItemId)+stack.Quantity;
            }
            return tabs;
        }

        internal Dictionary<uint,int> Accessible(string fc,int? mask,DateTimeOffset now)
        {
            var counts=new Dictionary<uint,int>();
            for(int i=0;i<5;i++){
                if(mask is not int rights || (rights&(1<<i))==0 ||
                    !latest.TryGetValue($"fc:{fc}:{20000+i}",out var page) ||
                    page.Stacks==null || !Fresh(page.At,now))continue;
                foreach(var s in page.Stacks.Where(s=>!s.Hq))
                    counts[s.ItemId]=counts.GetValueOrDefault(s.ItemId)+s.Quantity;
            }
            return counts;
        }

        internal Dictionary<uint,int[]> Locations(string fc,int? mask,bool enabled,DateTimeOffset now,bool recentOnly)
        {
            var tabs=new Dictionary<uint,List<int>>();
            if(enabled)for(int tab=0;tab<5;tab++){
                if(mask is int rights && (rights&(1<<tab))==0)continue;
                if(!latest.TryGetValue($"fc:{fc}:{20000+tab}",out var page) || page.Stacks==null ||
                    recentOnly && !Fresh(page.At,now))continue;
                foreach(var id in page.Stacks.Where(s=>!s.Hq).Select(s=>s.ItemId).Distinct()){
                    if(!tabs.TryGetValue(id,out var list))tabs[id]=list=[];
                    list.Add(tab+1);
                }
            }
            return tabs.ToDictionary(k=>k.Key,k=>k.Value.ToArray());
        }

        internal (int Count,int Expected,DateTimeOffset? Oldest,int[] Offers,int OldTabs) Read(
            string fc,bool enabled,int? mask,IReadOnlyDictionary<uint,ushort> parts,
            DateTimeOffset? now=null,bool recentOnly=false,int[]? quantities=null)
        {
            int count=0,expected=0,oldTabs=0;
            var offers=new int[41];
            DateTimeOffset? oldest=null;
            if(enabled)for(int tab=0;tab<5;tab++){
                if(mask is int rights && (rights&(1<<tab))==0)continue;
                expected++;
                if(!latest.TryGetValue($"fc:{fc}:{20000+tab}",out var page) || page.Stacks==null)continue;
                count++;
                if(oldest==null || page.At<oldest)oldest=page.At;
                if(now.HasValue && !Fresh(page.At,now.Value)){
                    oldTabs|=1<<tab;
                    if(recentOnly)continue;
                }
                foreach(var s in page.Stacks)
                    if(!s.Hq && parts.TryGetValue(s.ItemId,out var id) && id is >0 and <=20){
                        if(quantities!=null)quantities[id]+=s.Quantity;
                        offers[id]=Math.Max(offers[id],s.Bound==true || s.Positions?.Any(p=>p.Bound==true)==true?2:1);
                    }
            }
            return (count,expected,oldest,offers,oldTabs);
        }
    }

    internal static bool Fresh(DateTimeOffset? at,DateTimeOffset now)=>
        at is {} date && date>=now.AddDays(-7) && date<=now.AddMinutes(5);

    // A forecast can lift ranks in an isolated copy only. Never invent an unlock,
    // refit, registration or saved pair on the actual fleet.
    internal sealed record Preview(P.Boat[] Ships,P.Rotation Plan,string Waiting);
    internal static Preview? AtStart(P.Boat[] fleet,P.Rotation? plan,int cap,bool pending,
        ushort[]? training,ushort[][] parts,Func<int,bool> fitsAtStart,long now)
    {
        if(pending || plan is not {Settings.Weekly:true,Settings.ShareParts:true} ||
            fleet.Length!=4 || parts.Length!=4 || parts.Any(p=>!X.Valid(p)) ||
            fleet.Where((b,i)=>b.Slot!=i || b.Registration==0 || !P.Enabled(b) || b.Rank<=0 || b.Rank>=cap).Any() ||
            fleet.All(b=>b.Rank>=P.Start))return null;
        var lifted=fleet.Select(b=>b.Rank<P.Start?b with{Rank=P.Start,Fit=fitsAtStart(b.Slot)}:b).ToArray();
        var settings=SubmarineLevelKits.Anchor(plan.Settings,lifted,cap,training,i=>parts[i],now);
        var preview=P.PlanFleet(lifted,settings,cap,now);
        string ranks=string.Join(", ",fleet.Where(b=>b.Rank<P.Start).Select(b=>$"#{b.Slot+1} R{b.Rank}"));
        return new(lifted,preview,ranks);
    }

    internal sealed record Candidate(string Fc,string Stamp,bool Verified);
    internal static Candidate[] Unchecked(IEnumerable<Candidate> shown,IReadOnlyDictionary<string,string> selected)=>
        shown.Where(c=>selected.GetValueOrDefault(c.Fc)!=c.Stamp).DistinctBy(c=>c.Fc).ToArray();

    internal static string Hold(P.Boat[] fleet,P.Rotation? plan,int cap,bool pending)
    {
        if(plan is not {Settings.Weekly:true})return "No weekly rotation";
        if(!plan.Settings.ShareParts)return "Part sharing is off";
        if(pending)return "Finish the open exchange or return the loan first";
        if(fleet.Length!=4 || fleet.Any(b=>!P.Enabled(b)))return "Enable four submarines";
        if(fleet.Any(b=>b.Registration==0) || !fleet.Select(b=>b.Slot).Order().SequenceEqual(new[]{0,1,2,3}))
            return "Scan all four workshop slots";
        if(fleet.Any(b=>b.Rank<=0))return "Scan the submarine ranks in the workshop";
        if(plan.Active && plan.Work is {Single:true} && fleet.All(b=>b.Rank<cap))return "";
        if(fleet.Any(b=>b.Rank<P.Start))return $"Waiting for R{P.Start} · "+string.Join(", ",fleet.Where(b=>b.Rank<P.Start).Select(b=>$"#{b.Slot+1} R{b.Rank}"));
        if(fleet.Any(b=>b.Rank>=cap))return $"R{cap} reached · no weekly part exchange";
        if(!plan.Active || plan.Ready<2)return "Need one gil-ready build, a leveling partner and O + J unlocked";
        if(!X.Pairs(plan.Settings.FirstPair).Any())return "Job rotation only · no fitted parts to share";
        return "";
    }

    // Only the projected post-fit spare pool can use outgoing components.
    // They never enter live inventory, another FC's pool or the frame budget.
    internal static P.Choice MixedChoice(P.Choice weekly,P.Boat[] ships,ushort[][] parts,int cap,long now)
    {
        if(!weekly.Weekly || !weekly.ShareParts || ships.Length!=4 || parts.Length!=4 ||
            ships.Where((b,i)=>!P.Enabled(b) || b.Slot!=i || b.Registration==0 || b.Rank<=0 ||
                b.Rank>=cap || !X.Valid(parts[i])).Any())
            throw new InvalidOperationException("Choose a 2+2 FC with sharing on and four enabled, recorded subs below cap.");
        int mask=weekly.Target(now);
        if(mask==0){
            var farmers=P.PlanFleet(ships,weekly,cap,now).Farmers;
            mask=ships.OrderByDescending(b=>parts[b.Slot].SequenceEqual(P.GilKit()))
                .ThenByDescending(b=>farmers.Contains(b.Slot)).ThenByDescending(b=>P.Eligible(b))
                .ThenByDescending(b=>b.Rank).ThenBy(b=>b.Slot).Take(2).Sum(b=>1<<b.Slot);
        }
        return weekly with{BestGil=true,FirstPair=weekly.WeekIndex(now)%2==0?mask:15^mask};
    }

    internal static bool SameBuild(IEnumerable<ushort[]> fitted)
    {
        var sets=fitted.ToArray();
        return sets.Length==4 && sets.All(parts=>X.Valid(parts) && parts.SequenceEqual(sets[0]));
    }
    internal static ushort[] Released(ushort[] before,ushort[] after)=>
        X.Valid(before) && X.Valid(after)?before.Where((id,i)=>id<=20 && id!=after[i]).ToArray():[];

    // A queued original can supply a frame or a delivery, never both.
    // Other stored originals can cover frames even if they cannot be traded.
    internal static (int Spares,int Bases) ForUpgrade(int need,int tradeable,int pending,int spendable,int frames)
    {
        int bases=Math.Max(0,frames-spendable-pending);
        int free=Math.Min(tradeable+pending,Math.Max(0,spendable+pending-frames));
        return (Math.Max(0,need-free),bases);
    }

    internal static Dictionary<uint,int> Pending(WorkshopQueueSave queue)=>queue.Items
        .SelectMany(i=>Enumerable.Repeat(i.ItemId,i.Quantity)).Skip(queue.Completed)
        .GroupBy(id=>id).ToDictionary(g=>g.Key,g=>g.Count());

    // Original demand includes pending modified projects even when a second
    // review only adds spares. Deduct existing frames exactly once.
    internal readonly record struct Budget(int Frames,int Bases,int Spares);
    internal static Budget Allocate(int upgrades,int pendingUpgrades,int tokens,int normalStock,
        int tradable,int pendingNormal,int reserved,int needed)
    {
        int frames=Math.Max(0,upgrades+pendingUpgrades-tokens);
        int spendable=Math.Max(0,normalStock+pendingNormal-reserved);
        int available=Math.Max(0,tradable+pendingNormal-reserved);
        var (spares,bases)=ForUpgrade(needed,available,0,spendable,frames);
        return new(frames,bases,spares);
    }

    // Typed frame projects cover only frames. Pending spares cover prior
    // shipments first. Only the general pool may fill either gap.
    internal static Budget AllocateParts(WorkshopPartPlan plan,FrameRecipe recipe,int upgrades,int tokens,
        int stock,int tradable,int keep,int otherSpares,int needed)
    {
        uint item=recipe.Normal;
        int pending=plan.Count(recipe.Modified,WorkshopPurpose.General)+plan.Count(recipe.Modified,WorkshopPurpose.Upgrade);
        int originals=plan.Count(item,WorkshopPurpose.FrameOriginal);
        int spares=plan.Count(item,WorkshopPurpose.WeeklySpare);
        int reserved=keep+Math.Max(0,otherSpares-spares);
        int outstanding=Math.Max(0,needed-Math.Max(0,spares-otherSpares));
        var budget=Allocate(upgrades,pending,tokens+originals,plan.OutsideKits(item,stock),
            plan.OutsideKits(item,tradable),plan.Count(item,WorkshopPurpose.General),reserved,outstanding);
        return budget with{Frames=Math.Max(0,upgrades+pending-tokens)};
    }

    internal static RetrievalEntry[] Batch(RetrievalEntry[] originals,RetrievalEntry[] spares,RetrievalEntry[] upgrades)=>
        originals.Concat(spares).Concat(upgrades).GroupBy(e=>(e.ItemId,e.Purpose))
            .Select(g=>g.First() with{Quantity=g.Sum(e=>e.Quantity)}).ToArray();

    internal static ushort[] ReuseForTraining(WorkshopFitSelection[] fits)
    {
        var used=new List<ushort>();
        var kit=P.GilKit();
        foreach(var group in fits.GroupBy(f=>f.Fc)){
            var loose=group.Where(f=>f.Target.SequenceEqual(kit))
                .SelectMany(f=>Released(f.Fitted,f.Target)).ToList();
            // Modified parts are local refit supplies only. Never put them in
            // the pool of ordinary temporary spares or in the frame budget.
            if(group.Count()==4 && group.Count(f=>f.Target.SequenceEqual(kit))==2)
                foreach(var f in group.Where(f=>X.Valid(f.Fitted) && X.Valid(f.Target)))
                    loose.AddRange(P.Upgrades(f.Target,f.Fitted).Where(id=>id>20));
            foreach(var f in group.Where(f=>X.Valid(f.Target) && X.Valid(f.Fitted) && !f.Target.SequenceEqual(kit)))
                foreach(var id in P.Upgrades(f.Fitted,f.Target))
                    if(loose.Remove(id))used.Add(id);
        }
        return used.ToArray();
    }

    internal static ushort[] LooseAfterFit(WorkshopFitSelection[] fits)
    {
        var remaining=fits.SelectMany(f=>Released(f.Fitted,f.Target)).ToList();
        foreach(var id in ReuseForTraining(fits))remaining.Remove(id);
        return remaining.ToArray();
    }

    // A projected fit consumes loose components before a second shift can
    // borrow them. Offers are priority flags, never quantities. Preserve a
    // real surplus (including a bound tab copy) and mark releases separately.
    internal static void ProjectSpareStock(WorkshopFitSelection[] fits,bool mixed,int[] bags,
        int[] tabs,int[] offers,HashSet<ushort> released)
    {
        foreach(var id in DeliveryChanges(fits,mixed)){
            if(bags[id]>0)bags[id]--;
            else if(tabs[id]>0 && --tabs[id]==0)offers[id]=0;
        }
        released.RemoveWhere(id=>bags[id]>0);
        foreach(var id in released)bags[id]=1;
    }

    // Old mixed reviews could flag the still-bagged gil kits as temporary
    // spares. Ignore only the exact copies consumed by both incoming kits.
    // A separate count, an explicit order or incomplete evidence wins.
    internal static bool LegacyKitOverlap(ushort id,bool estimated,ushort[] held,ushort[] demand,
        int[] tradable,bool requested)
    {
        if(requested || !estimated || !held.Contains(id) || !P.GilKit().Contains(id))return false;
        bool Exact(ushort part)=>demand.Count(x=>x==part)==2 && tradable[part]==2;
        return P.GilKit().All(Exact) && held.Distinct().Count(part=>P.GilKit().Contains(part))>=2;
    }

    // An old projected spare can duplicate a real, bound spare in the same
    // component position. Only that FC's own complete mixed fit may use it.
    internal static bool DuplicateLevelReserve(ushort id,ushort[] local,int[] tradable,
        HashSet<ushort> bound,ushort[][] fitted,bool requested,ushort[]? demand=null)
    {
        if(requested || id is <=4 or >20 || !local.Contains(id) || tradable[id]!=1 ||
           bound.Contains(id) || fitted.Length!=4 || !fitted.All(X.Valid) ||
           !SubmarineLevelKits.ReuseBridge().Contains(id) ||
           fitted.Count(set=>set.Contains(id))!=1 || P.GilKit().Any(p=>tradable[p]!=2))return false;
        return local.Any(other=>other>0 && other<id && other%4==id%4 && bound.Contains(other) &&
            demand?.Contains(other)!=true);
    }

    internal static WorkshopFitSelection[] Latest(IEnumerable<WorkshopUpgradeBatch> batches)=>
        batches.Reverse().SelectMany(b=>b.Fits).DistinctBy(f=>(f.Fc,f.Slot)).ToArray();

    // The pickup planner leaves this FC's changes in its own chest. Its
    // completed receipts still exist when the operator returns for a refit.
    internal static int[]? LocalFittings(WorkshopQueueSave queue,string fc,string owner,
        (int Slot,uint Registration,ushort[] Parts)[] crew)
    {
        if(queue.Completed<=0 || queue.Completed!=queue.Items.Sum(e=>e.Quantity) ||
           queue.FrameBases!=0 || !WorkshopQueueBook.CanSwitch(queue) || crew.Length!=4 ||
           crew.Select(c=>c.Slot).Distinct().Count()!=4 || string.IsNullOrEmpty(owner) ||
           queue.UpgradeBatches.Reverse().SelectMany(b=>b.Companies).FirstOrDefault(c=>c.Fc==fc)?.Recipient!=owner)
            return null;
        var original=Latest(queue.UpgradeBatches).Where(f=>f.Fc==fc).ToArray();
        if(original.Length!=4 || original.Count(f=>f.Target.SequenceEqual(P.GilKit()))!=2 ||
           original.Any(f=>!X.Valid(f.Fitted)))return null;
        var current=new List<WorkshopFitSelection>();
        foreach(var fit in original){
            var ship=crew.FirstOrDefault(c=>c.Slot==fit.Slot);
            if(ship.Registration==0 || CurrentFit(fit,fc,ship.Slot,ship.Registration,ship.Parts) is not {} verified)return null;
            current.Add(verified);
        }
        // Never grant a new allocation for a changed build. Count only the
        // original share still needed, including parts reused across the four.
        var limits=DeliveryChanges(original,true).ToList();
        var result=new int[41];
        foreach(ushort id in DeliveryChanges(current.ToArray(),true))
            if(id is >0 and <=40 && limits.Remove(id))result[id]++;
        return result;
    }

    // A fit stays attached to a registration, not to whichever parts were
    // equipped when the crafting queue was created. Never modify the receipt.
    internal static WorkshopFitSelection? CurrentFit(WorkshopFitSelection saved, string fc, int slot,
        uint registration, ushort[] parts)
    {
        if(saved.Fc!=fc || slot is <0 or >3 || saved.Slot!=slot || registration==0 ||
            saved.Registration!=registration || !X.Valid(parts) || !X.Valid(saved.Target))return null;
        return saved with{Fitted=parts.ToArray()};
    }

    // After a weekly rotation an entire saved build can be on the other boat.
    // Count each equipped part once, only within a complete shared 2+2 fleet.
    internal static ushort[] DeliveryChanges(WorkshopFitSelection[] fits,bool share)
    {
        if(!share || fits.Length!=4 || fits.Count(f=>f.Target.SequenceEqual(P.GilKit()))!=2)
            return Changes(fits);
        if(fits.Select(f=>f.Fc).Distinct().Count()!=1 ||
            !fits.Select(f=>f.Slot).Order().SequenceEqual(new[]{0,1,2,3}) ||
            fits.Any(f=>f.Registration==0 || !X.Valid(f.Target) || !X.Valid(f.Fitted)))
            throw new InvalidOperationException("Refresh the four registered submarine builds.");
        var available=fits.SelectMany(f=>f.Fitted).ToList();
        return fits.SelectMany(f=>f.Target).Where(id=>!available.Remove(id)).ToArray();
    }

    // Keep local copies in the chest, preferring nontradable ones. Carry
    // the outstanding reserve to the next tab only after this tab settles.
    internal static ChestStack[] PickupSources(ChestStack[] page,Dictionary<uint,int> keep,
        out Dictionary<uint,int> left)
    {
        left=new(keep);
        var stock=new List<ChestStack>();
        foreach(var s in page.Where(s=>s.Item!=0 && !s.Hq && s.Quantity>0).OrderBy(s=>s.CanDeposit)){
            int count=left.GetValueOrDefault(s.Item);
            if(count>0){
                if(count<=s.Quantity)left.Remove(s.Item);
                else left[s.Item]=count-s.Quantity;
                continue;
            }
            if(s.CanDeposit)stock.Add(s);
        }
        return stock.ToArray();
    }

    // Delivery honors the latest plan per slot. Use those same selections
    // even on old queues and after crafting finishes. A new registration
    // in a reused slot does not inherit the previous submarine's plan.
    internal sealed class UpgradeIndex(WorkshopUpgradeBatch[] batches)
    {
        internal readonly WorkshopUpgradeBatch[] Source=batches;
        private readonly Dictionary<(string Fc,int Slot,uint Registration),WorkshopFitSelection> planned=
            Latest(batches).Where(f=>f.Slot is >=0 and <4 && f.Registration!=0)
                .ToDictionary(f=>(f.Fc,f.Slot,f.Registration));
        private readonly ushort[] kit=P.GilKit();

        internal WorkshopFitSelection? Find(string fc,int slot,uint registration)=>
            planned.GetValueOrDefault((fc,slot,registration));

        internal bool SelectGilKit(string fc,P.Boat boat,ushort[] fitted,bool includePlanned)=>
            boat.Rank>=P.Start && (includePlanned ||
                Find(fc,boat.Slot,boat.Registration)==null && !fitted.SequenceEqual(kit));
    }

    internal static ushort[] Changes(WorkshopFitSelection[] fits)
    {
        if(fits.Any(f=>!X.Valid(f.Fitted) || !X.Valid(f.Target)))
            throw new InvalidOperationException("Refresh the recorded submarine builds.");
        var changes=fits.SelectMany(f=>P.Upgrades(f.Fitted,f.Target)).ToList();
        foreach(var id in ReuseForTraining(fits))changes.Remove(id);
        return changes.ToArray();
    }

    // A revision is offered only for an intact, single batch before crafting.
    // Remove only normal upgrade rows whose demand disappeared. Never edit
    // frame originals, spares, other projects or any completed copy.
    internal static RetrievalEntry[]? RevisedUpgrades(WorkshopQueueSave queue,WorkshopFitSelection[] fits,
        Func<ushort,uint> item,RetrievalEntry[]? additional=null)
    {
        if(queue.UpgradeBatches is not [var prior] || queue.Completed!=0 || queue.FrameBases!=0 ||
            queue.PendingCollection!=0 || queue.PendingDeposit!=0 || queue.DepositInFlight!=0 ||
            queue.ReadyToCollect!=0 || prior.Fits.Length!=fits.Length || fits.Length==0 ||
            prior.Upgrades.Any(e=>e.Purpose!=WorkshopPurpose.Upgrade) ||
            !queue.Items.SequenceEqual(Batch(prior.Originals,prior.Spares,prior.Upgrades)))return null;
        var kit=P.GilKit();
        foreach(var f in fits){
            var before=prior.Fits.FirstOrDefault(x=>x.Fc==f.Fc && x.Slot==f.Slot);
            if(before==null || f.Registration==0 || before.Registration!=f.Registration || before.Name!=f.Name ||
                !before.Fitted.SequenceEqual(f.Fitted) || !X.Valid(before.Target) ||
                before.Target.SequenceEqual(kit)!=f.Target.SequenceEqual(kit))return null;
        }
        var removed=Changes(prior.Fits).ToList();
        var needed=new List<uint>();
        foreach(var id in Changes(fits)){
            if(removed.Remove(id))continue;
            if(id>20 || item(id)==0)return null;
            needed.Add(item(id));
        }
        if(removed.Count==0 || removed.Any(id=>id>20))return null;
        var cut=removed.Select(item).ToList();
        if(cut.Contains(0u))return null;
        var revised=new List<RetrievalEntry>();
        foreach(var entry in prior.Upgrades){
            int n=entry.Quantity;
            while(n>0 && cut.Remove(entry.ItemId))n--;
            if(n>0)revised.Add(entry with{Quantity=n});
        }
        if(cut.Count!=0)return null;
        // A faster mixed build may keep its modified stern but use a
        // different normal bridge. Append only the newly reviewed shortfall.
        foreach(var entry in additional??[]){
            if(entry.Purpose!=WorkshopPurpose.Upgrade || entry.Quantity<1)return null;
            for(int i=0;i<entry.Quantity;i++)if(!needed.Remove(entry.ItemId))return null;
            revised.Add(entry);
        }
        if(revised.Sum(e=>e.Quantity)>=prior.Upgrades.Sum(e=>e.Quantity))return null;
        if(queue.House.Length!=0 && !queue.Items.Take(1).SequenceEqual(Batch(prior.Originals,prior.Spares,revised.ToArray()).Take(1)))
            return null;
        return revised.ToArray();
    }

    // Earlier reviews can already own part of the same queue. Only a new
    // selection of the same slot replaces that allocation.
    internal static Dictionary<uint,int> AvailableForReview(WorkshopQueueSave queue,
        WorkshopFitSelection[] selected,Dictionary<uint,int> stock,Func<ushort,uint> item)
    {
        var plan=WorkshopPartPlan.Read(queue,item);
        var available=plan.Projects(WorkshopPurpose.Upgrade).ToDictionary(p=>p.Item,p=>p.Count);
        foreach(var (id,n) in stock)
            available[id]=available.GetValueOrDefault(id)+plan.Loose(id,n,WorkshopPurpose.Upgrade);
        if(queue.UpgradeBatches.Length==0 || WorkshopPolicy.Next(queue)==null)return available;
        var prior=Latest(queue.UpgradeBatches).Where(f=>!selected.Any(s=>s.Fc==f.Fc && s.Slot==f.Slot)).ToArray();
        foreach(var id in Changes(prior).Select(item))available[id]=Math.Max(0,available.GetValueOrDefault(id)-1);
        return available;
    }

    // These are absolute bag targets. Only released parts in this fleet and
    // available chest copies reduce the targets. The receiver checks bags live.
    internal static DeliveryItem[] Cargo(WorkshopFitSelection[] fits,Func<ushort,uint> item,
        IEnumerable<uint> spares,Dictionary<uint,int> chest,bool share=false)
    {
        if(fits.Select(f=>f.Fc).Distinct().Count()>1 ||
            fits.Select(f=>f.Slot).Distinct().Count()!=fits.Length)
            throw new InvalidOperationException("Review a single fleet and one build per registered slot.");
        var required=DeliveryChanges(fits,share).Select(item).Concat(spares.Distinct()).ToArray();
        if(required.Contains(0u))throw new InvalidOperationException("Missing part data. Review the builds.");
        return required.GroupBy(id=>id).OrderBy(g=>g.Key)
            .Select(g=>new DeliveryItem(g.Key,false,g.Count()-chest.GetValueOrDefault(g.Key)))
            .Where(i=>i.Quantity>0).ToArray();
    }

    internal sealed record Pair(ushort[] Used,bool Blocked=false);
    internal sealed record Summary(ushort[] Bags,ushort[] Chest,uint[] Missing,bool Blocked);
    // Shark placeholders only break temporary cycles. They can never be
    // mistaken for permanent upgrades in the optimizer's stock.
    internal static int[] Probe(int[] offers)
    {
        var possible=offers.Select(p=>p>0?2:0).ToArray();
        for(int i=1;i<=4;i++)if(possible[i]==0)possible[i]=1;
        return possible;
    }

    internal static Pair Automatic(A.Request request)
    {
        var result=A.Find(request);
        if(result.Blocked && request.Items.Spares is {} offers)
            result=A.Find(request with{Items=request.Items with{Spares=Probe(offers)}});
        return result.Pick is {} change?new(X.Temporary(change.Moves)):
            new([],result.Blocked || result.Gil.Daily<=0 || result.Level.Daily<=0);
    }

    internal static Pair Classic(X.Option[] options,int receiver,int donor,ushort[] a,ushort[] b,
        A.Stock stock,Func<int,ushort[],bool> legal,bool fit)
    {
        if(options.Length==0)return new([],!fit);
        int changes=X.Indices(options[0].Mask).Count();
        var offers=stock.Spares??new int[41];
        int[]?[] pools=[null,offers,Probe(offers)];
        foreach(var available in pools)
            foreach(var option in options.TakeWhile(o=>X.Indices(o.Mask).Count()==changes)){
                var moves=X.Moves(option,receiver,donor,a,b,id=>stock.Bags[id],legal,available);
                if(moves.Length>0)return new(X.Temporary(moves));
            }
        return new([],true);
    }

    internal static Summary Summarize(IEnumerable<Pair> pairs,A.Stock stock)
    {
        var checks=pairs.ToArray();
        var used=checks.SelectMany(p=>p.Used).Distinct().Order().ToArray();
        var bags=used.Where(id=>stock.Bags[id]>0).ToArray();
        var chest=used.Except(bags).Where(id=>stock.Spares?[id]>0).ToArray();
        var missing=used.Except(bags).Except(chest).Select(id=>K.Basic[(id+1)%4]).Distinct().ToArray();
        return new(bags,chest,missing,checks.Any(p=>p.Blocked));
    }

    internal sealed record Order(string Fc,string Owner,uint[] Items,bool Verified)
    {
        internal DeliveryItem[] Goal=>Items.Distinct().Order().Select(i=>new DeliveryItem(i,false,1)).ToArray();
    }

    internal static Dictionary<uint,int> Craft(IEnumerable<Order> selection,IReadOnlyDictionary<uint,int> available,
        IEnumerable<(uint Id,int Quantity)> queue,int completed)
    {
        var need=selection.SelectMany(o=>o.Items.Select(id=>(o.Fc,Id:id))).Distinct().Select(i=>i.Id);
        return P.Outstanding(need,available,queue,completed);
    }

    internal static DeliveryRoundStop[] Stops(IEnumerable<Order> selection,SubmarineDelivery.Contact[] contacts,
        string carrier,bool estate)
    {
        var stops=new List<DeliveryRoundStop>();
        var seen=new HashSet<string>();
        foreach(var row in selection){
            if(row.Owner==carrier)continue;
            var member=contacts.FirstOrDefault(c=>c.Id==row.Owner);
            if(member==null || !member.CanReceive(row.Fc) || !seen.Add(row.Fc) ||
                row.Items.Length==0 || row.Items.Any(id=>!K.Basic.Contains(id)))
                throw new InvalidOperationException("Review the spare parts and the FC operators.");
            stops.Add(new(member.Id,row.Goal,estate && member.Floater));
        }
        return stops.ToArray();
    }
}
