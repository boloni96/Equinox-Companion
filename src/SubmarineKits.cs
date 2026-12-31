namespace EquinoxCompanion;

// Workshop parts are inventory item IDs. Vessel equipment uses SubmarinePart row IDs.
internal static class SubmarineKits
{
    internal const uint Hull=21794, Stern=21795, Bow=21792, Shark=21793, Unkiu=21797, Credit=22317;
    internal static readonly uint[] Basic=[Hull,Stern,Bow,Shark];
    internal static readonly uint[] Items=[Hull,Stern,Bow,Shark,Unkiu,Credit];
    internal static bool AllShark(ushort hull,ushort stern,ushort bow,ushort bridge) =>
        hull==3 && stern==4 && bow==1 && bridge==2;
    internal static bool CanSwap(bool enabled,int cost,int credits,int hull,int stern,int bow,int shark,int unkiu) =>
        enabled && cost is 3 or 5 or 7 && credits>=cost && hull>0 && stern>0 && bow>0 && shark==0 && unkiu>0;
    internal static bool ReceivedBridge(int sharkBefore,int unkiuBefore,int shark,int unkiu,ushort equipped) =>
        equipped==6 && sharkBefore==0 && unkiuBefore>0 && shark==sharkBefore+1 && unkiu==unkiuBefore-1;

    internal sealed record Bag(string Owner,string Label,bool Registration,bool Live,Dictionary<uint,int>? Counts)
    {
        internal int ChestMask {get;init;}
    }
    internal sealed record Boat(string Name,bool Compatible,bool Away);
    internal sealed record Company(string Id,string Name,int Registered,int Slots,Boat[] Donors,Bag[] Members)
    {
        internal Dictionary<int,Dictionary<uint,int>>? Tabs {get;init;}
    }
    internal sealed record Slot(string Fc,string Company,int Number,Bag? Holder,Boat? Donor,uint[] Missing,int CreditsMissing)
    {
        internal int Cost=>Number*2-1;
        internal Dictionary<uint,int>? FromChest {get;init;}
        internal bool Known=>Holder?.Counts!=null || FromChest!=null && Missing.Length==0 && CreditsMissing==0;
        internal bool Supplied=>Known && Missing.Length==0 && CreditsMissing==0;
        internal bool Upgrade=>Donor!=null;
        internal string Readiness=>!Known?"Bags unverified":!Supplied?"Needs supplies":
            Holder?.Registration!=true?"Supplied · check FC rights":Donor is {Compatible:false}?"Supplied · waiting for rank or capacity":
            Donor is {Away:true}?"Supplied · waiting for return":FromChest!=null?"Supplied · recheck FC chest":"Ready";
    }

    internal static List<Slot> Plan(IEnumerable<Company> companies,bool preferUpgrade,
        IReadOnlyDictionary<(string Fc,int Number),string>? recipients=null)
    {
        List<Slot> result=[];
        var remaining=new Dictionary<string,Dictionary<uint,int>>();
        foreach(var fc in companies.Where(c=>c.Id.Length>0 && c.Id!="0").DistinctBy(c=>c.Id)){
            // Each carried part, credit and equipped bridge is assigned at most once.
            var donors=new Queue<Boat>(fc.Donors.DistinctBy(b=>b.Name).OrderByDescending(b=>b.Compatible).ThenBy(b=>b.Away));
            // A shared tab is a single pool even when several FC members have access.
            var pages=fc.Tabs?.ToDictionary(e=>e.Key,e=>new Dictionary<uint,int>(e.Value));
            IEnumerable<Dictionary<uint,int>> Access(Bag? actor){
                if(pages==null || actor is not {Registration:true})yield break;
                for(int i=0;i<5;i++)if((actor.ChestMask&(1<<i))!=0 && pages.TryGetValue(i,out var tab))yield return tab;
            }
            var members=fc.Members.DistinctBy(b=>b.Owner).ToArray();
            foreach(var b in members)if(b.Counts!=null)remaining.TryAdd(b.Owner,new(b.Counts));
            for(int slot=fc.Registered+1;slot<=Math.Min(fc.Slots,4);slot++){
                int cost=slot*2-1;
                // A first registration has no bridge to recycle, even in upgrade mode.
                var donor=slot>1 && donors.TryPeek(out var boat)?boat:null;
                Slot Offer(Bag? bag){
                    var stock=bag==null?null:remaining.GetValueOrDefault(bag.Owner);
                    int Held(uint id)=>stock?.GetValueOrDefault(id)??0;
                    // Prefer a loose Shark bridge. A supplied Unkiu kit is covered even
                    // when the old boat is out at sea or has yet to reach rank 15.
                    var tabs=Access(bag).ToArray();
                    int Available(uint id)=>tabs.Sum(p=>p.GetValueOrDefault(id));
                    bool upgrade=donor!=null && Held(Shark)==0 && Available(Shark)==0 &&
                        (Held(Unkiu)>0 || preferUpgrade && donor.Compatible);
                    uint[] required=[Hull,Stern,Bow,upgrade?Unkiu:Shark];
                    Dictionary<uint,int>? used=null;
                    int Need(uint item,int wanted){
                        int deficit=Math.Max(0,wanted-Held(item));
                        int found=item==Unkiu?0:Math.Min(deficit,Available(item));
                        if(found>0)(used??=[])[item]=found;
                        return deficit-found;
                    }
                    return new(fc.Id,fc.Name,slot,bag,upgrade?donor:null,
                        required.Where(id=>Need(id,1)>0).ToArray(),Need(Credit,cost)){FromChest=used};
                }
                // Make the choice before allocating any stock or equipped bridge.
                // A missing explicit recipient must never revert to another FC member.
                var candidates=members;
                if(recipients!=null && recipients.TryGetValue((fc.Id,slot),out var ownerId))
                    candidates=members.Where(b=>ownerId.Length>0 && b.Owner==ownerId).ToArray();
                var chosen=candidates.Select(Offer).OrderByDescending(x=>x.Supplied)
                    .ThenBy(x=>x.Missing.Length).ThenByDescending(x=>x.Known)
                    .ThenByDescending(x=>x.Holder!.Registration).ThenBy(x=>x.CreditsMissing)
                    .ThenBy(x=>x.FromChest?.Values.Sum()??0)
                    .ThenByDescending(x=>x.Holder!.Live).FirstOrDefault()??Offer(null);
                if(chosen.FromChest!=null)foreach(var (id,needed) in chosen.FromChest){
                    int left=needed;
                    foreach(var tab in Access(chosen.Holder)){
                        int take=Math.Min(left,tab.GetValueOrDefault(id));
                        if(take>0){tab[id]-=take;left-=take;}
                        if(left==0)break;
                    }
                }
                if(chosen.Upgrade)donors.Dequeue();
                if(chosen.Holder is {Counts:not null} owner){
                    var stock=remaining[owner.Owner];
                    foreach(uint item in new[]{Hull,Stern,Bow,chosen.Upgrade?Unkiu:Shark})
                        if(stock.GetValueOrDefault(item)>0)stock[item]--;
                    stock[Credit]=Math.Max(0,stock.GetValueOrDefault(Credit)-cost);
                }
                result.Add(chosen);
            }
        }
        return result;
    }

