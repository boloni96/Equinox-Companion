namespace EquinoxCompanion;

// One inventory page per character, one chest tab per company. These are current
// snapshots, never summed event deltas or lifetime voyage receipts.
internal static class SubmarineSales
{
    internal sealed record Item(uint Id,string Name,long Vendor,bool Market)
    {
        internal bool Salvage=>Id is >=22500 and <=22507;
    }
    internal sealed record Owner(string Id,string Name,string World,string Person,string Account,string Fc,bool Chest)
    {
        internal string Label=>Name+(World.Length==0?"":" · "+World)+(Person.Length>0?" · "+Person:"")+
            (Account.Length>0?" / "+Account:"");
    }
    internal sealed record Page(Owner Owner,string Key,string Name,DateTimeOffset At,bool Known);
    internal sealed record Holding(Page Page,Item Item,bool Hq,long Quantity,long Tradable);
    internal sealed record Stock(Owner[] Owners,Page[] Pages,Holding[] Rows,bool Partial)
    {
        internal Dictionary<(string World,uint Id),long> Supply()=>Rows.Where(x=>x.Tradable>0)
            .GroupBy(x=>(x.Page.Owner.World,x.Item.Id)).ToDictionary(g=>g.Key,g=>g.Sum(x=>x.Tradable));
    }

    internal static bool Relevant(string key)=>key is "bag:0" or "bag:1" or "bag:2" or "bag:3" or "bag:2001" ||
        key.StartsWith("fc:",StringComparison.Ordinal) && key.Split(':') is ["fc",var fc,"20000" or "20001" or "20002" or "20003" or "20004" or "22001"] &&
        ulong.TryParse(fc,out var id) && id!=0;

