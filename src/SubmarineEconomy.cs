using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;
using F=EquinoxCompanion.SubmarineForecast;
using S=EquinoxCompanion.SubmarineSales;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private readonly Dictionary<(string World,uint Id),MarketSearch.LootPrices> voyageQuotes=[];
    private Dictionary<uint,S.Item>? voyageCatalog;
    private Dictionary<uint,F.Stop>? voyageStops;
    private string? voyageSampleKey;
    private bool profitPersonal,profitAllowLowRetrieval,profitEquipped,profitFocus;
    private string profitScope="",profitRequest="",profitBuilt="",profitError="";
    private int profitPriceRevision,profitLastRevision;
    private long profitRefresh;
    private Task<(F.Report Profit,F.Report Stored)>? profitWork;
    private F.Report? profitResult,storedResult;
    private sealed record ReturnHistory(string Stamp,Dictionary<uint,S.Item> LocalItems,
        VoyageHaul[] Hauls,Dictionary<uint,S.Item> Items);
    private ReturnHistory? returnHistory;
    private FleetView? profitFleet;
    private long profitDiscovery=-1;
    private int profitOrders;
    private int voyageStockRevision;
    private S.Costs ProfitCosts()=>new(Math.Clamp(config.VoyageTankGil,0,999999999),
        Math.Clamp(config.VoyageKitGil,-1,999999999),Math.Clamp(config.VoyageRepairInterval,1,100),
        Math.Clamp(config.VoyageSaleFee,0,100),Math.Clamp(config.VoyageMarketShare,1,100));

    private void EnsureVoyageCatalog()
    {
        LoadFleetLoot();
        lootSaleWorlds??=DataManager.GetExcelSheet<World>().Where(w=>w.IsTravelWorld())
            .Select(w=>(Id:w.RowId,Name:w.Name.ToString())).OrderBy(w=>w.Name).ToArray();
        string stamp=config.VoyageLootReports.Count+"/"+config.VoyageLootReports.LastOrDefault()?.Receipt+"/"+config.VoyageHauls.Count+"/"+config.VoyageHauls.LastOrDefault()?.Receipt;
        if(voyageCatalog!=null && voyageStops!=null && voyageSampleKey==stamp)return;
        var returns=config.VoyageLootReports.DistinctBy(x=>x.Receipt).SelectMany(x=>x.Stops).ToLookup(s=>s.Sector);
        var ids=lootItems.Select(i=>i.Id).Concat(returns.SelectMany(g=>g.SelectMany(x=>x.Items.Keys)))
            .Concat(config.VoyageHauls.SelectMany(h=>h.Items.Keys))
            .Concat(config.VoyageStock.Values.SelectMany(s=>s.Keys).Select(k=>k%RewardHqOffset)).Distinct();
        var items=DataManager.GetExcelSheet<Item>();
        var catalog=new Dictionary<uint,S.Item>();
        foreach(var id in ids)
            if(items.TryGetRow(id,out var item))
                catalog[id]=new(id,SearchItemName(id),item.PriceLow,!item.IsUntradable && item.ItemSearchCategory.RowId!=0);
        var rows=DataManager.GetExcelSheet<SubmarineExploration>().Where(r=>r.Map.RowId>0).ToArray();
        var ports=rows.Where(r=>r.StartingPoint).GroupBy(r=>r.Map.RowId).ToDictionary(g=>g.Key,g=>g.First().RowId);
        var observations=fleetLoot!.ToDictionary(s=>s.Sector);
        var stops=new Dictionary<uint,F.Stop>();
        foreach(var row in rows){
            if(!ports.TryGetValue(row.Map.RowId,out var port))continue;
            var place=observations.GetValueOrDefault(row.RowId);
            var drops=place==null?Array.Empty<F.Drop>():F.Observations(place.Items,place.Records,place.Hits,place.Quantities,
                returns[row.RowId].ToArray(),catalog);
            stops[row.RowId]=new(row.RowId,port,$"{row.Location} · {row.Destination}",row.RankReq,row.CeruleumTankReq,
                (int)row.SurveyDurationmin,row.SurveyDistance,new(row.X,row.Y,row.Z),place?.Breakpoints??[],drops);
        }
        voyageCatalog=catalog;voyageStops=stops;voyageSampleKey=stamp;
    }

    // SubmarineSales.Read uses catalog membership to select actual holdings.
    // Add peer-only item IDs to a separate valuation catalog, never that list.
    private ReturnHistory CaptureReturnHistory(string stamp,Dictionary<uint,S.Item> local)
    {
        var hauls=VisibleVoyageHauls();
        if(returnHistory is {} current && current.Stamp==stamp && ReferenceEquals(current.LocalItems,local)
            && ReferenceEquals(current.Hauls,hauls))return current;
        var prices=local;
        var items=DataManager.GetExcelSheet<Item>();
        foreach(uint id in hauls.SelectMany(h=>h.Items.Keys).Where(id=>!local.ContainsKey(id)).Distinct()){
            if(!items.TryGetRow(id,out var item))continue;
            if(ReferenceEquals(prices,local))prices=new(local);
            prices[id]=new(id,SearchItemName(id),item.PriceLow,!item.IsUntradable && item.ItemSearchCategory.RowId!=0);
        }
        return returnHistory=new(stamp,local,hauls,prices);
    }

    private HashSet<uint> ProfitUnlocks(FleetView view,string fc)
    {
        var direct=view.Index.Direct.GetValueOrDefault(fc);
        var cache=view.Index.CompanyCaches.GetValueOrDefault(fc);
        return (config.FleetUnlockedSectors.GetValueOrDefault(fc)??[]).Select(x=>(uint)x)
            .Concat((direct?.UnlockedSectors??[]).Select(x=>(uint)x))
            .Concat((direct?.Submarines??[]).SelectMany(b=>b.Route.Select(x=>(uint)x)))
            .Concat((cache?.Data.Submarines??[]).SelectMany(b=>b.Route.Select(x=>(uint)x))).Where(x=>x>0).ToHashSet();
    }

    private F.Boat? ProfitVessel(RosterSub sub,HashSet<uint> unlocked,int rank,ushort[] parts)
    {
        if(parts.Length!=4 || rank<=0 || !DataManager.GetExcelSheet<SubmarineRank>().TryGetRow((uint)rank,out var level))return null;
        int speed=level.SpeedBonus,range=level.RangeBonus,surv=level.SurveillanceBonus,retr=level.RetrievalBonus,fav=level.FavorBonus;
        int capacity=0;
        var kits=new int[4];
        var sheet=DataManager.GetExcelSheet<SubmarinePart>();
        for(int i=0;i<4;i++){
            var id=parts[i];
            if(id is 0 or >40 || (id+1)%4!=i || !sheet.TryGetRow(id,out var p) || p.Rank>rank)return null;
            capacity+=p.Components;speed+=p.Speed;range+=p.Range;
            surv+=p.Surveillance;retr+=p.Retrieval;fav+=p.Favor;kits[i]=p.RepairMaterials;
        }
        if(capacity>level.Capacity)return null;
        uint[] assigned=ResolveVoyagePlan(sub.Effective);
        if(sub.Effective=="Redeploy" || SubmarineProgression.Leveling(sub.Effective)){
            var live=(sub.Observed?.Route??[]).Where(x=>x>0).Select(x=>(uint)x).ToArray();
            var saved=(sub.Saved?.Route??[]).Where(x=>x>0).Select(x=>(uint)x).ToArray();
            assigned=sub.CachedFirst && saved.Length>0 || live.Length==0?saved:live;
        }
        return new(sub.Key,sub.Label,sub.Row.Fc,sub.Row.World,rank,parts.ToArray(),Math.Max(1,speed),range,surv,retr,fav,
            sub.Boat.Slot,sub.Boat.Registration,sub.Observed?.ReturnTime??0,kits,unlocked,assigned.ToArray());
    }

    private F.Inputs ProfitInputs(FleetView view)
    {
        EnsureVoyageCatalog();
        var vessels=new List<F.Boat>();
        F.Boat? preview=null;
        foreach(var group in RosterSubs(view).GroupBy(s=>s.Row.Fc)){
            var unlocked=ProfitUnlocks(view,group.Key);
            foreach(var sub in group){
                var actual=ProfitVessel(sub,unlocked,sub.Row.Rank,sub.Parts);
                if(actual!=null)vessels.Add(actual);
                if(sub.Row.Fc==plannerFc && sub.Row.Name==plannerVessel)
                    preview=profitEquipped?actual:ProfitVessel(sub,unlocked,plannerRank,plannerParts);
            }
        }
        var draft=planPoints.Count>0?new F.Plan("Draft",planPoints.ToArray()):null;
        var plans=PopularVoyagePlans.Select(kv=>new F.Plan(kv.Key,kv.Value.ToArray()))
            .Concat(config.VoyagePlans.Select(kv=>new F.Plan("Saved · "+kv.Key,kv.Value.ToArray()))).ToArray();
        var cutoff=DateTimeOffset.UtcNow.AddHours(-1);
        return new(voyageCatalog!,voyageStops!,vessels.ToArray(),preview,plans,draft,config.FleetWear.Snapshot(),
            voyageQuotes.Where(q=>q.Value.Checked>=cutoff).ToDictionary(q=>q.Key,q=>q.Value),ProfitCosts(),profitPersonal,!profitAllowLowRetrieval);
    }

    private F.Report? EconomyReport()
    {
        var now=Environment.TickCount64;
        if(profitScope!=config.PairingKey){
            profitScope=config.PairingKey;
            profitResult=storedResult=null;profitBuilt=profitError=profitRequest="";profitRefresh=0;
            voyageSampleKey=null;returnHistory=null;profitFleet=null;profitDiscovery=-1;
            ResetStock();stockItem=0;profitSelected="";
            haulPerson=haulWorld=haulQuery="";haulOffset=0;
            StopIncome();
            StopWorldPrices();
        }
        var view=GetFleetView();
        var today=DateOnly.FromDateTime(DateTime.Now);
        var latest=config.VoyageHauls.LastOrDefault();
        var historyStamp=$"{config.SyncEnabled}/{pairedReturnsRevision}/{today.DayNumber}/{config.VoyageHauls.Count}/"+
            $"{latest?.Receipt}/{latest?.At.UtcTicks}/{latest?.Historical}/{config.VoyageLootReports.Count}/{config.VoyageLootReports.LastOrDefault()?.Receipt}";
        var stamp=$"{plannerFc}/{plannerVessel}/{plannerRank}/{string.Join(",",plannerParts)}/{string.Join(",",planPoints)}"+
            $"/{profitEquipped}/{profitPersonal}/{profitAllowLowRetrieval}/{ProfitCosts()}/{voyageStockRevision}/{historyStamp}";
        if(profitWork is {IsCompleted:true} task){
            try{
                if(profitRequest==stamp){(profitResult,storedResult)=task.GetAwaiter().GetResult();profitBuilt=stamp;profitError="";}
                else _=task.Exception;
            }catch(Exception ex){profitError="Unable to update estimates · "+ex.Message;profitRefresh=now+5000;}
            profitWork=null;
        }
        if(view==null)return null;
        var discovery=DiscoveryReads();
        if(profitWork==null && (profitRequest!=stamp || now>=profitRefresh && (profitError.Length!=0 ||
            !ReferenceEquals(view,profitFleet) || discovery.Revision!=profitDiscovery ||
            profitPriceRevision!=profitLastRevision || profitOrders!=rosterRevision || now>=profitRefresh+15000))){
            profitRequest=stamp;profitRefresh=now+1000;profitLastRevision=profitPriceRevision;
            profitFleet=view;profitOrders=rosterRevision;profitDiscovery=discovery.Revision;
            var storage=discovery.AllStorage().Where(e=>e.Storage!=null && S.Relevant(e.Storage.Key)).ToArray();
            var roster=config.SharedRoster;
            var data=ProfitInputs(view);
            var credits=config.VoyageStock.ToDictionary(x=>x.Key,x=>new Dictionary<uint,VoyageBagReward>(x.Value));
            var history=CaptureReturnHistory(historyStamp,data.Items);
            profitWork=Task.Run(()=>{
                var raw=S.Read(roster,storage,data.Items);
                // Market saturation still considers everything competing for a sale.
                var report=F.Calculate(data,raw);
                var stock=SubmarineLedger.Stored(raw,roster,credits);
                var sales=stock.Rows.Select(h=>S.Value(h,data.Prices.GetValueOrDefault((h.Page.Owner.World,h.Item.Id)),data.Cost)).ToArray();
                var held=stock.Supply();
                var supply=report.Supply with{Rows=report.Supply.Rows.ToDictionary(x=>x.Key,x=>x.Value with{Held=held.GetValueOrDefault(x.Key)})};
                return (report,report with{Stock=stock,Sales=sales,Supply=supply,
                    Returns=SubmarineLedger.Read(history.Hauls,roster,raw.Owners,history.Items,today)});
            });
        }
        if(profitError.Length!=0)ImGui.TextWrapped(profitError);
        return profitBuilt==stamp?profitResult:null;
    }
}
