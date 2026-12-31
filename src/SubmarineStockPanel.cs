using Dalamud.Bindings.ImGui;
using System.Numerics;
using F=EquinoxCompanion.SubmarineForecast;
using S=EquinoxCompanion.SubmarineSales;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private bool focusStock;
    private string stockWorld="",stockPerson="",stockFilter="",stockOwner="",stockDetail="";
    private uint stockItem;
    private int stockKind,stockSource,stockRequest=-1;
    private readonly UiProjectionCache<S.Selection> stockListCache=new(0);
    private sealed class StockSort
    {
        internal S.Order Column=S.Order.Value;
        internal bool Descending=true;
    }
    private readonly StockSort locationSort=new(),itemSort=new();

    private void ResetStock()
    {
        stockWorld=stockPerson=stockOwner=stockFilter=stockDetail="";
        stockKind=stockSource=0;
        locationSort.Column=itemSort.Column=S.Order.Value;
        locationSort.Descending=itemSort.Descending=true;
    }

    private void ShowStored(uint item=0)
    {
        ResetStock();
        stockItem=item;
        stockRequest=item==0?4:2;
        lootFocus=focusStock=true;
        plannerFocus=false;
    }

    private S.Selection FilterStock(F.Report r,StockSort sort)
    {
        var stamp=$"{stockWorld}/{stockPerson}/{stockOwner}/{stockSource}/{stockKind}/{stockFilter}/{sort.Column}/{sort.Descending}";
        return stockListCache.Get(r,stamp,Environment.TickCount64,()=>S.Select(r.Stock,r.Sales,stockSource,stockKind,
            stockPerson,stockWorld,stockOwner,stockFilter,sort.Column,sort.Descending));
    }

    private static bool StockCombo(string label,string all,ref string value,IEnumerable<string> options,float width)
    {
        ImGui.SetNextItemWidth(width);
        if(!ImGui.BeginCombo(label,value==""?all:value))return false;
        var before=value;
        if(ImGui.Selectable(all,value==""))value="";
        foreach(var option in options.Where(x=>x.Length>0).Distinct().Order())
            if(ImGui.Selectable(option,value==option))value=option;
        ImGui.EndCombo();
        return before!=value;
    }

    private void StockFilters(S.Stock stock,bool coverage)
    {
        var em=ImGui.GetFontSize();
        var gap=ImGui.GetStyle().ItemSpacing.X;
        var width=ImGui.GetContentRegionAvail().X;
        var filterWidth=ButtonWidth("Filters")+ButtonWidth("Reset")+gap*2;
        var oneLine=width>=em*31+filterWidth;
        if(!coverage){
            ImGui.SetNextItemWidth(oneLine?width-filterWidth-20*em-2*gap:width-filterWidth);
            ImGui.InputTextWithHint("##stock-search","Search item, ID, character or FC",ref stockFilter,96);
            ImGui.SameLine();
        }
        if(!oneLine&&!coverage)StockFilterButtons(stock);
        var pairWidth=oneLine?10*em:(width-gap)/2;
        if(!coverage){
            ImGui.SetNextItemWidth(pairWidth);
            ImGui.Combo("##stock-kind",ref stockKind,"All voyage items\0Salvaged jewelry\0Marketable\0Better on market\0");
            ImGui.SameLine();
        }
        ImGui.SetNextItemWidth(coverage?Math.Min(12*em,width-filterWidth):pairWidth);
        if(ImGui.Combo("##stock-source",ref stockSource,"Bags + FC chests\0Bags only\0FC chests only\0"))
            stockOwner=stockDetail="";
        if(coverage||oneLine){ImGui.SameLine();StockFilterButtons(stock);}
        if(stockPerson!="" || stockWorld!="" || stockOwner!=""){
            var owner=stock.Owners.FirstOrDefault(o=>o.Id==stockOwner);
            var scope=owner?.Label??string.Join(" · ",new[]{stockPerson,stockWorld,stockOwner!=""?"Unknown location":""}.Where(s=>s!=""));
            if(ImGui.SmallButton("Clear location"))stockPerson=stockWorld=stockOwner=stockDetail="";
            ImGui.SameLine();
            ImGui.TextWrapped(scope);
        }
    }

    private void StockFilterButtons(S.Stock stock)
    {
        if(ImGui.Button("Filters"))ImGui.OpenPopup("stock-locations");
        if(ImGui.BeginPopup("stock-locations")){
            float width=ImGui.GetFontSize()*19;
            if(StockCombo("##person","All people",ref stockPerson,stock.Owners.Select(o=>o.Person),width))
                stockOwner=stockDetail="";
            if(StockCombo("##world","All worlds",ref stockWorld,stock.Owners.Select(o=>o.World),width))
                stockOwner=stockDetail="";
            ImGui.SetNextItemWidth(width);
            var label=stock.Owners.FirstOrDefault(o=>o.Id==stockOwner)?.Label??"All characters and FCs";
            if(ImGui.BeginCombo("##owner",label)){
                if(ImGui.Selectable("All characters and FCs",stockOwner==""))stockOwner=stockDetail="";
                foreach(var o in stock.Owners.Where(o=>(stockSource==0||o.Chest==(stockSource==2))&&
                    (stockWorld==""||o.World==stockWorld)&&(stockPerson==""||o.Person==stockPerson)))
                    if(ImGui.Selectable(o.Label+"##owner"+o.Id,stockOwner==o.Id)){stockOwner=o.Id;stockDetail="";}
                ImGui.EndCombo();
            }
            if(ImGui.SmallButton("Done"))ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        if(ImGui.Button("Reset"))ResetStock();
    }

    private void DrawStoredLoot()
    {
        var report=EconomyReport()==null?null:storedResult;
        if(report==null){ImGui.TextDisabled("Reading inventories and fleet records…");return;}
        if(sharedInventoryError.Length!=0)ImGui.TextWrapped(sharedInventoryError);
        if(!ImGui.BeginTabBar("stored-voyage-views"))return;
        var request=stockRequest;
        stockRequest=-1;
        bool Tab(string label,int index)=>ImGui.BeginTabItem(label,request==index?ImGuiTabItemFlags.SetSelected:ImGuiTabItemFlags.None);
        if(Tab("Returns",4)){DrawVoyageReturns(report);ImGui.EndTabItem();}
        if(Tab("Locations",0)){DrawStockView(report,false);ImGui.EndTabItem();}
        if(Tab("Items",1)){DrawStockView(report,true);ImGui.EndTabItem();}
        if(Tab("World demand",2)){DrawWorldDemand(report,SaleWorlds(report));ImGui.EndTabItem();}
        if(Tab("Coverage",3)){DrawStockCoverage(report);ImGui.EndTabItem();}
        ImGui.EndTabBar();
    }

    private void DrawStockView(F.Report report,bool items)
    {
        StockFilters(report.Stock,false);
        ImGui.TextDisabled("Tracked voyage stock still held · Older untracked stacks excluded");
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Matches confirmed collections and traced transfers against current bags and chest tabs. See Coverage for limitations.");
        var sort=items?itemSort:locationSort;
        if(stockKind==1 && sort.Column==S.Order.Jewelry)sort.Column=S.Order.Npc;
        var list=FilterStock(report,sort);
        var groups=items?list.Items:list.Locations;
        bool estimate=list.Total.Best>list.Total.Npc;
        DrawStockTotals(list.Total,estimate);
        if(list.Partial){
            if(ImGui.SmallButton("Partial records"))stockRequest=3;
            if(ImGui.IsItemHovered())ImGui.SetTooltip("Totals include known quantities only. Click to see missing pages.");
        }else ImGui.TextDisabled("Pages recorded");
        SameLineIfFits(ButtonWidth("999 locations · 999 items"));
        ImGui.TextDisabled($"{list.Locations.Length:N0} locations · {list.Items.Length:N0} items");
        if(list.Markets.Length!=0 || worldPriceCancel!=null || lootSaleCancel!=null){
            var label=list.Unpriced>0?$"Check prices ({list.Unpriced:N0} missing)":"Refresh prices";
            SameLineIfFits(ButtonWidth(label)+ImGui.GetFontSize()*6);
            PriceControls(label,list.Markets);
        }
        if(groups.Length==0){
            ImGui.TextWrapped(stockKind==3?"No quoted items beat the NPC price. Check prices under Marketable first.":
                "No tracked voyage stock matches. Check Coverage for missing pages and Returns for earlier hauls.");
            return;
        }
        var selected=stockDetail==""?null:groups.FirstOrDefault(g=>g.Key==stockDetail);
        var space=ImGui.GetContentRegionAvail().Y;
        float line=ImGui.GetTextLineHeightWithSpacing();
        // Keep the selected owner's contents in one separate table, never a
        // paragraph of wrapped lines in the middle of the sorted list.
        if(selected==null || space>=line*14)
            DrawStockGroups(groups,items,estimate,sort,selected==null?Math.Max(line*5,space):space*.45f);
        if(selected!=null)DrawStockDetail(selected);
    }

    private void DrawStockTotals(S.StockTotals t,bool estimate)
    {
        bool jewelryOnly=stockKind==1;
        bool wide=ImGui.GetContentRegionAvail().X>=ImGui.GetFontSize()*(estimate?42:jewelryOnly?28:34);
        int columns=(wide?4:2)+(estimate?1:0)-(jewelryOnly&&wide?1:0);
        if(!ImGui.BeginTable("stock-summary"+columns,columns,ImGuiTableFlags.SizingStretchSame|ImGuiTableFlags.BordersInnerV))return;
        void Metric(string name,double value,string hint,bool accent=false){
            ImGui.TableNextColumn();
            ImGui.TextDisabled(name);
            if(ImGui.IsItemHovered())ImGui.SetTooltip(hint);
            if(accent && GoddessAppearance)ImGui.TextColored(EquinoxAppearance.GoddessAccent,$"{value:N0}");
            else ImGui.TextUnformatted($"{value:N0}");
            if(ImGui.IsItemHovered())ImGui.SetTooltip(hint);
        }
        if(!jewelryOnly || wide)
            Metric($"Jewelry · {t.Pieces:N0}",t.Jewelry,"Salvaged jewelry at NPC prices. Already included in the total.",true);
        else Metric("Jewelry pieces",t.Pieces,"Total number of salvaged jewelry pieces.");
        if(wide){
            Metric("Bags",t.Bags,"NPC value of the selected character inventories, including crystals.");
            Metric("FC chests",t.Chests,"NPC value of the selected FC tabs. Each chest is counted once.");
        }
        if(!jewelryOnly || !wide)
            Metric("Total NPC gil",t.Npc,"Bags plus FC chests, including jewelry. Other matches can include crafting materials.",true);
        if(estimate)Metric("Est. best gil",t.Best,"Best of NPC and the local median after fees per unit. Assumes all units sell. Missing prices use NPC gil.");
        ImGui.EndTable();
        if(!wide)ImGui.TextDisabled($"Bags {t.Bags:N0}  ·  FC chests {t.Chests:N0} NPC gil");
    }

    private readonly record struct StockColumn(string Title,float Width,S.Order? Sort=null);

    private static bool BeginStockTable(string id,StockColumn[] columns,float height,StockSort? sort=null,bool estimate=false)
    {
        float em=ImGui.GetFontSize();
        var region=ImGui.GetContentRegionAvail();
        float minimum=em*columns.Sum(c=>c.Width)+2*ImGui.GetStyle().CellPadding.X*columns.Length;
        float innerWidth=Math.Max(minimum,region.X-ImGui.GetStyle().ScrollbarSize);
        height=Math.Max(height>0?height:region.Y,ImGui.GetTextLineHeightWithSpacing()*5);
        const ImGuiTableFlags flags=ImGuiTableFlags.ScrollX|ImGuiTableFlags.ScrollY|ImGuiTableFlags.RowBg|
            ImGuiTableFlags.SizingFixedFit|ImGuiTableFlags.Resizable|ImGuiTableFlags.BordersInnerV;
        if(!ImGui.BeginTable(id,columns.Length,flags,new Vector2(0,height),innerWidth))return false;
        var active=sort?.Column;
        if(active==S.Order.Value && !estimate)active=S.Order.Npc;
        for(int i=0;i<columns.Length;i++){
            var col=columns[i];
            if(i==0)ImGui.TableSetupColumn(col.Title,ImGuiTableColumnFlags.WidthStretch,1);
            else ImGui.TableSetupColumn(col.Title,ImGuiTableColumnFlags.WidthFixed,em*col.Width);
        }
        ImGui.TableSetupScrollFreeze(1,1);
        if(sort==null){ImGui.TableHeadersRow();return true;}
        ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
        foreach(var col in columns){
            ImGui.TableNextColumn();
            var mark=active==col.Sort?(sort.Descending?" ↓":" ↑"):"";
            ImGui.TableHeader(col.Title+mark);
            if(col.Sort is not {} order)continue;
            if(ImGui.IsItemHovered())ImGui.SetTooltip("Sort by "+col.Title+". Click again to reverse.");
            if(ImGui.IsItemClicked(ImGuiMouseButton.Left)){
                sort.Descending=active==order?!sort.Descending:order is not (S.Order.Name or S.Order.World or S.Order.Person or S.Order.Account);
                sort.Column=order;
            }
        }
        return true;
    }

    private static void StockCell(string value,bool numeric=false)
    {
        ImGui.TableNextColumn();
        float gap=ImGui.GetContentRegionAvail().X-ImGui.CalcTextSize(value).X;
        if(numeric && gap>0)ImGui.SetCursorPosX(ImGui.GetCursorPosX()+gap);
        ImGui.TextUnformatted(value);
        if(gap<0 && ImGui.IsItemHovered())ImGui.SetTooltip(value);
    }
    private static void StockNumber(double value)=>StockCell(value.ToString("N0"),true);

    private void DrawStockGroups(S.Group[] groups,bool items,bool estimate,StockSort sort,float height)
    {
        bool showJewelry=stockKind!=1;
        var columns=new List<StockColumn>{
            new(items?"Item":"Character / FC",11.5f,S.Order.Name),
            new("Qty",4.3f,S.Order.Units),new("NPC gil",6.8f,S.Order.Npc)
        };
        if(estimate)columns.Add(new("Est. gil",7.3f,S.Order.Value));
        if(items){
            columns.Add(new("Bags gil",6.5f,S.Order.Bags));
            columns.Add(new("Chest gil",6.5f,S.Order.Chests));
            columns.Add(new("Locations",5.8f,S.Order.Locations));
        }else{
            columns.Add(new("World",6.3f,S.Order.World));
            if(showJewelry)columns.Add(new("Jewelry gil",6.8f,S.Order.Jewelry));
            columns.Add(new("Person",5.7f,S.Order.Person));
            columns.Add(new("Account",5.2f,S.Order.Account));
            columns.Add(new("Pages",4.2f,S.Order.Pages));
        }
        if(!BeginStockTable($"stock-{items}-{estimate}-{showJewelry}",columns.ToArray(),height,sort,estimate))return;
        foreach(var g in groups){
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            bool selected=stockDetail==g.Key;
            if(items)DrawItemRowIcon(g.Rows[0].Stock.Item.Id,compact:true);
            if(ImGui.Selectable(g.Name+"##group"+g.Key,selected,ImGuiSelectableFlags.SpanAllColumns))
                stockDetail=selected?"":g.Key;
            if(ImGui.IsItemHovered()){
                var title=g.Location?.Owner.Label??g.Name;
                var missing=g.Location is {Partial:true} c?"\n"+StockMissing(c):"";
                var jewelry=g.Total.Pieces>0?$"\nJewelry · {g.Total.Pieces:N0} pieces · {g.Total.Jewelry:N0} NPC gil":"";
                ImGui.SetTooltip(title+jewelry+missing+"\nSelect to inspect pages and stacks.");
            }
            if(items)ItemRightClick(g.Rows[0].Stock.Item.Id);
            StockNumber(g.Total.Units);
            StockNumber(g.Total.Npc);
            if(estimate)StockNumber(g.Total.Best);
            if(g.Location is {} location){
                StockCell(location.Owner.World);
                if(showJewelry)StockNumber(g.Total.Jewelry);
                StockCell(location.Owner.Person);
                StockCell(location.Owner.Account);
                StockCell(location.Count+(location.Partial?" *":""));
                if(ImGui.IsItemHovered())ImGui.SetTooltip(StockMissing(location));
            }else{
                StockNumber(g.Total.Bags);
                StockNumber(g.Total.Chests);
                StockNumber(g.Locations);
            }
        }
        ImGui.EndTable();
    }

    private void DrawStockDetail(S.Group group)
    {
        bool byLocation=group.Location!=null;
        ImGui.Separator();
        if(ImGui.SmallButton("Close details"))stockDetail="";
        if(byLocation){
            SameLineIfFits(ButtonWidth("Only this location"));
            if(ImGui.SmallButton("Only this location")){
                stockOwner=group.Key;stockDetail="";stockRequest=1;
            }
        }else if(group.Rows[0].Stock.Item.Market){
            SameLineIfFits(ButtonWidth("World demand"));
            if(ImGui.SmallButton("World demand")){stockItem=group.Rows[0].Stock.Item.Id;stockRequest=2;}
        }
        SameLineIfFits(14*ImGui.GetFontSize());
        ImGui.TextWrapped((group.Location?.Owner.Label??group.Name)+$" · {group.Total.Units:N0} units · {group.Total.Npc:N0} NPC gil");
        bool estimate=group.Total.Best>group.Total.Npc;
        var columns=new List<StockColumn>{
            new(byLocation?"Item":"Character / FC",12),new("Page",4),new("Qty",4),new("NPC gil",6.8f),new("Stacks",8)
        };
        if(estimate)columns.Add(new("Est. gil",7.3f));
        if(byLocation)columns.Add(new("Market",5));
        else columns.Add(new("World",6));
        columns.Add(new("Sell via",6));
        columns.Add(new("Recorded",10));
        if(!BeginStockTable($"stock-detail-{byLocation}-{estimate}",columns.ToArray(),0))return;
        foreach(var sale in group.Rows){
            var h=sale.Stock;
            var page=h.Page;
            ImGui.PushID($"{page.Owner.Id}/{page.Key}/{h.Item.Id}/{h.Hq}");
            ImGui.TableNextRow();
            if(byLocation){
                ImGui.TableNextColumn();DrawItemRowIcon(h.Item.Id,h.Hq,compact:true);
                ImGui.TextUnformatted(h.Item.Name+(h.Hq?" HQ":""));
            }else StockCell(page.Owner.Name+(h.Hq?" HQ":""));
            if(ImGui.IsItemHovered())ImGui.SetTooltip($"{h.Item.Name} · {h.Item.Id}\n{page.Owner.Label} · {page.ShortName}\n"+
                $"{page.At.LocalDateTime:g} · NPC {h.Item.Vendor:N0} each"+
                (sale.Missing?"\nWorld price missing":sale.Price!=null?$"\nMedian {sale.Price.Median:N0} · {sale.Price.Sales:N0} transactions":""));
            ItemRightClick(h.Item.Id);
            StockCell(page.ShortName);
            StockNumber(h.Quantity);
            StockNumber(sale.Npc);
            StockCell(h.Positions is {Length:>0} stacks?string.Join(" + ",stacks.Select(p=>p.Quantity)):"—");
            if(ImGui.IsItemHovered())ImGui.SetTooltip(h.Positions==null?"Individual slots unavailable. The recorded total is included.":
                string.Join("\n",h.Positions.Select(p=>$"Slot {p.Slot} · {p.Quantity:N0}")));
            if(estimate)StockNumber(sale.Best);
            if(byLocation){
                ImGui.TableNextColumn();
                if(h.Item.Market && ImGui.SmallButton("Demand")){stockItem=h.Item.Id;stockRequest=2;}
            }else StockCell(page.Owner.World);
            StockCell(sale.BoardUnits>0?$"MB × {sale.BoardUnits:N0}":sale.Missing?"NPC *":"NPC");
            if(ImGui.IsItemHovered())ImGui.SetTooltip(sale.BoardUnits>0?
                $"Market Board · {sale.BoardUnits:N0} at {sale.Price!.Median:N0} gil before fees. Remaining units use NPC gil.":
                sale.Missing?"No recent world price. Using NPC value.":"NPC value");
            StockCell(page.At.LocalDateTime.ToString("g"));
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    private static string StockMissing(S.Coverage c,bool compact=false)
    {
        var text=c.Missing.Length>0?(c.Owner.Chest?"Tabs ":"Bags ")+string.Join(", ",c.Missing):"";
        if(c.Pages.Any(p=>!p.Known && p.Number==0))text+=(text==""?"":" · ")+"Crystals";
        if(compact)return text==""?"—":text;
        return text==""?"All numbered pages recorded":"Missing quantities · "+text;
    }

    private void DrawStockCoverage(F.Report report)
    {
        StockFilters(report.Stock,true);
        var list=FilterStock(report,locationSort);
        ImGui.BeginDisabled(!config.SyncEnabled || config.SharedRoster is not {ItemStoragePaging:>=1} || sharedInventoryTask!=null);
        if(ImGui.SmallButton("Refresh shared inventory")){
            lastInventorySnapshot=null;nextInventoryRead=default;profitDiscovery=-1;
        }
        ImGui.EndDisabled();
        if(sharedInventoryTask!=null){ImGui.SameLine();ImGui.TextDisabled("Refreshing…");}
        else if(lastInventoryApplied is {} applied){
            SameLineIfFits(ImGui.GetFontSize()*12);
            ImGui.TextDisabled("Read "+applied.LocalDateTime.ToString("g"));
        }
        SameLineIfFits(32);
        WorkshopInfoHint("Log in on each character and open missing FC tabs to update them. Hover over a location to see when each page was read.");
        if(report.Stock.Partial)ImGui.TextWrapped("The shared inventory is incomplete. Some locations may be missing.");
        if(ImGui.TreeNode("How totals work")){
            ImGui.TextWrapped("Coverage follows the location filters. Item search and item type only affect the stock tables. Crystals are separate from numbered pages.");
            ImGui.TextWrapped("Only verified bag gains and tracked Companion chest transfers count. Old untracked stacks and unrelated purchases are excluded. A manual move or an unobserved sale and replacement can make counts incomplete. Mixed stacks show only the traceable portion.");
            ImGui.TextWrapped("Returns are local to this installation. Previously recorded reports show voyage return time. Confirmed gains use collection time. Moving items never adds another return.");
            ImGui.TextWrapped($"Bags, chests and jewelry show base NPC gil. An estimate appears when local medians after {report.Input.Cost.Fee}% fees beat NPC prices. Unpriced units use NPC gil. Assumes all units sell.");
            ImGui.TreePop();
        }
        if(list.Coverage.Length==0){ImGui.TextDisabled("No locations in this selection.");return;}
        if(!BeginStockTable("stock-coverage",[new("Character / FC",12),new("Pages",3.5f),new("Missing",8),new("World",6),
                new("Person",6),new("Account",5),new("Oldest record",10)],0))return;
        foreach(var c in list.Coverage){
            ImGui.TableNextRow();
            StockCell(c.Owner.Name);
            if(ImGui.IsItemHovered())ImGui.SetTooltip(c.Owner.Label+"\n"+StockMissing(c)+"\n"+
                string.Join("\n",c.Pages.Select(p=>$"{p.ShortName} · {p.At.LocalDateTime:g}"+(p.Known?"":" · quantities missing"))));
            StockCell(c.Count);
            StockCell(StockMissing(c,true));
            StockCell(c.Owner.World);
            StockCell(c.Owner.Person);
            StockCell(c.Owner.Account);
            StockCell(c.Pages.Length==0?"Unseen":c.Pages.Min(p=>p.At).LocalDateTime.ToString("g"));
        }
        ImGui.EndTable();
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
        ImGui.SetNextItemWidth(-1);
        if(ImGui.BeginCombo("##demand-item",r.Input.Items.GetValueOrDefault(stockItem)?.Name??"Choose a marketable voyage item")){
            foreach(var item in r.Input.Items.Values.Where(i=>i.Market).OrderBy(i=>i.Name)){
                DrawItemRowIcon(item.Id,compact:true);
                if(ImGui.Selectable(item.Name+"##demand"+item.Id,stockItem==item.Id))stockItem=item.Id;
            }
            ImGui.EndCombo();
        }
        if(stockItem==0 || r.Input.Items.GetValueOrDefault(stockItem)?.Market!=true)return;
        PriceControls("Check fleet worlds",worlds.Select(w=>(w,stockItem)));
        SameLineIfFits(ImGui.GetFontSize()*12);
        ImGui.SetNextItemWidth(ImGui.GetFontSize()*11);
        if(ImGui.BeginCombo("##other-sale-world","Check another world")){
            foreach(var w in lootSaleWorlds!)
                if(ImGui.Selectable(w.Name+"##ask") && worldPriceCancel==null && lootSaleCancel==null)
                    StartWorldPrices([(w.Name,stockItem)]);
            ImGui.EndCombo();
        }
        if(ImGui.TreeNode($"All fleet worlds · {r.Supply.Covered}/{r.Input.Fleet.Length} subs modeled###stock-supply")){
            ImGui.TextWrapped("Across all owners, independent of the inventory filters. Uses assigned plans or the last leveling route. Off and unknown routes are excluded.");
            ImGui.TextWrapped("Days held assumes all observed world demand. Room/day uses your market share after stock and incoming loot. A full market means supply covers that share.");
            ImGui.TextWrapped("≥ marks a capped seven-day sample. A dash means the rate is unknown.");
            ImGui.TreePop();
        }
        var markets=worlds.Concat(r.Input.Prices.Keys.Where(k=>k.Id==stockItem).Select(k=>k.World)).Distinct()
            .Select(w=>(World:w,Data:r.Supply.Get(w,stockItem))).OrderByDescending(x=>x.Data.Price?.Median).ThenBy(x=>x.World);
        if(!BeginStockTable("stock-demand",[new("World",7),new("Median gil",6.5f),new("Sales/day",5),
            new("Units/day",5.2f),new("Held",4),new("Days held",5.5f),new("Fleet/day",5),
            new("Room/day",5.5f),new("Market",6)],0))return;
        foreach(var (world,d) in markets){
            var price=d.Price;
            var cap=price?.Capped==true?"≥":"";
            ImGui.TableNextRow();
            StockCell(world);
            if(ImGui.IsItemHovered())ImGui.SetTooltip(world+"\n"+SalePace(price)+
                (price==null?"":$"\n{price.Sales:N0} transactions in 7 days · checked {price.Checked.LocalDateTime:g}\nCheapest listing {price.Asking?.ToString("N0")??"—"} gil"));
            StockCell(price is {Sales:>0}?price.Median.ToString("N0"):"—",true);
            StockCell(price==null?"—":$"{cap}{price.Sales/7d:N2}",true);
            StockCell(d.SoldPerDay is double sold?$"{cap}{sold:N2}":"—",true);
            StockNumber(d.Held);
            StockCell(d.Days is double days?$"{days:N1}":"—",true);
            StockCell(d.DailyFleet.ToString("N2"),true);
            var room=d.OpenUnits(r.Input.Cost);
            StockCell(d.SoldPerDay is >0?room.ToString("N2"):"—",true);
            StockCell(d.SoldPerDay is >0?room<=0 && d.Held+d.DailyFleet>0?"Full":"Open":price==null?"Unchecked":"Unknown");
        }
        ImGui.EndTable();
    }
}