    internal static Stock Read(SharedRoster? roster,SyncEvent[] events,IReadOnlyDictionary<uint,Item> catalog)
    {
        var owners=new Dictionary<string,Owner>();
        var local=new Dictionary<string,string>();
        var accounts=(roster?.People??[]).SelectMany(p=>p.Characters.Select(c=>(Person:p.Name,C:c))).ToArray();
        foreach(var (person,c) in accounts){
            var fc=c.FcMember!=false && c.FcId!="0"?c.FcId:"";
            owners[c.Id]=new(c.Id,c.Name,c.World,person,c.Account,fc,false);
            if(c.ContentId.Length>0 && c.ContentId!="0")local.TryAdd(c.ContentId,c.Id);
        }
        var companies=(roster?.Voyages??[]).GroupBy(v=>v.FcId).ToDictionary(g=>g.Key,g=>g.MaxBy(v=>v.At)!.FcName);
        foreach(var group in owners.Values.Where(o=>o.Fc.Length>0).ToArray().GroupBy(o=>o.Fc)){
            var id="fc:"+group.Key;
            var first=group.First();
            var master=accounts.FirstOrDefault(x=>x.C.FcMaster && x.C.FcMember!=false && x.C.FcId==group.Key);
            var name=companies.GetValueOrDefault(group.Key);
            if(string.IsNullOrWhiteSpace(name))name=accounts.SelectMany(x=>x.C.Houses)
                .FirstOrDefault(h=>h.FcId==group.Key && h.FcName.Length>0)?.FcName;
            owners[id]=new(id,"FC · "+(string.IsNullOrWhiteSpace(name)?group.Key:name),first.World,
                master.Person??"",master.C?.Account??"",group.Key,true);
        }
        var pages=new Dictionary<(string Owner,string Key),SharedItemLocation>();
        bool incomplete=roster?.ItemLocationsTruncated==true;
        void Merge(SharedItemLocation source){
            if(!Relevant(source.Key))return;
            var owner=source.Key.StartsWith("fc:")?"fc:"+source.Key.Split(':')[1]:source.OwnerId;
            if(!owners.ContainsKey(owner)){
                if(owner.StartsWith("fc:")){
                    var fc=owner[3..];
                    var label=companies.GetValueOrDefault(fc);
                    owners[owner]=new(owner,"FC · "+(string.IsNullOrWhiteSpace(label)?fc:label),"","","",fc,true);
                }else{incomplete=true;return;}
            }
            var key=(owner,source.Key);
            if(pages.TryGetValue(key,out var previous) && (previous.At>source.At ||
                previous.At==source.At && previous.Stacks!=null && source.Stacks==null))return;
            pages[key]=source;
        }
        foreach(var location in roster?.ItemLocations??[])Merge(location);
        foreach(var e in events){
            if(e.Kind!="storage.observed" || e.Storage is not {} s || !Relevant(s.Key))continue;
            if(!local.TryGetValue(e.Actor.ContentId,out var owner)){
                // When paired, do not leak historical observations from a different roster.
                if(roster!=null)continue;
                owner="local:"+e.Actor.ContentId;
                owners[owner]=new(owner,e.Actor.Name,e.Actor.HomeWorldName??"","","","",false);
            }
            if(s.Key.StartsWith("fc:") && roster!=null && owners[owner].Fc!=s.Key.Split(':')[1])continue;
            Merge(new(owner,e.Actor.Name,s.Key,s.Name,e.At,s.Items,s.Stacks));
        }

        var rows=new List<Holding>();
        var seen=new List<Page>();
        foreach(var (key,loc) in pages){
            var owner=owners[key.Owner];
            bool known=loc.Items.All(id=>!catalog.ContainsKey(id) || loc.Stacks?.Any(s=>s.ItemId==id && s.Quantity>0)==true);
            var page=new Page(owner,key.Key,loc.Name,loc.At,known);
            seen.Add(page);
            foreach(var s in loc.Stacks??[]){
                if(s.Quantity<=0 || !catalog.TryGetValue(s.ItemId,out var item))continue;
                long tradable=0;
                if(item.Market && s.Bound!=true && s.Tradable!=false){
                    tradable=s.Positions is {Length:>0}
                        ?Math.Clamp(s.Positions.Where(p=>p.Bound!=true && p.Tradable!=false).Sum(p=>(long)p.Quantity),0,s.Quantity)
                        :s.Quantity;
                }
                rows.Add(new(page,item,s.Hq,s.Quantity,tradable));
            }
        }
        return new(owners.Values.OrderBy(o=>o.Chest).ThenBy(o=>o.Label).ToArray(),seen.ToArray(),rows.ToArray(),incomplete);
    }

    internal sealed record Costs(int Tank,int Kit,int Interval,int Fee,int Share)
    {
        internal double AfterFee(long median)=>median*(100-Math.Clamp(Fee,0,100))/100d;
        internal double Capacity(long sold)=>sold*Math.Clamp(Share,1,100)/700d;
    }
    internal sealed record Sale(Holding Stock,MarketSearch.LootPrices? Price,double Npc,double BoardGross,double Best,long BoardUnits)
    {
        internal bool Missing=>Stock.Tradable>0 && Price is not {Sales:>0,Median:>0};
    }
    internal static Sale Value(Holding h,MarketSearch.LootPrices? price,Costs costs)
    {
        double vendor=(double)h.Item.Vendor*h.Quantity;
        var net=price is {Sales:>0,Median:>0}?costs.AfterFee(price.Median):0;
        long units=net>h.Item.Vendor?h.Tradable:0;
        return new(h,price,vendor,(double)units*(price?.Median??0),vendor+units*(net-h.Item.Vendor),units);
    }
    internal sealed record Demand(long Held,double DailyFleet,MarketSearch.LootPrices? Price)
    {
        internal double? SoldPerDay=>Price?.WeeklyUnits/7d;
        internal double? Days=>SoldPerDay is >0?Held/SoldPerDay:null;
        // A seven-day stock clearance allowance, then competing vessels. Never
        // assume each submarine has the whole world's demand available to it.
        internal double OpenUnits(Costs costs,double ownDaily=0)=>Price?.WeeklyUnits is long units?
            Math.Max(0,costs.Capacity(units)-Held/7d-Math.Max(0,DailyFleet-ownDaily)):0;
    }
}
