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

    internal sealed record Bag(string Owner,string Label,bool Registration,bool Live,Dictionary<uint,int>? Counts);
    internal sealed record Boat(string Name,bool Compatible,bool Away);
    internal sealed record Company(string Id,string Name,int Registered,int Slots,Boat[] Donors,Bag[] Members);
    internal sealed record Slot(string Fc,string Company,int Number,Bag? Holder,Boat? Donor,uint[] Missing,int CreditsMissing)
    {
        internal int Cost=>Number*2-1;
        internal bool Known=>Holder?.Counts!=null;
        internal bool Supplied=>Known && Missing.Length==0 && CreditsMissing==0;
        internal bool Upgrade=>Donor!=null;
        internal string Readiness=>!Known?"Bags unverified":!Supplied?"Needs supplies":
            Holder?.Registration!=true?"Supplied · check FC rights":Donor is {Compatible:false}?"Supplied · waiting for rank or capacity":
            Donor is {Away:true}?"Supplied · waiting for return":"Ready";
    }

    internal static List<Slot> Plan(IEnumerable<Company> companies,bool preferUpgrade,
        IReadOnlyDictionary<(string Fc,int Number),string>? recipients=null)
    {
        List<Slot> result=[];
        var remaining=new Dictionary<string,Dictionary<uint,int>>();
        foreach(var fc in companies.Where(c=>c.Id.Length>0 && c.Id!="0").DistinctBy(c=>c.Id)){
            // Each carried part, credit and equipped bridge is assigned at most once.
            var donors=new Queue<Boat>(fc.Donors.DistinctBy(b=>b.Name).OrderByDescending(b=>b.Compatible).ThenBy(b=>b.Away));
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
                    bool upgrade=donor!=null && Held(Shark)==0 &&
                        (Held(Unkiu)>0 || preferUpgrade && donor.Compatible);
                    uint[] required=[Hull,Stern,Bow,upgrade?Unkiu:Shark];
                    return new(fc.Id,fc.Name,slot,bag,upgrade?donor:null,
                        required.Where(id=>Held(id)==0).ToArray(),Math.Max(0,cost-Held(Credit)));
                }
                // Make the choice before allocating any stock or equipped bridge.
                // A missing explicit recipient must never revert to another FC member.
                var candidates=members;
                if(recipients!=null && recipients.TryGetValue((fc.Id,slot),out var ownerId))
                    candidates=members.Where(b=>ownerId.Length>0 && b.Owner==ownerId).ToArray();
                var chosen=candidates.Select(Offer).OrderByDescending(x=>x.Supplied)
                    .ThenBy(x=>x.Missing.Length).ThenByDescending(x=>x.Known)
                    .ThenByDescending(x=>x.Holder!.Registration).ThenBy(x=>x.CreditsMissing)
                    .ThenByDescending(x=>x.Holder!.Live).FirstOrDefault()??Offer(null);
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
