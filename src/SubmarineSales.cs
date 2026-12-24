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
    internal sealed record Page(Owner Owner,string Key,string Name,DateTimeOffset At,bool Known)
    {
        // Only keys accepted by Relevant reach this point. Crystals are separate
        // from the four bag pages or five company chest tabs.
        internal int Number=>Key=="bag:all"?-1:Key=="bag:2001" || Key.EndsWith(":22001",StringComparison.Ordinal) ? 0 :
            Owner.Chest?int.Parse(Key.AsSpan(Key.LastIndexOf(':')+1))-19999:int.Parse(Key.AsSpan(4))+1;
        internal string ShortName=>Number==-1?"Bags":Number==0?"Crystals":(Owner.Chest?"Tab ":"Bag ")+Number;
    }
    internal sealed record Holding(Page Page,Item Item,bool Hq,long Quantity,long Tradable,StoragePosition[]? Positions=null);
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
                // Quantity is already the sum of the slots. Positions only explain
                // that total and must never be added again as separate holdings.
                var positions=s.Positions is {Length:>0} slots && slots.All(p=>p.Quantity>0) &&
                    slots.Sum(p=>(long)p.Quantity)==s.Quantity ? slots : null;
                rows.Add(new(page,item,s.Hq,s.Quantity,tradable,positions));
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

    internal sealed record Coverage(Owner Owner,Page[] Pages,int[] Missing)
    {
        internal int Expected=>Owner.Chest?5:4;
        internal int Seen=>Expected-Missing.Length;
        internal bool Partial=>Missing.Length!=0 || Pages.Any(p=>!p.Known);
        internal string Count=>$"{Seen}/{Expected}";
    }

    internal sealed record StockTotals(long Units,long Pieces,double Jewelry,double Bags,double Chests,double Best)
    {
        internal double Npc=>Bags+Chests;
        internal static StockTotals Sum(Sale[] rows)
        {
            long units=0,pieces=0;
            double jewelry=0,bags=0,chests=0,best=0;
            foreach(var row in rows){
                units+=row.Stock.Quantity;
                best+=row.Best;
                if(row.Stock.Page.Owner.Chest)chests+=row.Npc;else bags+=row.Npc;
                if(row.Stock.Item.Salvage){pieces+=row.Stock.Quantity;jewelry+=row.Npc;}
            }
            return new(units,pieces,jewelry,bags,chests,best);
        }
    }

    internal enum Order { Value, Npc, Units, Name, Jewelry, World, Person, Account, Bags, Chests, Locations, Pages }
    internal sealed record Group(string Key,string Name,Sale[] Rows,StockTotals Total,Coverage? Location,int Locations)
    {
        internal object By(Order order)=>order switch {
            Order.Name=>Name,Order.Npc=>Total.Npc,Order.Units=>Total.Units,Order.Jewelry=>Total.Jewelry,
            Order.World=>Location?.Owner.World??"",Order.Person=>Location?.Owner.Person??"",
            Order.Account=>Location?.Owner.Account??"",Order.Bags=>Total.Bags,Order.Chests=>Total.Chests,
            Order.Locations=>Locations,Order.Pages=>Location==null?0d:(double)Location.Seen/Location.Expected,
            _=>Total.Best
        };
    }

    internal sealed record Selection(Group[] Locations,Group[] Items,Coverage[] Coverage,StockTotals Total,
        (string World,uint Item)[] Markets,int Unpriced,bool Partial);

    internal static Selection Select(Stock stock,Sale[] sales,int source,int kind,string person,string world,
        string owner,string query,Order order,bool descending)
    {
        var pages=stock.Pages.ToLookup(p=>p.Owner.Id);
        var coverage=stock.Owners.Where(o=>(source==0 || o.Chest==(source==2)) &&
            (world=="" || o.World==world) && (person=="" || o.Person==person) && (owner=="" || o.Id==owner))
            .Select(o=>{
                var seen=pages[o.Id].OrderBy(p=>p.Number).ToArray();
                var missing=Enumerable.Range(1,o.Chest?5:4).Except(seen.Where(p=>p.Known).Select(p=>p.Number)).ToArray();
                return new Coverage(o,seen,missing);
            }).OrderByDescending(c=>c.Partial).ThenBy(c=>c.Owner.Label).ToArray();
        var byOwner=coverage.ToDictionary(c=>c.Owner.Id);
        query=query.Trim();
        var rows=sales.Where(s=>byOwner.ContainsKey(s.Stock.Page.Owner.Id) &&
            (kind==0 || kind==1 && s.Stock.Item.Salvage || kind==2 && s.Stock.Tradable>0 || kind==3 && s.BoardUnits>0) &&
            (query=="" || s.Stock.Item.Name.Contains(query,StringComparison.OrdinalIgnoreCase) ||
                s.Stock.Item.Id.ToString()==query || s.Stock.Page.Owner.Label.Contains(query,StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        Group Build(string key,string name,IEnumerable<Sale> group,Coverage? location){
            var lines=group.OrderByDescending(s=>s.Best).ThenBy(s=>s.Stock.Item.Name).ThenBy(s=>s.Stock.Page.Number).ToArray();
            return new(key,name,lines,StockTotals.Sum(lines),location,
                location!=null?1:lines.Select(s=>s.Stock.Page.Owner.Id).Distinct().Count());
        }
        Group[] Sort(IEnumerable<Group> groups)=>(descending?groups.OrderByDescending(g=>g.By(order)):groups.OrderBy(g=>g.By(order)))
            .ThenBy(g=>g.Name).ThenBy(g=>g.Key).ToArray();
        var locations=Sort(rows.GroupBy(s=>s.Stock.Page.Owner).Select(g=>Build(g.Key.Id,g.Key.Name,g,byOwner[g.Key.Id])));
        var items=Sort(rows.GroupBy(s=>s.Stock.Item).Select(g=>Build("item:"+g.Key.Id,g.Key.Name,g,null)));
        var markets=rows.Where(s=>s.Stock.Tradable>0).Select(s=>(s.Stock.Page.Owner.World,s.Stock.Item.Id)).Distinct().ToArray();
        var unpriced=rows.Where(s=>s.Missing).Select(s=>(s.Stock.Page.Owner.World,s.Stock.Item.Id)).Distinct().Count();
        return new(locations,items,coverage,StockTotals.Sum(rows),markets,unpriced,
            stock.Partial || stock.Owners.Length==0 || coverage.Any(c=>c.Partial));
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