    internal static Dictionary<uint,int> RegistrationGoals(int cost,bool reuseBridge=false)
    {
        if(cost is not (1 or 3 or 5 or 7))return [];
        var goals=Basic.ToDictionary(id=>id,_=>1);
        if(reuseBridge && cost>1)goals.Remove(Shark);
        goals[Credit]=cost;
        return goals;
    }

    // Simulate the same per-stack withdrawals before committing the first one.
    // No partial kit collection just because the credits appeared on tab 1.
    internal static bool CanCollect(IReadOnlyDictionary<uint,int> goals,IEnumerable<ChestStack> tabs,
        IEnumerable<ChestStack> inventory,out uint[] pages,out Dictionary<uint,int> missing)
    {
        pages=[];
        var bags=inventory.Where(s=>s.Container<4).ToArray();
        var stock=tabs.Where(s=>s.Container is >=20000 and <=20004 && !s.Hq && s.Quantity>0 && goals.ContainsKey(s.Item))
            .OrderBy(s=>s.CanDeposit).ToArray();
        int Held(uint id)=>bags.Where(s=>!s.Hq && s.Item==id).Sum(s=>s.Quantity);
        missing=goals.Where(g=>g.Value>0).ToDictionary(g=>g.Key,g=>Math.Max(0,
            g.Value-Held(g.Key)-stock.Where(s=>s.Item==g.Key).Sum(s=>s.Quantity)));
        missing=missing.Where(pair=>pair.Value>0).ToDictionary(e=>e.Key,e=>e.Value);
        if(goals.Count==0 || missing.Count>0)return false;
        var touched=new List<uint>();
        while(ChestTransferPlanner.Withdraw(stock,bags,goals,RetrievalQuality.NqOnly) is {} move){
            var source=move.Source;
            var destination=move.Destination;
            stock[Array.IndexOf(stock,source)]=source with{Quantity=source.Quantity-move.Quantity};
            bags[Array.IndexOf(bags,destination)]=destination with{Item=source.Item,Hq=false,Limit=source.Limit,Quantity=destination.Quantity+move.Quantity};
            touched.Add(source.Container);
        }
        pages=touched.Distinct().ToArray();
        return goals.All(g=>Held(g.Key)>=g.Value);
    }

    internal static Dictionary<uint,int> ToQueue(IEnumerable<Slot> slots,IEnumerable<(uint Item,int Count)> projects,int completed)
    {
        var needed=slots.SelectMany(x=>x.Missing).GroupBy(id=>id).ToDictionary(g=>g.Key,g=>g.Count());
        foreach(var (item,count) in projects){
            int done=Math.Clamp(completed,0,count);
            completed-=done;
            if(needed.ContainsKey(item))needed[item]=Math.Max(0,needed[item]-(count-done));
        }
        return needed.Where(e=>e.Value>0).ToDictionary(e=>e.Key,e=>e.Value);
    }
}
