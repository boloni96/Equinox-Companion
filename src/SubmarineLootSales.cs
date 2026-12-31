using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private readonly HashSet<string> lootMissingScopes = [];
    private readonly Dictionary<uint,MarketSearch.LootPrices> lootSales = [];
    private readonly Queue<uint[]> lootSaleBatches = new();
    private Task<MarketSearch.LootBatch>? lootSaleTask;
    private CancellationTokenSource? lootSaleCancel;
    private string lootSaleScope = "";
    private uint lootSaleChoice;
    private int lootSaleRegion;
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
        var label = lootSaleChoice == uint.MaxValue ? "Home world" : lootSaleChoice != 0 ? WorldName(lootSaleChoice) ?? lootSaleChoice.ToString() :
            lootSaleRegion == 0 ? "All servers" : MarketSearch.Regions[lootSaleRegion-1];
        if (ImGui.BeginCombo("Sale history scope",label))
        {
            if (ImGui.Selectable("All servers",lootSaleChoice==0 && lootSaleRegion==0)) { lootSaleChoice=0; lootSaleRegion=0; }
            for (int i=0;i<MarketSearch.Regions.Length;i++)
                if (ImGui.Selectable(MarketSearch.Regions[i],lootSaleChoice==0 && lootSaleRegion==i+1)) { lootSaleChoice=0; lootSaleRegion=i+1; }
            if (ImGui.Selectable("Home world",lootSaleChoice==uint.MaxValue)) lootSaleChoice=uint.MaxValue;
            foreach (var w in lootSaleWorlds)
                if (ImGui.Selectable(w.Name,w.Id==lootSaleChoice)) lootSaleChoice=w.Id;
            ImGui.EndCombo();
        }
        var world = lootSaleChoice==uint.MaxValue ? Player.IsLoaded ? Player.HomeWorld.RowId : 0 : lootSaleChoice;
        var scopeKey = lootSaleChoice == 0 ? label : "world/"+world;
        if(scopeKey!=lootSaleScope){
            CancelLootMarketScan();
            lootSaleScope=scopeKey;lootPriceRevision++;lootSales.Clear();lootMissingScopes.Clear();lootSaleStatus="";lootSaleNext=default;
        }
        if(lootSaleChoice!=0 && world==0){ImGui.TextDisabled("Select a market or log in for your home world.");return;}
        var now=DateTimeOffset.UtcNow;
        if(lootSaleTask?.IsCompleted==true){
            var batch=lootSaleTask.IsCompletedSuccessfully?lootSaleTask.Result:null;
            _=lootSaleTask.Exception;
            lootSaleTask=null;
            if(batch==null){
                CancelLootMarketScan();
                lootSaleStatus="Price check interrupted. Results received so far are shown.";
                lootSaleNext=now.AddSeconds(5);
            }else{
                lootPriceRevision++;
                foreach(var row in batch.Prices) lootSales[row.Item]=row;
                if(world!=0 && WorldName(world) is {} market)RememberWorldPrices(market,batch.Prices);
                foreach(var missing in batch.Missing) lootMissingScopes.Add(missing);
                lootSaleNext=now+batch.Delay;
                if(lootSaleBatches.Count==0 || batch.Prices.Length==0 && batch.Delay>TimeSpan.FromSeconds(2)){
                    lootSaleStatus=$"Checked {lootSales.Count}/{marketableLoot.Count} items · {now.LocalDateTime:t}";
                    CancelLootMarketScan();
                }
            }
        }
        if(lootSaleTask==null && lootSaleCancel!=null && now>=lootSaleNext && lootSaleBatches.TryDequeue(out var ids))
        {
            string[] scopes = world!=0 ? [world.ToString()] : lootSaleRegion==0 ? MarketSearch.Regions : [MarketSearch.Regions[lootSaleRegion-1]];
            lootSaleTask=marketSearch.ReadLootPrices(scopes,ids,lootSaleCancel.Token);
        }
        ImGui.TextUnformatted(world!=0 ? WorldName(world)??world.ToString() : label);
        ImGui.SameLine();
        if(lootSaleCancel==null){
            ImGui.BeginDisabled(now<lootSaleNext || worldPriceCancel!=null);
            if(ImGui.SmallButton("Check selling prices")){
                lootPriceRevision++;lootSales.Clear();lootMissingScopes.Clear();
                foreach(var chunk in marketableLoot.Order().Chunk(40))lootSaleBatches.Enqueue(chunk);
                if(lootSaleBatches.Count>0)lootSaleCancel=new();
                lootSaleStatus="";
            }
            ImGui.EndDisabled();
        }else if(ImGui.SmallButton("Stop price check")){CancelLootMarketScan();lootSaleStatus="Partial price check stopped.";}
        if(lootSaleCancel!=null)ImGui.TextUnformatted($"Checking Universalis · {lootSales.Count}/{marketableLoot.Count}");
        else if(lootSaleStatus.Length>0)ImGui.TextWrapped(lootSaleStatus);
        if(lootMissingScopes.Count>0)ImGui.TextWrapped("Incomplete coverage · "+string.Join(", ",lootMissingScopes));
        ImGui.SetNextItemWidth(130);ImGui.InputInt("Minimum sale price (gil)",ref lootMinPrice);
        lootMinPrice=Math.Max(0,lootMinPrice);
        ImGui.SetNextItemWidth(130);ImGui.InputInt("Minimum recent sales",ref lootMinSales);
        lootMinSales=Math.Clamp(lootMinSales,0,world==0 && lootSaleRegion==0 ? 80 : 20);
        ImGui.SetNextItemWidth(150);ImGui.Combo("Sort by",ref lootSort,"Sale price\0Sales count\0Target gil per reward\0");
        ImGui.TextWrapped("7-day median · up to 20 sales per market");
        SameLineIfFits(32);
        WorkshopInfoHint("Ask shows the cheapest recorded listing and its world.");
        if(!ImGui.BeginListBox("##LootSales",new System.Numerics.Vector2(-1,180)))return;
        var rows=lootSales.Values.Where(s=>s.Median>=lootMinPrice && s.Sales>=lootMinSales);
        double Score(MarketSearch.LootPrices s)=>lootSort switch {1=>s.Sales,2=>BestItemYield(s.Item)*s.Median,_=>s.Median};
        foreach(var s in rows.OrderByDescending(Score).ThenByDescending(s=>s.Sales).ThenBy(s=>s.Item)){
            string median=s.Sales>0?s.Median.ToString("N0"):"—";
            string pace=world!=0 && s.WeeklyUnits is long units?$" · {(s.Capped?"≥":"")}{units/7d:N2} units/day":"";
            string value=lootSort==2 ? $"{Score(s):N0} gil/reward · " : "";
            LootItemChoice($"{SearchItemName(s.Item)} · {value}{median} gil · {s.Sales} sales{pace} · ask {s.Asking?.ToString("N0")??"—"} {s.World}##sale{s.Item}",s.Item);
            ItemRightClick(s.Item);
            if(ImGui.IsItemHovered())
                ImGui.SetTooltip($"Median {median} gil/unit · {s.Sales} sampled sales · {lootSaleScope}\nBest sector yield × median: {BestItemYield(s.Item)*s.Median:N0} gil per recorded reward from this item.\nAsking is a listing price. Checked {s.Checked.LocalDateTime:g}.");
        }
        ImGui.EndListBox();
    }
}
