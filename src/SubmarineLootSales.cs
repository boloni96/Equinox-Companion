using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private sealed record LootSale(uint Item,long Median,long? Asking,int Sales,DateTimeOffset Uploaded);
    private readonly Dictionary<uint,LootSale> lootSales = [];
    private readonly Queue<uint[]> lootSaleBatches = new();
    private Task<MarketWatchBatch>? lootSaleTask;
    private CancellationTokenSource? lootSaleCancel;
    private uint lootSaleWorld, lootSaleChoice;
    private (uint Id,string Name)[]? lootSaleWorlds;
    private int lootBuyRegion;
    private uint lootBuyItem;
    private int lootRequestedRegion = -1;
    private Task<MarketResult>? lootBuyTask;
    private MarketResult? lootBuyResult;
    private CancellationTokenSource? lootBuyCancel;
    private DateTimeOffset lootBuyDue;
    private bool lootBuyFailed;

    private void CancelLootBuy()
    {
        lootBuyCancel?.Cancel();
        lootBuyCancel?.Dispose();
        lootBuyCancel=null;
        lootBuyTask=null;
    }

    private void DrawLootCheapest()
    {
        ImGui.SetNextItemWidth(150);
        ImGui.Combo("Market region",ref lootBuyRegion,"All regions\0North America\0Europe\0Japan\0Oceania\0");
        var now = DateTimeOffset.UtcNow;
        if (lootBuyItem != lootItem || lootRequestedRegion != lootBuyRegion)
        {
            CancelLootBuy();
            lootBuyItem = lootItem;
            lootRequestedRegion = lootBuyRegion;
            lootBuyResult = null;
            lootBuyFailed = false;
        }
        if (lootBuyTask is {IsCompleted:true} task)
        {
            if (task.IsCompletedSuccessfully) lootBuyResult = task.Result;
            else { _ = task.Exception; lootBuyFailed = true; }
            lootBuyTask = null;
            lootBuyCancel?.Dispose();
            lootBuyCancel = null;
        }
        var refresh = false;
        if (lootBuyResult != null || lootBuyFailed)
        {
            ImGui.SameLine();
            ImGui.BeginDisabled(lootBuyTask != null || now < lootBuyDue);
            refresh = ImGui.SmallButton("Refresh##lootbuy");
            ImGui.EndDisabled();
        }
        if (lootBuyTask == null && now >= lootBuyDue && (refresh || lootBuyResult == null && !lootBuyFailed))
        {
            lootBuyCancel = new();
            lootBuyFailed = false;
            lootBuyTask = marketSearch.Search(lootItem,lootBuyRegion,0,lootBuyCancel.Token,refresh);
            lootBuyDue = now.AddSeconds(2);
        }
        if (lootBuyResult?.Listings.FirstOrDefault() is {} offer)
        {
            ImGui.TextWrapped($"Lowest listing · {offer.Price:N0} gil each · {offer.World} ({offer.Region})");
            ImGui.TextDisabled($"{offer.Quantity:N0} in stack · {offer.Total:N0} gil total · {MarketSearch.Age(offer.Reviewed,now)}");
        }
        else if (lootBuyResult != null) ImGui.TextWrapped("No listings returned for the available markets.");
        else ImGui.TextDisabled(lootBuyFailed ? "Market check failed. Refresh to retry." : "Checking market listings…");
        if (lootBuyResult is {FailedRegions.Length:>0} partial)
            ImGui.TextWrapped("Incomplete prices · " + string.Join(", ",partial.FailedRegions));
        if (ImGui.SmallButton("Where is cheap?"))
        {
            marketRegion = lootBuyRegion;
            marketWorld = 0;
            marketQuality = 0;
            OpenMarketItem(lootItem);
            marketWindow.BringToFront();
        }
    }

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
        lootSaleWorlds ??= DataManager.GetExcelSheet<Lumina.Excel.Sheets.World>().Where(w=>w.IsTravelWorld())
            .Select(w=>(Id:w.RowId,Name:w.Name.ToString())).OrderBy(w=>w.Name).ToArray();
        if (ImGui.BeginCombo("Sale history world",lootSaleChoice==0 ? "Home world" : WorldName(lootSaleChoice) ?? lootSaleChoice.ToString()))
        {
            if (ImGui.Selectable("Home world",lootSaleChoice==0)) lootSaleChoice=0;
            foreach (var w in lootSaleWorlds)
                if (ImGui.Selectable(w.Name,w.Id==lootSaleChoice)) lootSaleChoice=w.Id;
            ImGui.EndCombo();
        }
        var world=lootSaleChoice != 0 ? lootSaleChoice : Player.IsLoaded ? Player.HomeWorld.RowId : 0;
        if(world!=lootSaleWorld){
            CancelLootMarketScan();
            lootSaleWorld=world;lootSales.Clear();lootSaleStatus="";lootSaleNext=default;
        }
        if(world==0){ImGui.TextDisabled("Select a world to check its recent sales.");return;}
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
