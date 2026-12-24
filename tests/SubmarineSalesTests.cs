using System.Net;
using System.Runtime.CompilerServices;
using EquinoxCompanion;
using S=EquinoxCompanion.SubmarineSales;
using F=EquinoxCompanion.SubmarineForecast;
using L=EquinoxCompanion.SubmarineLedger;

internal static class SubmarineSalesTests
{
    private static void Check(bool condition,string label)
    {
        if(!condition)throw new Exception("Submarine sales · "+label);
    }

    [ModuleInitializer]
    internal static void Run()
    {
        var now=DateTimeOffset.UtcNow;
        var c1=new SharedCharacter("a","First","Alpha","DC","EU","Main",[],FcId:"42",FcMaster:true,ContentId:"101");
        var c2=c1 with{Id="b",Name="Second",ContentId="102",FcMaster=false};
        var c3=c1 with{Id="c",Name="Third",ContentId="103",World="Beta",FcId="52"};
        var roster=new SharedRoster(1,now,[new("1","Sir",[c1,c2]),new("2","Goddess",[c3])],
            Voyages:[new("42","The Fleet",now,[])],ItemLocations:[
                new("a","First","bag:0","Inventory 1",now,[22507],[new(22507,2,false,"Necklace")]),
                new("a","First","bag:1","Inventory 2",now,[22507],[new(22507,8,false,"Necklace")]),
                new("a","First","bag:2","Inventory 3",now,[22507]),
                new("a","First","fc:42:20000","Chest 1",now,[22507],[new(22507,5,false,"Necklace")]),
                new("fc:42","Company","fc:42:20000","Chest 1",now,[22507],[new(22507,5,false,"Necklace")]),
                new("fc:42","Company","fc:42:20001","Chest 2",now,[12],[new(12,14,false,"Lamp")]),
                new("c","Third","bag:0","Inventory 1",now,[12],[new(12,3,true,"Lamp",Bound:true)]),
                new("a","First","retainer:42:12002","For sale",now,[12],[new(12,500,false,"Lamp")])
            ]);
        var items=new Dictionary<uint,S.Item>{{22507,new(22507,"Necklace",34500,false)},{12,new(12,"Lamp",10,true)}};
        SyncEvent Event(string who,string key,int seconds,int qty)=>new(Guid.NewGuid().ToString(),"storage.observed",now.AddSeconds(seconds),
            new(who,"Character",1,1,"Alpha"),null,Storage:new(key,"Page",qty>0?[22507u]:[],qty>0?[new(22507,qty,false,"Necklace")]:[]));
        SyncEvent[] history=[
            Event("101","bag:0",-5,500),Event("101","bag:1",3,0),Event("102","bag:0",2,3),
            Event("102","fc:42:20000",2,6),Event("101","fc:42:20000",1,7),
            Event("103","fc:42:20000",3,90),Event("999","bag:0",3,200),Event("101","bag:4000",3,400)];
        var stock=S.Read(roster,history,items);
        CheckVoyageHistory(roster,stock,items,now);
        Check(stock.Rows.Count(x=>x.Item.Salvage)==3 && stock.Rows.Where(x=>x.Item.Salvage).Sum(x=>x.Quantity)==11,
            "latest non-overlapping bags and a single canonical shared chest");
        Check(stock.Rows.Single(x=>x.Page.Owner.Chest && x.Item.Salvage).Quantity==6 &&
            stock.Pages.Count(x=>!x.Known)==1,"missing counts stay unknown and older pages never overwrite a newer observation");
        Check(stock.Rows.Where(x=>x.Page.Owner.Id=="a").Sum(x=>x.Quantity)==2 &&
            stock.Rows.Where(x=>x.Page.Owner.Id=="b").Sum(x=>x.Quantity)==3,"new empty page clears prior inventory");
        Check(stock.Supply().Count==1 && stock.Supply()[("Alpha",12)]==14,"no bound items, retainer listings or other markets in availability");
        var cost=new S.Costs(3,4,4,5,100);
        var quote=new MarketSearch.LootPrices(12,100,5,null,"Alpha",now){WeeklyUnits=35};
        var held=stock.Rows.Single(x=>x.Page.Owner.Chest && x.Item.Id==12);
        Check(S.Value(held,quote,cost).Best==1330 && S.Value(held,null,cost).Best==140,"use one destination after fee, vendor on missing price");
        Check(S.Value(held,quote with{Median=10},cost).Best==140 &&
            S.Value(held,quote with{Sales=0,Asking=1234},cost).BoardUnits==0,"do not confuse asks with realized prices");
        Check(S.Value(held with{Quantity=1000000,Tradable=1000000},quote with{Median=2000000},cost).Best==1900000000000d,
            "large combined amounts do not overflow");

        // A second FC member saw the same tab. The three positions explain one
        // quantity, and a different tab with the same item also counts once.
        var chest=Event("101","fc:42:20002",6,225) with {
            Storage=new("fc:42:20002","Chest 3",[22507],[new(22507,225,false,"Necklace",
                [new(1,99),new(2,99),new(3,27)])])
        };
        var packed=S.Read(roster,[..history,chest,chest with {Actor=history[2].Actor}],items);
        var valued=packed.Rows.Select(h=>S.Value(h,h.Item.Id==12?quote:null,cost)).ToArray();
        S.Selection Filter(int source=0,int kind=0,string person="",string world="",string owner="",string query="",
            S.Order order=S.Order.Value,bool desc=true)=>S.Select(packed,valued,source,kind,person,world,owner,query,order,desc);
        var summary=Filter();
        var company=summary.Locations.Single(l=>l.Key=="fc:42");
        var necklaces=summary.Items.Single(g=>g.Name=="Necklace");
        Check(summary.Total.Pieces==236 && summary.Total.Jewelry==236*34500 &&
            summary.Total.Npc==236*34500+170 && summary.Total.Best==236*34500+1360 &&
            summary.Total.Bags==5*34500+30 && summary.Total.Chests==231*34500+140 &&
            summary.Items.Sum(g=>g.Total.Npc)==summary.Locations.Sum(g=>g.Total.Npc),"jewelry is a subtotal of bag and chest NPC gil");
        Check(company.Total.Pieces==231 && necklaces.Locations==3 &&
            company.Rows.Single(s=>s.Stock.Page.Number==3).Stock.Positions!.Select(p=>p.Quantity).SequenceEqual([99,99,27]),
            "duplicate observers, repeated jewelry and full slot counts");
        Check(company.Location!.Count=="3/5" && company.Location.Missing.SequenceEqual([4,5]) &&
            summary.Coverage.Single(c=>c.Owner.Id=="a").Missing.SequenceEqual([3,4]) &&
            summary.Coverage.Single(c=>c.Owner.Id=="c").Pages.Single().ShortName=="Bag 1" && summary.Partial,
            "missing and unquantified pages are explicit, empty pages are seen");
        Check(Filter(2,1,"Sir","Alpha","fc:42"," 22507 ").Total.Units==231 &&
            Filter(1,1,query:"second").Total.Pieces==3 && Filter(kind:3).Total.Units==14 &&
            Filter(world:"Beta",kind:2).Items.Length==0 && Filter(query:"fleet").Locations.Single().Key=="fc:42",
            "stock filters scope locations, units and jewelry together");
        Check(Filter(order:S.Order.Name,desc:false).Items.First().Name=="Lamp" &&
            Filter(order:S.Order.Jewelry).Locations.First().Key==company.Key && summary.Markets.Length==1 && summary.Unpriced==0,
            "stock table sorting and distinct market pairs");

        var drops=F.Observations([12],10,[5],[10],[new(1,new(){{12,4}}),new(1,new(){{22507,2}})],items);
        Check(drops[0].Personal.Frequency==.5 && drops[0].Personal.PerHit==4 && drops[0].Personal.Yield==2 &&
            drops[0].Community.Yield==1 && drops[0].Community.PerHit==2,"per-return probability, conditional stack and expected quantities");
        var port=new F.Stop(0,0,"Port",0,0,0,0,new(0,0,0),[],[]);
        var stop=new F.Stop(1,0,"Sector A",77,2,0,59,new(0,0,0),[80,115,120,160,90],drops);
        var boat=new F.Boat("42/sub","Boat","42","Alpha",77,[31,24,25,34],191,61,124,170,155,0,1,0,[1,1,1,1],[1],[1]);
        var plan=new F.Plan("Draft",[1]);
        var inputs=new F.Inputs(items,new(){{0,port},{1,stop}},[boat,boat with{Key="42/second"}],boat,[],plan,new(),
            new(){{("Alpha",12),quote}},cost,false,true);
        var report=F.Calculate(inputs,stock);
        var sale=report.Preview.First();
        Check(report.Supply.Covered==2 && report.Supply.Get("Alpha",12).DailyFleet==4 &&
            report.Supply.Get("Beta",12).Price==null,"per-world fleet income and no price bleed");
        Check(report.Supply.Get("Alpha",12).OpenUnits(cost,2)==1 && sale.Limited==1 &&
            sale.Npc==20 && sale.Board==100 && sale.Fallback==10 && sale.Fees==5 && sale.Fuel==12 &&
            sale.Kits==2 && sale.Repair==8 && sale.Net==85,"one week of backlog, remove self, cap by units, vendor overflow, apply fees and wear");
        Check(F.Calculate(inputs with{Cost=cost with{Kit=-1}},stock).Preview.First().Net==null,
            "unpriced repair expense cannot appear as zero");
        Check(F.Calculate(inputs with{Prices=new()},stock).Preview.First().Board==0 &&
            F.Calculate(inputs with{Cost=cost with{Share=10}},stock).Preview.First().Board==0,"unknown or saturated market uses vendors");
        Check(F.Calculate(inputs with{Personal=true},stock).Preview.First().Trip.Units[12]==2,"personal source uses actual yields");
        foreach(var blocked in new[]{boat with{Range=58},boat with{Rank=76},boat with{Unlocked=[]},boat with{Surveillance=114},
                boat with{Retrieval=159},boat with{Favor=89}})
            Check(F.Evaluate(inputs,blocked,plan,true,out _)==null,"all rank, range, access and stat gates");
        Check(F.Evaluate(inputs with{Strict=false},boat with{Retrieval=150},plan,true,out _)?.LowRetrieval==1,
            "optional lower retrieval is clearly marked");
        var actual=F.Leg(new(483,927,0),new(630,490,500),14,191);
        var second=F.Leg(new(630,490,500),new(900,600,600),12,191);
        Check(actual.Distance+second.Distance==59 &&
            (43200+actual.Seconds+second.Seconds+(int)(660*4200d/191)+(int)(480*4200d/191))/60==1344,"planner OJ timing");
        CheckPrices().GetAwaiter().GetResult();
    }

