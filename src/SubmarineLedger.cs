using S=EquinoxCompanion.SubmarineSales;

namespace EquinoxCompanion;

// A haul is a historical result. Stock is the portion still attributable to
// that source. Neither a catalogue match nor a transfer can create a haul.
internal static class SubmarineLedger
{
    internal const uint Hq=1_000_000;
    internal static string Bags(string owner)=>"bag:"+owner;
    internal static string Place(uint container,string actor,string fc)=>
        container<10000?Bags(actor):$"fc:{fc}:{container}";

    internal static (string Fc,string Vessel,long Returned)? Parse(string receipt)
    {
        var pieces=receipt.Split('/');
        if(pieces.Length<4 || !ulong.TryParse(pieces[0],out var fc) || fc==0 ||
            !uint.TryParse(pieces[1],out var registration) || registration==0 ||
            !long.TryParse(pieces[^1],out var returned) || returned is <=0 or >253402300799)return null;
        return (pieces[0],string.Join("/",pieces[2..^1]),returned);
    }

    // Earlier builds captured the report before clicking Collect. Import those
    // reports once as history only. Never infer an FC chest balance from them.
    internal static bool Import(Configuration c,DateTimeOffset now)
    {
        if(c.VoyageTrackingStart!=default)return false;
        c.VoyageTrackingStart=now;
        var seen=c.VoyageHauls.Select(h=>h.Receipt).ToHashSet();
        foreach(var r in c.VoyageLootReports){
            if(Parse(r.Receipt) is not {} id || !seen.Add(r.Receipt))continue;
            var at=DateTimeOffset.FromUnixTimeSeconds(id.Returned);
            if(at>now || at<now.AddDays(-180))continue;
            var items=r.Stops.SelectMany(s=>s.Items).Where(x=>x.Key>0 && x.Value>0)
                .GroupBy(x=>x.Key%Hq).ToDictionary(g=>g.Key,g=>g.Sum(x=>x.Value));
            if(items.Count>0)c.VoyageHauls.Add(new(r.Receipt,at,"",items,true));
        }
        // Legacy bag balances already come from observed collection gains.
        // If a character changed FC, never sum overlapping quality balances.
        foreach(var (source,balances) in c.VoyageBagRewards){
            var owner=source.Split('/')[0];
            if(!ulong.TryParse(owner,out var actor) || actor==0)continue;
            if(!c.VoyageStock.TryGetValue(Bags(owner),out var stock))c.VoyageStock[Bags(owner)]=stock=[];
            foreach(var (key,value) in balances)
                if(value.Quantity>0 && value.Floor>=0 && !stock.ContainsKey(key))stock[key]=value;
        }
        return true;
    }

    private static void Set(Configuration c,string location,uint key,int held,int quantity)
    {
        if(quantity<=0){
            if(c.VoyageStock.TryGetValue(location,out var old) && old.Remove(key) && old.Count==0)
                c.VoyageStock.Remove(location);
            return;
        }
        if(!c.VoyageStock.TryGetValue(location,out var stock))c.VoyageStock[location]=stock=[];
        stock[key]=new(held-quantity,quantity);
    }

    private static int Available(Configuration c,string location,uint key,int held)=>
        c.VoyageStock.GetValueOrDefault(location)?.GetValueOrDefault(key)?.Available(held)??0;

    internal static bool Collect(Configuration c,string receipt,string actor,DateTimeOffset at,
        IReadOnlyList<(uint Key,int Before,int Gain)> gains)
    {
        if(Parse(receipt)==null || gains.Count==0)return false;
        int previous=c.VoyageHauls.FindLastIndex(h=>h.Receipt==receipt);
        if(previous>=0 && !c.VoyageHauls[previous].Historical)return false;
        var items=new Dictionary<uint,int>();
        var bags=Bags(actor);
        foreach(var (key,before,gain) in gains){
            uint id=key%Hq;
            if(id==0 || gain<=0 || before<0)continue;
            Set(c,bags,key,before+gain,Available(c,bags,key,before)+gain);
            items[id]=items.GetValueOrDefault(id)+gain;
        }
        if(items.Count==0)return false;
        if(previous>=0)c.VoyageHauls.RemoveAt(previous);
        var oldest=at.AddDays(-180);
        c.VoyageHauls.RemoveAll(h=>h.At<oldest);
        c.VoyageHauls.Add(new(receipt,at,actor,items));
        return true;
    }

    // Both locations must be read after the transfer has been confirmed.
    internal static bool Transfer(Configuration c,string source,string destination,uint key,
        int quantity,int sourceAfter,int destinationAfter)
    {
        if(source==destination || quantity<=0 || sourceAfter<0 || destinationAfter<quantity)return false;
        int available=Available(c,source,key,sourceAfter+quantity);
        int moved=Math.Min(quantity,available);
        if(moved==0)return false;
        int retained=Available(c,destination,key,destinationAfter-quantity);
        Set(c,source,key,sourceAfter,available-moved);
        Set(c,destination,key,destinationAfter,retained+moved);
        return true;
    }

    // An observed loss can retire credits. An unrelated increase can only
    // raise the non-voyage floor, never restore credits that have been spent.
    internal static bool Reconcile(Configuration c,string location,IReadOnlyDictionary<uint,int> held)
    {
        if(!c.VoyageStock.TryGetValue(location,out var stock))return false;
        bool changed=false;
        foreach(var (key,balance) in stock.ToArray()){
            int count=held.GetValueOrDefault(key);
            if(count==balance.Floor+balance.Quantity)continue;
            Set(c,location,key,count,balance.Available(count));
            changed=true;
        }
        return changed;
    }

