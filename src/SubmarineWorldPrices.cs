using Dalamud.Bindings.ImGui;
using F=EquinoxCompanion.SubmarineForecast;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record PriceWork(uint World,string Name,uint[] Items);
    private readonly Queue<PriceWork> worldPriceQueue=new();
    private CancellationTokenSource? worldPriceCancel;
    private Task<MarketSearch.LootBatch>? worldPriceTask;
    private DateTimeOffset worldPriceNext;
    private string worldPriceStatus="",worldPricePairing="";
    private int worldPriceTotal,worldPriceRead,worldPriceMissing;

    private void RememberWorldPrices(string world,MarketSearch.LootPrices[] rows)
    {
        foreach(var price in rows){
            var key=(world,price.Item);
            if(voyageQuotes.TryGetValue(key,out var old) && old.Checked>price.Checked)continue;
            voyageQuotes[key]=price;
        }
        profitPriceRevision++;
    }

    private void StopWorldPrices()
    {
        worldPriceQueue.Clear();
        worldPriceCancel?.Cancel();
        worldPriceCancel?.Dispose();
        worldPriceCancel=null;
        if(worldPriceTask?.IsFaulted==true)_=worldPriceTask.Exception;
        worldPriceTask=null;
    }

    private void StartWorldPrices(IEnumerable<(string World,uint Item)> wanted)
    {
        if(worldPriceCancel!=null || DateTimeOffset.UtcNow<worldPriceNext)return;
        worldPricePairing=config.PairingKey;
        worldPriceTotal=worldPriceRead=worldPriceMissing=0;
        foreach(var group in wanted.Distinct().GroupBy(x=>x.World,StringComparer.OrdinalIgnoreCase)){
            var market=lootSaleWorlds!.FirstOrDefault(w=>w.Name.Equals(group.Key,StringComparison.OrdinalIgnoreCase));
            if(market.Id==0){worldPriceMissing+=group.Count();worldPriceTotal+=group.Count();continue;}
            foreach(var batch in group.Select(x=>x.Item).Chunk(40)){
                worldPriceQueue.Enqueue(new(market.Id,market.Name,batch));
                worldPriceTotal+=batch.Length;
            }
        }
        if(worldPriceQueue.Count==0){
            worldPriceStatus=worldPriceMissing>0?"World unavailable. Check the roster.":"No marketable items in this selection.";
            return;
        }
        worldPriceCancel=new();worldPriceStatus="";
    }

    // Keep a scan moving across the fleet, planner and loot tabs. Never start another
    // batch in the background once the submarine window closes.
    private void AdvanceWorldPrices()
    {
        if(worldPriceCancel==null)return;
        if(worldPricePairing!=config.PairingKey){StopWorldPrices();worldPriceStatus="";return;}
        var now=DateTimeOffset.UtcNow;
        if(worldPriceTask is {IsCompleted:true} task){
            var job=worldPriceQueue.Dequeue();
            worldPriceTask=null;
            var result=task.IsCompletedSuccessfully?task.Result:null;
            _=task.Exception;
            worldPriceNext=now+(result?.Delay??TimeSpan.FromSeconds(5));
            if(result!=null){
                RememberWorldPrices(job.Name,result.Prices);
                worldPriceRead+=result.Prices.Length;
            }
            worldPriceMissing+=job.Items.Length-(result?.Prices.Length??0);
            if(worldPriceQueue.Count==0 || result==null || result.Delay>TimeSpan.FromSeconds(2)){
                int pending=worldPriceQueue.Sum(j=>j.Items.Length);
                worldPriceStatus=$"{worldPriceRead:N0} quotes checked · {now.LocalDateTime:t}"+
                    (worldPriceMissing+pending>0?$" · {worldPriceMissing+pending:N0} missing or skipped. Prior quotes kept up to 1 hour.":"");
                if(result!=null && result.Delay>TimeSpan.FromSeconds(2))worldPriceStatus+=" Rate limit · retry later.";
                StopWorldPrices();return;
            }
        }
        if(worldPriceTask==null && now>=worldPriceNext && worldPriceQueue.TryPeek(out var next))
            worldPriceTask=marketSearch.ReadLootPrices([next.World.ToString()],next.Items,worldPriceCancel.Token,100);
    }

    private static string[] SaleWorlds(F.Report report)=>report.Stock.Owners.Select(o=>o.World)
        .Concat(report.Input.Fleet.Select(s=>s.World)).Where(w=>w.Length>0).Distinct().Order().ToArray();

    private IEnumerable<(string World,uint Item)> RoutePriceItems(F.Report report,IEnumerable<string> worlds)
    {
        var first=(report.Input.Draft?.Points??[]).Concat(report.Input.Plans.SelectMany(p=>p.Points)).Distinct()
            .Where(report.Input.Stops.ContainsKey).SelectMany(p=>report.Input.Stops[p].Drops)
            .Where(x=>x.Item.Market).Select(x=>x.Item.Id);
        var all=first.Prepend(10373u).Concat(marketableLoot.Order()).Distinct().ToArray();
        foreach(var world in worlds)foreach(var id in all)yield return (world,id);
    }

    private void PriceControls(string label,IEnumerable<(string World,uint Item)> items)
    {
        if(worldPriceCancel!=null){
            if(ImGui.SmallButton("Stop price check")){
                StopWorldPrices();worldPriceStatus="Stopped · partial world prices retained.";
            }
            if(worldPriceQueue.TryPeek(out var current)){
                ImGui.SameLine();
                ImGui.TextUnformatted($"{current.Name} · {worldPriceRead+worldPriceMissing:N0} / {worldPriceTotal:N0}");
            }
        }else if(lootSaleCancel!=null){
            ImGui.TextWrapped("Selling prices scan paused on its tab.");
            if(ImGui.SmallButton("Stop previous scan")){CancelLootMarketScan();lootSaleStatus="Partial price check stopped.";}
        }else{
            ImGui.BeginDisabled(DateTimeOffset.UtcNow<worldPriceNext);
            if(ImGui.SmallButton(label))StartWorldPrices(items);
            ImGui.EndDisabled();
            if(ImGui.IsItemHovered())ImGui.SetTooltip("Universalis · one world per request, up to 40 items. Checks up to 100 sales per item from the last seven days. Prices expire after one hour.");
            if(worldPriceStatus.Length>0)ImGui.TextWrapped(worldPriceStatus);
        }
    }
}
