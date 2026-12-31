using A=EquinoxCompanion.SubmarineJobOptimizer;
using S=EquinoxCompanion.SubmarineJobSpares;
using X=EquinoxCompanion.SubmarineExchange;

namespace EquinoxCompanion;

// Saved stock only decides whether to walk over. No slot, transfer, or
// loan can be constructed from a saved page. All pickups use the live scan.
internal static class SubmarinePartVisits
{
    internal sealed record Survey(int Mask,int[] Counts,DateTimeOffset Oldest)
    {
        internal int? DiveCredits {get;init;}
        internal HashSet<ushort>? PossibleBound {get;init;}
        internal bool MayHaveBound(ushort id)=>id is >=1 and <=40 && Counts[id]>0 &&
            (PossibleBound==null || PossibleBound.Contains(id));

        // A negative result only suppresses a trip. A possible kit must still
        // pass the in-game offer, space, bridge and live slot checks.
        internal Dictionary<uint,int> RegistrationShortage(int cost,bool reuseBridge,
            Func<uint,int> held,IReadOnlyDictionary<uint,ushort> ids)
        {
            var missing=new Dictionary<uint,int>();
            foreach(var (item,goal) in SubmarineKits.RegistrationGoals(cost,reuseBridge)){
                int? available=item==SubmarineKits.Credit?DiveCredits:
                    ids.TryGetValue(item,out var id)?Counts[id]:null;
                if(available is not int stock)continue;
                int shortfall=goal-held(item)-stock;
                if(shortfall>0)missing[item]=shortfall;
            }
            return missing;
        }

        internal int Tabs=>System.Numerics.BitOperations.PopCount((uint)Mask);
        internal bool Empty=>!Counts.Any(n=>n>0);
        internal bool Same(Survey? other)=>other!=null && Mask==other.Mask && Counts.SequenceEqual(other.Counts);
        internal int[] Offers()=>Counts.Select((n,id)=>n>0 && id<=20?1:0).ToArray();
        internal bool CanComplete(IEnumerable<uint[]> kits,Func<uint,int> held,IReadOnlyDictionary<uint,ushort> ids)=>
            kits.Any(set=>set.All(item=>held(item)>0 || !ids.TryGetValue(item,out var id) || Counts[id]>0));
    }

    internal static bool Fresh(DateTimeOffset? at,DateTimeOffset now)=>
        at is {} t && t>=now.AddHours(-72) && t<=now.AddMinutes(5);

    // A real deposit is an opportunity to refresh older pages while the chest
    // is already open. Only visit other withdrawable, visible item tabs.
    internal static bool Refresh(FleetChestPage? page,DateTimeOffset now)=>
        page?.Parts==null || page.PartsPending!=null || page.At<now.AddHours(-24) || page.At>now.AddMinutes(5);

    internal static uint[]? Parts(IEnumerable<StorageStack> stacks,IReadOnlyDictionary<uint,ushort> ids)
    {
        if(ids.Count!=40)return null;
        var items=new List<uint>();
        foreach(var stack in stacks){
            if(!ids.ContainsKey(stack.ItemId))continue;
            if(stack.Quantity is <1 or >200 || items.Count+stack.Quantity>200 || stack.Hq)return null;
            for(int i=0;i<stack.Quantity;i++)items.Add(stack.ItemId);
        }
        items.Sort();
        return items.ToArray();
    }

    // Never let an older rank hide an extra tab already visible in game.
    internal static int ScanTabs(int unlocked,int visibleMask)=>
        unlocked is >=1 and <=5?Math.Max(unlocked,32-System.Numerics.BitOperations.LeadingZeroCount((uint)visibleMask&31u)):5;