    internal static S.Stock Stored(S.Stock raw,SharedRoster? roster,Dictionary<string,Dictionary<uint,VoyageBagReward>> credits)
    {
        var people=(roster?.People??[]).SelectMany(p=>p.Characters).GroupBy(c=>c.Id)
            .ToDictionary(g=>g.Key,g=>g.First().ContentId);
        string Location(S.Page p)=>p.Owner.Chest?p.Key:Bags(p.Owner.Id.StartsWith("local:")?
            p.Owner.Id[6..]:people.GetValueOrDefault(p.Owner.Id,""));
        var rows=new List<S.Holding>();
        foreach(var group in raw.Rows.GroupBy(h=>(Place:Location(h.Page),Key:h.Item.Id+(h.Hq?Hq:0)))){
            if(credits.GetValueOrDefault(group.Key.Place)?.GetValueOrDefault(group.Key.Key) is not {} balance)continue;
            long held=group.Sum(h=>h.Quantity);
            int qty=balance.Available((int)Math.Min(int.MaxValue,held));
            if(qty<=0)continue;
            if(qty==held){rows.AddRange(group);continue;}
            // Mixed stacks cannot identify the individual slot of a reward.
            // Never assign the full stack or its sale rights to a partial credit.
            var first=group.First();
            var page=group.Count()==1?first.Page:first.Page with{Key="bag:all",At=group.Min(h=>h.Page.At)};
            long blocked=group.Sum(h=>h.Quantity-h.Tradable);
            rows.Add(first with{Page=page,Quantity=qty,Tradable=Math.Max(0,qty-blocked),Positions=null});
        }
        return raw with{Rows=rows.ToArray()};
    }

    internal readonly record struct Period(DateOnly From,DateOnly Until)
    {
        internal bool Contains(DateOnly date)=>date>=From && date<Until;
    }

    internal readonly record struct Drop(S.Item Item,int Quantity)
    {
        internal long Value=>Item.Vendor*Quantity;
    }
    internal sealed record Return(string Receipt,DateTime Local,string Fc,string Company,string World,string Person,
        string Character,string Sub,bool Historical,Drop[] Drops)
    {
        internal DateOnly Day=>DateOnly.FromDateTime(Local);
        internal string Fleet=>Company+(World==""?"":" · "+World);
        internal long Value=>Drops.Sum(d=>d.Value);
    }

    internal static Return[] Read(VoyageHaul[] hauls,SharedRoster? roster,S.Owner[] owners,
        IReadOnlyDictionary<uint,S.Item> catalog,DateOnly today)
    {
        var companies=owners.Where(o=>o.Chest).ToDictionary(o=>o.Fc);
        var known=(roster?.Voyages??[]).GroupBy(v=>v.FcId).ToDictionary(g=>g.Key,g=>g.MaxBy(v=>v.At)!.FcName);
        var people=(roster?.People??[]).SelectMany(p=>p.Characters.Select(c=>(Person:p.Name,Character:c)))
            .Where(x=>x.Character.ContentId is not ("" or "0")).GroupBy(x=>x.Character.ContentId)
            .ToDictionary(g=>g.Key,g=>g.First());
        var result=new List<Return>();
        foreach(var h in hauls.DistinctBy(h=>h.Receipt)){
            if(Parse(h.Receipt) is not {} id || DateOnly.FromDateTime(h.At.LocalDateTime)<today.AddDays(-180))continue;
            var fc=companies.GetValueOrDefault(id.Fc);
            if(roster!=null && fc==null && !known.ContainsKey(id.Fc))continue;
            var actor=people.GetValueOrDefault(h.Owner);
            string name=known.GetValueOrDefault(id.Fc)??fc?.Name.Replace("FC · ","")??"FC "+id.Fc;
            var drops=h.Items.Where(p=>p.Value>0).Select(p=>new Drop(
                catalog.GetValueOrDefault(p.Key)??new S.Item(p.Key,"Item "+p.Key,0,false),p.Value)).ToArray();
            if(drops.Length>0)result.Add(new(h.Receipt,h.At.LocalDateTime,id.Fc,name,fc?.World??actor.Character?.World??"",
                fc?.Person is {Length:>0}?fc.Person:actor.Person??"",actor.Character?.Name??"",id.Vessel,h.Historical,drops));
        }
        return result.OrderByDescending(r=>r.Local).ToArray();
    }

    internal readonly record struct Totals(int Trips,long Units,long Npc,long Jewelry,int Historical)
    {
        internal long Average=>Trips==0?0:Npc/Trips;
    }
    internal static Totals Sum(IEnumerable<Return> returns)
    {
        long units=0,npc=0,jewelry=0;
        int trips=0,older=0;
        foreach(var r in returns){
            trips++;
            if(r.Historical)older++;
            foreach(var drop in r.Drops){
                units+=drop.Quantity;
                npc+=drop.Value;
                if(drop.Item.Salvage)jewelry+=drop.Value;
            }
        }
        return new(trips,units,npc,jewelry,older);
    }
    internal static Period Window(DateOnly today,int unit,int offset)
    {
        if(unit==2){
            var month=new DateOnly(today.Year,today.Month,1).AddMonths(offset);
            return new(month,month.AddMonths(1));
        }
        if(unit==1){
            var monday=today.AddDays(-(((int)today.DayOfWeek+6)%7)+offset*7);
            return new(monday,monday.AddDays(7));
        }
        var day=today.AddDays(offset);
        return new(day,day.AddDays(1));
    }
}
