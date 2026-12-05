using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record LootSale(uint Item,long Median,long? Asking,int Sales,DateTimeOffset Uploaded);
    private readonly Dictionary<uint,LootSale> lootSales = [];
    private readonly Queue<uint[]> lootSaleBatches = new();
    private Task<MarketWatchBatch>? lootSaleTask;
    private CancellationTokenSource? lootSaleCancel;
    private uint lootSaleWorld;
    private DateTimeOffset lootSaleNext;
    private int lootMinPrice,lootMinSales=1,lootSort;
    private bool lootMarketOnly;
    private string lootSaleStatus="";

    private void CancelLootMarketScan()
    {
        lootSaleBatches.Clear();
        lootSaleCancel?.Cancel();
        lootSaleCancel?.Dispose();
        lootSaleCancel=null;
        lootSaleTask=null;
    }

    private void DrawFleetLootSales()
    {
        var world=Player.IsLoaded ? Player.HomeWorld.RowId : 0;
        if(world!=lootSaleWorld){
            CancelLootMarketScan();
            lootSaleWorld=world;lootSales.Clear();lootSaleStatus="";lootSaleNext=default;
        }
        ImGui.Checkbox("Marketable items only",ref lootMarketOnly);
        if(!ImGui.CollapsingHeader("Market Board · selling value"))return;
        if(world==0){ImGui.TextDisabled("Log in to check prices on your home world.");return;}
        var now=DateTimeOffset.UtcNow;
        if(lootSaleTask?.IsCompleted==true){
            var batch=lootSaleTask.IsCompletedSuccessfully?lootSaleTask.Result:null;
            _=lootSaleTask.Exception;
            lootSaleTask=null;
            if(batch==null || batch.Error.Length>0){
                lootSaleStatus=batch?.Error??"Price check interrupted.";
                lootSaleNext=now+(batch?.RetryAfter??TimeSpan.FromMinutes(1));
                CancelLootMarketScan();
            }else{
                foreach(var row in batch.Items.Where(x=>x.World==world && x.Error.Length==0)){
                    var sales=(row.History??[]).Where(s=>!s.Mannequin && s.At>=row.Checked.AddDays(-7) && s.At<=row.Checked)
                        .OrderBy(s=>s.Price).ToArray();
                    var n=sales.Length;
                    var median=n==0?0:(sales[(n-1)/2].Price+sales[n/2].Price)/2;
                    var asking=row.Offers.Where(x=>!x.Mannequin).Min(x=>(long?)x.Price);
                    lootSales[row.Item]=new(row.Item,median,asking,n,row.Uploaded);
                }
                lootSaleNext=now.AddSeconds(2);
                if(lootSaleBatches.Count==0){
                    lootSaleStatus=$"Checked {lootSales.Count}/{marketableLoot.Count} items · {now.LocalDateTime:t}";
                    lootSaleCancel?.Dispose();lootSaleCancel=null;
                }
            }
        }
        if(lootSaleTask==null && lootSaleCancel!=null && now>=lootSaleNext && lootSaleBatches.TryDequeue(out var ids))
            lootSaleTask=marketWatchClient.Read(world,ids,lootSaleCancel.Token);
        ImGui.TextUnformatted(WorldName(world)??world.ToString());
        ImGui.SameLine();
        if(lootSaleCancel==null){
            ImGui.BeginDisabled(now<lootSaleNext);
            if(ImGui.SmallButton("Check selling prices")){
                lootSales.Clear();
                foreach(var chunk in marketableLoot.Order().Chunk(40))lootSaleBatches.Enqueue(chunk);
                if(lootSaleBatches.Count>0)lootSaleCancel=new();
                lootSaleStatus="";
            }
            ImGui.EndDisabled();
        }else if(ImGui.SmallButton("Stop price check")){CancelLootMarketScan();lootSaleStatus="Partial price check stopped.";}
        if(lootSaleCancel!=null)ImGui.TextUnformatted($"Checking Universalis · {lootSales.Count}/{marketableLoot.Count}");
        else if(lootSaleStatus.Length>0)ImGui.TextWrapped(lootSaleStatus);
        ImGui.SetNextItemWidth(130);ImGui.InputInt("Minimum sale price (gil)",ref lootMinPrice);
        lootMinPrice=Math.Max(0,lootMinPrice);
        ImGui.SetNextItemWidth(130);ImGui.InputInt("Minimum recent sales",ref lootMinSales);
        lootMinSales=Math.Clamp(lootMinSales,0,20);
        ImGui.SetNextItemWidth(150);ImGui.Combo("Sort by",ref lootSort,"Sale price\0Sales count\0");
        ImGui.TextWrapped("Median gil per item and sales count use up to the latest 20 recorded transactions from the past 7 days. Asking is the lowest recorded listing.");
        if(!ImGui.BeginListBox("##LootSales",new System.Numerics.Vector2(-1,180)))return;
        var rows=lootSales.Values.Where(s=>s.Median>=lootMinPrice && s.Sales>=lootMinSales);
        foreach(var s in rows.OrderByDescending(s=>lootSort==0?s.Median:s.Sales).ThenByDescending(s=>lootSort==0?s.Sales:s.Median)){
            string median=s.Sales>0?s.Median.ToString("N0"):"—";
            if(ImGui.Selectable($"{SearchItemName(s.Item)} · {median} gil · {s.Sales} sales · ask {s.Asking?.ToString("N0")??"—"}##sale{s.Item}",lootItem==s.Item))
                lootItem=s.Item;
            ItemRightClick(s.Item);
            if(ImGui.IsItemHovered())ImGui.SetTooltip($"Universalis upload: {s.Uploaded.LocalDateTime:g}");
        }
        ImGui.EndListBox();
    }
}
