using Dalamud.Bindings.ImGui;
using F=EquinoxCompanion.SubmarineForecast;
using S=EquinoxCompanion.SubmarineSales;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private bool focusStock;
    private string stockWorld="",stockPerson="",stockFilter="",stockOwner="";
    private uint stockItem;
    private int stockKind,stockSource,stockPage,stockOrder;
    private readonly UiProjectionCache<StockList> stockListCache=new(0);
    private sealed record StockLine(string Label,S.Sale[] Rows,uint Item,string Owner,long Count,double Vendor,double Best);
    private sealed record StockList(S.Sale[] Rows,StockLine[] Locations,StockLine[] Items,S.Page[] Pages,S.Owner[] Owners);

    private static void StockCombo(string label,string all,ref string value,IEnumerable<string> options)
    {
        ImGui.SetNextItemWidth(ImGui.GetFontSize()*9);
        if(!ImGui.BeginCombo(label,value==""?all:value))return;
        if(ImGui.Selectable(all,value==""))value="";
        foreach(var option in options.Where(x=>x.Length>0).Distinct().Order())
            if(ImGui.Selectable(option,value==option))value=option;
        ImGui.EndCombo();
    }
    private void ShowStored(uint item=0)
    {
        stockOwner=stockFilter=stockWorld=stockPerson="";
        stockKind=stockSource=0;stockItem=item;stockPage=item==0?0:2;
        lootFocus=focusStock=true;plannerFocus=false;
    }

    private StockList FilterStock(F.Report r)
    {
        var stamp=$"{stockWorld}/{stockPerson}/{stockOwner}/{stockSource}/{stockKind}/{stockFilter}/{stockOrder}";
        return stockListCache.Get(r,stamp,Environment.TickCount64,()=>{
            var owners=r.Stock.Owners.Where(o=>(stockSource==0 || o.Chest==(stockSource==2)) &&
                (stockWorld=="" || o.World==stockWorld) && (stockPerson=="" || o.Person==stockPerson) &&
                (stockOwner=="" || o.Id==stockOwner)).ToArray();
            var ids=owners.Select(x=>x.Id).ToHashSet();
            var pages=r.Stock.Pages.Where(p=>ids.Contains(p.Owner.Id)).ToArray();
            var rows=r.Sales.Where(x=>ids.Contains(x.Stock.Page.Owner.Id) &&
                (stockKind==0 || stockKind==1 && x.Stock.Item.Salvage || stockKind==2 && x.Stock.Tradable>0 || stockKind==3 && x.BoardUnits>0) &&
                (stockFilter=="" || x.Stock.Item.Name.Contains(stockFilter,StringComparison.OrdinalIgnoreCase) ||
                    x.Stock.Item.Id.ToString()==stockFilter || x.Stock.Page.Owner.Label.Contains(stockFilter,StringComparison.OrdinalIgnoreCase)))
                .ToArray();
            StockLine Line(string label,S.Sale[] group,uint id,string owner)=>new(label,group,id,owner,
                group.Sum(s=>s.Stock.Quantity),group.Sum(s=>s.Npc),group.Sum(s=>s.Best));
            StockLine[] Sort(IEnumerable<StockLine> source)=>stockOrder==3?source.OrderBy(s=>s.Label).ToArray():
                source.OrderByDescending(s=>stockOrder==2?s.Count:stockOrder==1?s.Vendor:s.Best).ThenBy(s=>s.Label).ToArray();
            var locations=Sort(rows.GroupBy(x=>x.Stock.Page.Owner).Select(g=>Line(g.Key.Label,g.ToArray(),0,g.Key.Id)));
            var items=Sort(rows.GroupBy(x=>x.Stock.Item).Select(g=>Line(g.Key.Name,g.ToArray(),g.Key.Id,"")));
            return new(rows,locations,items,pages,owners);
        });
    }

    private void DrawStoredLoot()
    {
        var report=EconomyReport();
        if(report==null){ImGui.TextDisabled("Reading inventories and fleet records…");return;}
        var stock=report.Stock;
        var worlds=SaleWorlds(report);
        ImGui.SetNextItemWidth(ImGui.GetFontSize()*9);
        ImGui.Combo("##stock-kind",ref stockKind,"All voyage items\0Salvaged jewelry\0Marketable\0Better on market\0");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(ImGui.GetFontSize()*10);
        ImGui.Combo("##stock-source",ref stockSource,"Bags + FC chests\0Bags only\0FC chests only\0");
        SameLineIfFits(55);
        if(ImGui.SmallButton("Reset")){
            stockWorld=stockPerson=stockFilter=stockOwner="";stockItem=0;
            stockKind=stockSource=stockPage=stockOrder=0;
        }
        StockCombo("##stock-person","All people",ref stockPerson,stock.Owners.Select(o=>o.Person));
        ImGui.SameLine();
        StockCombo("##stock-world","All worlds",ref stockWorld,worlds);
        ImGui.SetNextItemWidth(-1);
        var selected=stock.Owners.FirstOrDefault(o=>o.Id==stockOwner);
        if(ImGui.BeginCombo("##stock-owner",stockOwner==""?"All characters and FCs":selected?.Label??"Unknown owner")){
            if(ImGui.Selectable("All characters and FCs",stockOwner==""))stockOwner="";
            foreach(var o in stock.Owners.Where(o=>(stockWorld==""||o.World==stockWorld)&&(stockPerson==""||o.Person==stockPerson)))
                if(ImGui.Selectable(o.Label+"##owner"+o.Id,stockOwner==o.Id))stockOwner=o.Id;
            ImGui.EndCombo();
        }
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X*.59f);
        ImGui.InputTextWithHint("##stock-search","Item, ID, character or FC…",ref stockFilter,96);
        ImGui.SameLine();ImGui.SetNextItemWidth(-1);
        ImGui.Combo("##stock-sort",ref stockOrder,"Est. value\0NPC gil\0Quantity\0Name\0");
        var list=FilterStock(report);
        var rows=list.Rows;
        var jewelry=rows.Where(x=>x.Stock.Item.Salvage).ToArray();
        ImGui.TextWrapped($"Salvage · {jewelry.Sum(s=>s.Stock.Quantity):N0} pieces · {jewelry.Sum(x=>x.Npc):N0} NPC gil");
        ImGui.TextWrapped($"Selection · {list.Items.Length} items · {rows.Sum(x=>x.Npc):N0} NPC gil · {rows.Sum(x=>x.Best):N0} est. best");
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Salvage is included in the selection. Each unit uses the higher of base NPC value or the local median after fees. Assumes the entire stock eventually sells. Unpriced units use NPC value.");
        ImGui.TextWrapped($"Bags {rows.Where(x=>!x.Stock.Page.Owner.Chest).Sum(x=>x.Best):N0} · FC chests {rows.Where(x=>x.Stock.Page.Owner.Chest).Sum(x=>x.Best):N0} · {rows.Where(x=>x.Missing).Select(x=>(x.Stock.Page.Owner.World,x.Stock.Item.Id)).Distinct().Count()} unpriced item/world pairs");
        if(stock.Partial || stock.Owners.Length==0 || list.Pages.Any(p=>!p.Known) || list.Owners.Any(o=>list.Pages.Count(p=>p.Owner.Id==o.Id && p.Known && p.Key!="bag:2001" && !p.Key.EndsWith(":22001"))<(o.Chest?5:4)))
            ImGui.TextWrapped("Partial records · totals use known quantities only. See coverage.");
        if(sharedInventoryError.Length!=0)ImGui.TextWrapped(sharedInventoryError);
        if(ImGui.TreeNode("Coverage and assumptions")){
            ImGui.TextWrapped("Matches all voyage item IDs, including materials from other activities. Bags include crystals. FCs are counted once, grouped by the FC master when known. Different capture times can miss or duplicate transfers.");
            ImGui.TextWrapped($"NPC uses base sale prices. Market uses recent unit medians across qualities minus {report.Input.Cost.Fee}% fee. No listing or transfer is performed.");
            if(lastInventoryApplied is {} applied)ImGui.TextWrapped("Shared inventory read · "+applied.LocalDateTime.ToString("g"));
            ImGui.BeginDisabled(!config.SyncEnabled || config.SharedRoster is not {ItemStoragePaging:>=1});
            if(ImGui.SmallButton("Refresh shared inventory")){
                lastInventorySnapshot=null;nextInventoryRead=default;profitDiscovery=-1;
            }
            ImGui.EndDisabled();
            if(sharedInventoryTask!=null)ImGui.TextDisabled("Refreshing…");
            ImGui.TextWrapped("Log into each character and visit each accessible FC chest tab to update its snapshot.");
            foreach(var owner in list.Owners){
                var pages=list.Pages.Where(p=>p.Owner.Id==owner.Id).ToArray();
                var count=pages.Count(p=>p.Known && p.Key!="bag:2001" && !p.Key.EndsWith(":22001"));
                var time=pages.Length==0?"unseen":$"oldest {pages.Min(p=>p.At).LocalDateTime:g}";
                ImGui.TextWrapped($"{owner.Label} · {count}/{(owner.Chest?5:4)} pages · {time}");
                if(ImGui.IsItemHovered())ImGui.SetTooltip(string.Join("\n",pages.Select(p=>$"{p.Name} · {p.At.LocalDateTime:g}"+(p.Known?"":" · quantities missing"))));
            }
            ImGui.TreePop();
        }
        if(ImGui.SmallButton("Locations"))stockPage=0;
        ImGui.SameLine();if(ImGui.SmallButton("Items"))stockPage=1;
        ImGui.SameLine();if(ImGui.SmallButton("World demand"))stockPage=2;
        if(stockPage==2){DrawWorldDemand(report,worlds);return;}
        PriceControls("Price selected stock",rows.Where(x=>x.Stock.Tradable>0).Select(x=>(x.Stock.Page.Owner.World,x.Stock.Item.Id)));
        if(rows.Length==0){ImGui.TextWrapped("No recorded quantities match these filters.");return;}
        ImGui.TextDisabled(stockPage==0?"By location · NPC / estimated best":"By item · NPC / estimated best");
        foreach(var entry in stockPage==0?list.Locations:list.Items){
            var expanded=ImGui.TreeNode($"{entry.Label}##stock{stockPage}-{entry.Owner}-{entry.Item}");
            if(ImGui.IsItemHovered())ImGui.SetTooltip(entry.Label);
            ImGui.TextWrapped($"   {entry.Count:N0} units · {entry.Vendor:N0} NPC · {entry.Best:N0} estimated");
            if(!expanded)continue;
            if(stockPage==0 && ImGui.SmallButton("Show just this location")){stockOwner=entry.Owner;stockPage=1;}
            foreach(var line in entry.Rows.OrderByDescending(s=>s.Best)){
                var h=line.Stock;
                var where=h.Page.Owner.Label+" · "+h.Page.Name;
                ImGui.PushID($"{h.Page.Owner.Id}/{h.Page.Key}/{h.Item.Id}/{h.Hq}");
                string via=line.BoardUnits>0?$"MB × {line.BoardUnits:N0} at {line.Price!.Median:N0}":"NPC";
                ImGui.TextWrapped($"{(stockPage==0?h.Item.Name:where)}{(h.Hq?" HQ":"")} × {h.Quantity:N0} · {line.Npc:N0} NPC · {line.Best:N0} est. ({via})");
                if(ImGui.IsItemHovered())ImGui.SetTooltip($"{h.Item.Name} · {h.Item.Id}\n{where}\nObserved {h.Page.At.LocalDateTime:g} · NPC {h.Item.Vendor:N0} each"+
                    (line.Missing?"\nMissing world sale history.":line.Price!=null?$"\nMedian {line.Price.Median:N0} · {line.Price.Sales} transactions":""));
                ItemRightClick(h.Item.Id);
                if(h.Item.Market && ImGui.SmallButton("Demand by world")){stockItem=h.Item.Id;stockPage=2;}
                ImGui.PopID();
            }
            ImGui.TreePop();
        }
    }


    private static string SalePace(MarketSearch.LootPrices? price)
    {
        if(price==null)return "unchecked";
        string cap=price.Capped?"≥":"";
        var units=price.WeeklyUnits is long qty?$"{cap}{qty/7d:N2} units/day":"units unknown";
        return $"{cap}{price.Sales/7d:N2} sales/day · {units}";
    }

    private void DrawWorldDemand(F.Report r,string[] worlds)
    {
        ImGui.TextWrapped("Fleet demand · full world inventory and incoming loot, independent of owner filters.");
        ImGui.SetNextItemWidth(-1);
        if(ImGui.BeginCombo("##demand-item",r.Input.Items.GetValueOrDefault(stockItem)?.Name??"Choose a marketable voyage item")){
            foreach(var item in r.Input.Items.Values.Where(i=>i.Market).OrderBy(i=>i.Name))
                if(ImGui.Selectable(item.Name+"##demand"+item.Id,stockItem==item.Id))stockItem=item.Id;
            ImGui.EndCombo();
        }
        if(stockItem==0 || r.Input.Items.GetValueOrDefault(stockItem)?.Market!=true)return;
        PriceControls("Price item on fleet worlds",worlds.Select(w=>(w,stockItem)));
        if(ImGui.TreeNode("Other worlds")){
            ImGui.TextWrapped("Select a world to check this item there too.");
            if(ImGui.BeginCombo("##other-sale-world","Check another world")){
                foreach(var w in lootSaleWorlds!)
                    if(ImGui.Selectable(w.Name+"##ask") && worldPriceCancel==null && lootSaleCancel==null)
                        StartWorldPrices([(w.Name,stockItem)]);
                ImGui.EndCombo();
            }
            ImGui.TreePop();
        }
        ImGui.TextWrapped($"Supply · {r.Supply.Covered}/{r.Input.Fleet.Length} recorded subs modeled. Uses assigned plans or repeats the last leveling route. Off and unknown routes are excluded.");
        ImGui.TextWrapped("Days of stock assumes all observed world demand. ≥ means the seven-day sample was capped. Missing sales are not proof of zero demand.");
        var markets=worlds.Concat(r.Input.Prices.Keys.Where(k=>k.Id==stockItem).Select(k=>k.World)).Distinct()
            .Select(w=>(World:w,Data:r.Supply.Get(w,stockItem))).OrderByDescending(x=>x.Data.Price?.Median).ThenBy(x=>x.World);
        foreach(var (world,d) in markets){
            var price=d.Price;
            var median=price is {Sales:>0}?price.Median.ToString("N0"):"—";
            var pressure=d.Days is double days?$"{days:N1} days held":"days unknown";
            ImGui.Separator();
            ImGui.TextWrapped($"{world} · {median} gil · {SalePace(price)}");
            if(price!=null && ImGui.IsItemHovered())ImGui.SetTooltip($"Sample · {price.Sales:N0} transactions in 7 days · checked {price.Checked.LocalDateTime:g}\nCheapest listing {price.Asking?.ToString("N0")??"—"} gil");
            ImGui.TextWrapped($"Held {d.Held:N0} · {pressure} · fleet +{d.DailyFleet:N2}/day"+
                (d.SoldPerDay is >0?$" · {d.OpenUnits(r.Input.Cost):N2}/day room":""));
            if(d.SoldPerDay is >0 && d.OpenUnits(r.Input.Cost)<=0 && d.Held+d.DailyFleet>0)
                ImGui.TextWrapped("Saturation risk · stock and fleet supply cover estimated demand.");
        }
    }
}