    internal static Survey? Read(string fc,FleetAccess access,DateTimeOffset now,
        IReadOnlyDictionary<string,FleetChestPage> local,WeeklySparePlan.Pages shared,
        IReadOnlyDictionary<uint,ushort> ids,int unlocked=0)
    {
        if(!SubmarineProgression.HasCompany(fc) || access.ChestMask is not int mask || mask is <1 or >31 ||
            !Fresh(access.ChestAt,now) || ids.Count!=40 || ids.ContainsKey(0) ||
            ids.Values.Any(i=>i is <1 or >40) || ids.Values.Distinct().Count()!=40)return null;
        bool ranked=unlocked is >=1 and <=5;
        if(ranked)mask&=(1<<unlocked)-1;
        int? credits=0;
        int covered=0;
        var counts=new int[41];
        var possibleBound=new HashSet<ushort>();
        var oldest=now;
        for(int tab=0;tab<5;tab++){
            int bit=1<<tab;
            if((mask&bit)==0)continue;
            string key=$"fc:{fc}:{20000+tab}";
            var (at,stacks)=shared.Latest(key);
            var page=local.GetValueOrDefault(key);
            if(page?.PartsPending is {} pending && at<=pending)return null;
            // Keep the newest reading per tab across operators and clients.
            // Never combine an older quantity with a newer snapshot.
            bool useLocal=page!=null && page.At>=at && (page.Parts!=null || page.At>at);
            var sharedAt=at;
            if(useLocal)at=page!.At;
            if(!ranked && (access.Unavailable&bit)!=0 && access.SurveyedAt is {} checkedAt &&
                Fresh(checkedAt,now) && at<checkedAt)continue;
            if(!Fresh(at,now))return null;
            var items=useLocal?page!.Parts:stacks==null?null:Parts(stacks,ids);
            if(items==null || items.Length>200)return null;
            foreach(var item in items){
                if(!ids.TryGetValue(item,out var id))return null;
                counts[id]++;
                if(useLocal?page!.BoundParts?.Contains(item)!=false:
                    stacks!.Any(s=>s.ItemId==item && s.Bound!=false))possibleBound.Add(id);
            }
            // Never use a previous credit count after a newer tab observation.
            int? tabCredits=useLocal?page!.DiveCredits:null;
            if(tabCredits==null && at==sharedAt && stacks!=null)
                tabCredits=stacks.Where(s=>s.ItemId==SubmarineKits.Credit && !s.Hq).Sum(s=>s.Quantity);
            credits+=tabCredits;
            covered|=bit;
            if(at<oldest)oldest=at;
        }
        return covered==0?null:new(covered,counts,oldest){DiveCredits=credits,PossibleBound=possibleBound};
    }

    // Mirror the live reservation rules, including Shark parts saved for new
    // boats. A saved offer has no slot and is only a reason to verify in person.
    internal static A.Stock Available(Survey survey,A.Stock bags,int room,bool paired,uint held)
    {
        var chest=new int[41];
        var offers=new int[41];
        uint local=bags.LocalSpares;
        for(ushort id=1;id<=40;id++){
            chest[id]=bags.AvailableChest(id,survey.Counts[id]);
            if(chest[id]==0 || id>20)continue;
            bool present=(held&S.Flag(id))!=0;
            if(id<=4 && paired && !present)local|=S.Flag(id);
            if(!present || bags.Bags[id]>0)offers[id]=1;
        }
        return bags with{Chest=chest,Spares=offers,LocalSpares=local,Room=room,ConfirmedSpareStock=null};
    }

    internal static bool Needed(A.Request[] requests,int home,A.Stock supply)
    {
        if(!supply.Chest.Any(n=>n>0))return false;
        var demand=new A.PickupDemand();
        if(A.Shopping(requests,home,supply,demand).Length>0 || demand.VerifyReservedCopy)return true;
        // The upgrade may already be in bags, but using it would leave only
        // the spare in the chest. Check that copy before releasing the bag one.
        if(demand.Fitting.GroupBy(id=>id).Any(g=>(supply.LocalSpares&S.Flag(g.Key))!=0 &&
            supply.Chest[g.Key]>0 && supply.Bags[g.Key]<=g.Count()))return true;
        // A temporary loan is never part of Shopping's permanent pickup list.
        // Check swaps with fitted sets and bags, just like the live second pass.
        if(supply.Spares==null || !supply.Spares.Any(n=>n>0))return false;
        var loose=supply with{Chest=new int[41]};
        foreach(var request in requests){
            if(request.SoloOrder!=null)continue;
            var pick=A.Find(request with{Home=home,Items=loose}).Pick;
            if(pick!=null && X.Temporary(pick.Moves).Any(id=>loose.Bags[id]==0 && supply.Spares[id]>0))
                return true;
        }
        return false;
    }
}