    private sealed class MarketFixture : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            var ts=DateTimeOffset.UtcNow.AddHours(-5).ToUnixTimeSeconds();
            var json=$$"""
                {"worldID":42,"itemID":12,"listings":[],"recentHistory":[
                  {"timestamp":{{ts}},"pricePerUnit":80,"quantity":9},
                  {"timestamp":{{ts}},"pricePerUnit":120,"quantity":5},
                  {"timestamp":{{ts}},"onMannequin":true,"pricePerUnit":200,"quantity":10},
                  {"timestamp":2,"pricePerUnit":300,"quantity":100}]}
                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(json)});
        }
    }
    private static void CheckVoyageHistory(SharedRoster roster,S.Stock stock,Dictionary<uint,S.Item> items,DateTimeOffset now)
    {
        var data=new Configuration();
        var previous=$"42/32/One/Two/{now.ToUnixTimeSeconds()-3600}";
        VoyageLootReport report=new(previous,[new(10,new(){{12,2}}),new(15,new(){{12,3},{22507,1}})]);
        data.VoyageLootReports.AddRange([report,report,new("bad",report.Stops)]);
        Check(L.Import(data,now) && !L.Import(data,now) && data.VoyageHauls.Count==1 &&
            data.VoyageHauls[0].Items[12]==5 && data.VoyageHauls[0].Historical,"import older reports once, including all stops");
        Check(L.Stored(stock,roster,data.VoyageStock).Rows.Length==0,"matching IDs alone never count as stored voyage loot");
        string receipt=$"42/33/First sub/{now.ToUnixTimeSeconds()}";
        Check(!L.Collect(data,receipt,"101",now,[]) && L.Collect(data,receipt,"101",now,[(22507,1,1)]) &&
            !L.Collect(data,receipt,"101",now,[(22507,1,1)]),"count observed gains once, not attempts or repeat reports");
        S.Holding[] Held()=>L.Stored(stock,roster,data.VoyageStock).Rows;
        Check(Held().Length==1 && Held()[0].Page.Owner.Id=="a" && Held()[0].Quantity==1 && Held()[0].Positions==null,
            "exclude the original stack, other character and chest even with matching IDs");
        string bags=L.Bags("101"),chest=L.Place(20000,"101","42");
        Check(L.Transfer(data,bags,chest,22507,1,1,6) && Held().Single().Page.Owner.Chest && Held().Single().Quantity==1 &&
            data.VoyageHauls.Count==2,"a verified deposit moves one credit without creating another voyage");
        Check(!L.Transfer(data,bags,chest,22507,1,0,7) && !L.Transfer(data,chest,chest,22507,1,5,6),
            "unrelated and same-tab moves do not credit stock");
        var snapshot=data.Snapshot();
        Check(L.Transfer(data,chest,bags,22507,1,5,2) && !Held().Single().Page.Owner.Chest &&
            snapshot.VoyageStock[chest][22507].Quantity==1,"withdrawal moves one credit and cannot mutate a pending save");
        Check(L.Reconcile(data,bags,new Dictionary<uint,int>{{22507,1}}) && Held().Length==0 &&
            !L.Reconcile(data,bags,new Dictionary<uint,int>{{22507,50}}),"depleted balances never regrow from purchases");
        Check(L.Collect(data,$"52/34/Second sub/{now.ToUnixTimeSeconds()}","103",now,[(L.Hq+12,1,2)]) &&
            Held().Single().Hq && Held().Single().Quantity==2 && Held().Single().Tradable==0,
            "NQ, HQ, ownership and trade rights remain separate");
        var today=DateOnly.FromDateTime(now.LocalDateTime);
        var history=L.Read(data.VoyageHauls.ToArray(),roster,stock.Owners,items,today);
        var sums=L.Sum(history);
        Check(sums.Trips==3 && sums.Historical==1 && sums.Units==9 && sums.Npc==69070 && sums.Jewelry==69000 &&
            history.Single(h=>h.Historical).Sub=="One/Two" && history.Single(h=>h.Fc=="52").Person=="Goddess",
            "historical value remains after sales and transfers, with FC attribution");
        Check(L.Collect(data,previous,"101",now,[(22507,0,1)]) && data.VoyageHauls.Count==3 &&
            data.VoyageHauls.All(h=>!h.Historical),"a confirmed receipt replaces an unverified report");
        var jan=new DateOnly(2027,1,1);
        var week=L.Window(jan,1,0);
        Check(week.From==new DateOnly(2026,12,28) && week.Until==new DateOnly(2027,1,4) &&
            week.Contains(jan) && !week.Contains(week.Until) && L.Window(jan,1,-1).Until==week.From,
            "local calendar weeks start Monday, including across years");
        Check(L.Window(jan,0,-1).From==new DateOnly(2026,12,31) &&
            L.Window(new DateOnly(2024,3,31),2,-1).Contains(new DateOnly(2024,2,29)) &&
            L.Window(jan,2,-1).Until==jan,"local days, leap months and midnight boundaries");
    }

    private static async Task CheckPrices()
    {
        using var search=new MarketSearch(new MarketFixture());
        var world=await search.ReadLootPrices(["42"],[12],CancellationToken.None,100);
        var price=world.Prices.Single();
        Check(price.WeeklyUnits==14 && price.Sales==2 && price.Median==100 && !price.Capped,
            "separate world sales and units, discard old and mannequin sales");
        var mixed=await search.ReadLootPrices(["Europe"],[12],CancellationToken.None);
        Check(mixed.Prices.Single().WeeklyUnits==null,"regional samples never set world demand");
        Check((await search.ReadLootPrices(["43"],[12],CancellationToken.None)).Prices.Length==0,"reject a wrong world");
    }
}
