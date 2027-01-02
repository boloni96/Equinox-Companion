using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using L=EquinoxCompanion.SubmarineLedger;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private int haulUnit=1,haulOffset,haulGroup;
    private string haulPerson="",haulWorld="",haulQuery="";
    private bool haulOlder=true;
    private readonly UiProjectionCache<HaulView> haulViews=new(0);
    private sealed record HaulRow(string Label,L.Totals Total,string Detail,uint Item=0);
    private sealed record HaulView(L.Totals[] Now,L.Period Period,L.Totals Total,L.Return? Best,HaulRow[] Rows);

    private HaulView FilterHauls(L.Return[] all,DateOnly today)
    {
        var stamp=$"{today.DayNumber}/{haulUnit}/{haulOffset}/{haulGroup}/{haulOlder}/{haulPerson}/{haulWorld}/{haulQuery}";
        return haulViews.Get(all,stamp,Environment.TickCount64,()=>{
            var query=haulQuery.Trim();
            var scoped=all.Where(r=>(haulOlder || !r.Historical) && (haulPerson=="" || r.Person==haulPerson) &&
                (haulWorld=="" || r.World==haulWorld) && (query=="" ||
                 $"{r.Sub} {r.Company} {r.Character} {r.World}".Contains(query,StringComparison.OrdinalIgnoreCase))).ToArray();
            L.Return[] In(L.Period period)=>scoped.Where(r=>period.Contains(r.Day)).ToArray();
            var current=Enumerable.Range(0,3).Select(unit=>L.Sum(In(L.Window(today,unit,0)))).ToArray();
            var range=L.Window(today,haulUnit,haulOffset);
            var selected=In(range);
            var total=L.Sum(selected);
            var rows=new List<HaulRow>();
            if(haulGroup==2){
                foreach(var g in selected.SelectMany(r=>r.Drops).GroupBy(d=>d.Item.Id)){
                    var item=g.First().Item;
                    long value=g.Sum(d=>d.Value);
                    rows.Add(new(item.Name,new(g.Count(),g.Sum(d=>(long)d.Quantity),value,item.Salvage?value:0,0),
                        $"Item {item.Id} · {item.Vendor:N0} NPC gil each · {g.Count():N0} returns with this drop",item.Id));
                }
            }else{
                foreach(var group in selected.GroupBy(r=>haulGroup switch{
                    1=>r.Fc+"/"+r.Sub,3=>r.Day.ToString("yyyy-MM-dd"),4=>r.Receipt,_=>r.Fc})){
                    var first=group.First();
                    string label=haulGroup switch{
                        1=>first.Sub+" · "+first.Fleet,
                        3=>first.Day.ToString("ddd, dd MMM yyyy"),
                        4=>$"{first.Local:dd MMM HH:mm} · {first.Sub} · {first.Fleet}",
                        _=>first.Fleet+(first.Person==""?"":" · "+first.Person)
                    };
                    var top=group.SelectMany(x=>x.Drops).GroupBy(d=>d.Item.Id)
                        .Select(g=>(g.First().Item.Name,Qty:g.Sum(d=>(long)d.Quantity),Gil:g.Sum(d=>d.Value)))
                        .OrderByDescending(g=>g.Gil).ThenByDescending(g=>g.Qty).Take(8);
                    string detail=string.Join("\n",top.Select(g=>$"{g.Name} × {g.Qty:N0} · {g.Gil:N0} gil"));
                    if(haulGroup==4)detail=(first.Historical?"Older voyage report":"Confirmed collection · "+first.Character)+"\n"+detail;
                    rows.Add(new(label,L.Sum(group),detail));
                }
            }
            // Read() is newest first. Preserve chronology for days and the log.
            if(haulGroup<3)rows=rows.OrderByDescending(r=>r.Total.Npc).ThenByDescending(r=>r.Total.Units).ToList();
            return new(current,range,total,selected.MaxBy(r=>r.Value),rows.ToArray());
        });
    }

    private void DrawVoyageReturns(SubmarineForecast.Report report)
    {
        WatchVoyageReturns();
        var all=report.Returns;
        if(incomeOpen){
            if(ImGui.SmallButton("Back to returns")){incomeOpen=false;StopIncome();return;}
            SameLineIfFits(165);
            ImGui.TextDisabled("Forecast · NPC gil");
        }else{
            if(ImGui.SmallButton("Forecast · week / month / year")){incomeOpen=true;StopIncome();return;}
        }
        SameLineIfFits(ButtonWidth("Refresh returns"));
        if(ImGui.SmallButton("Refresh returns"))RefreshVoyageReturns();
        ImGui.TextWrapped(PairedReturnsStatus);
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Up to 180 days of history. Each voyage counts once across paired clients.\nConfirmed collections take priority over older reports.\nReturn history does not change your inventory or sale totals.");
        var current=incomeOpen?incomeState?.Ready?.Ships??Array.Empty<SubmarineIncome.Vessel>():Array.Empty<SubmarineIncome.Vessel>();
        var today=DateOnly.FromDateTime(DateTime.Now);
        float em=ImGui.GetFontSize();
        if(StockCombo("##haul-person","All people",ref haulPerson,all.Select(r=>r.Person).Concat(current.Select(r=>r.Company.Person)),em*8))haulOffset=0;
        SameLineIfFits(em*8);
        if(StockCombo("##haul-world","All worlds",ref haulWorld,all.Select(r=>r.World).Concat(current.Select(r=>r.Company.World)),em*8))haulOffset=0;
        SameLineIfFits(em*12+ButtonWidth("Reset"));
        ImGui.SetNextItemWidth(Math.Max(em*10,ImGui.GetContentRegionAvail().X-ButtonWidth("Reset")-ImGui.GetStyle().ItemSpacing.X));
        ImGui.InputTextWithHint("##haul-query",incomeOpen?"FC, sub or operator":"FC, sub or collector",ref haulQuery,96);
        SameLineIfFits(ButtonWidth("Reset"));
        if(ImGui.Button("Reset")){haulPerson=haulWorld=haulQuery="";haulOffset=haulGroup=0;haulUnit=1;haulOlder=true;}
        if(incomeOpen){DrawIncome(report);return;}
        var view=FilterHauls(all,today);
        if(ImGui.BeginTable("haul-periods",3,ImGuiTableFlags.SizingStretchSame|ImGuiTableFlags.BordersInnerV)){
            string[] labels=["Today","This week","This month"];
            for(int i=0;i<3;i++){
                ImGui.TableNextColumn();
                var metric=view.Now[i];
                if(ImGui.Selectable(labels[i],haulUnit==i && haulOffset==0)){haulUnit=i;haulOffset=0;}
                ImGui.TextColored(ImGuiColors.ParsedGold,$"{metric.Npc:N0} NPC gil");
                ImGui.TextWrapped($"{metric.Trips:N0} returns · {metric.Units:N0} units");
                if(ImGui.IsItemHovered())ImGui.SetTooltip($"{metric.Jewelry:N0} jewelry gil · {metric.Average:N0} per voyage\n{metric.Historical:N0} older reports included");
            }
            ImGui.EndTable();
        }
        ImGui.SetNextItemWidth(em*6.7f);
        if(ImGui.Combo("##haul-unit",ref haulUnit,"Daily\0Weekly\0Monthly\0"))haulOffset=0;
        ImGui.SameLine();
        ImGui.BeginDisabled(view.Period.From<=today.AddDays(-180));
        if(ImGui.SmallButton("Prev"))haulOffset--;
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(haulOffset>=0);
        if(ImGui.SmallButton("Next"))haulOffset++;
        ImGui.EndDisabled();
        SameLineIfFits(em*12);
        ImGui.TextUnformatted(haulUnit==2?view.Period.From.ToString("MMMM yyyy"):haulUnit==0?view.Period.From.ToString("ddd dd MMM yyyy"):
            $"{view.Period.From:dd MMM yyyy} – {view.Period.Until.AddDays(-1):dd MMM yyyy}");
        SameLineIfFits(em*12);
        ImGui.Checkbox("Include old reports",ref haulOlder);
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Older reports use return time and may predate collection confirmation. Clear this for confirmed collections only.");
        var t=view.Total;
        ImGui.TextWrapped($"{t.Npc:N0} NPC gil · {t.Jewelry:N0} from jewelry · {t.Average:N0} per return · {t.Units:N0} units");
        if(view.Best is {} best)
            ImGui.TextWrapped($"Best haul · {best.Sub} · {best.Fleet} · {best.Value:N0} gil · {best.Local:dd MMM HH:mm}");
        ImGui.TextWrapped($"{t.Trips-t.Historical:N0} confirmed · {t.Historical:N0} older reports · Local time · NPC value before costs");
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Weeks begin Monday in your local time. Sold or moved rewards still count once. Market Board prices and forecasts are excluded.");
        if(view.Period.From<=today.AddDays(-180))
            ImGui.TextWrapped("Partial period · Only the last 180 days of history are available.");
        else if(config.VoyageTrackingStart!=default && view.Period.From<=DateOnly.FromDateTime(config.VoyageTrackingStart.LocalDateTime))
            ImGui.TextWrapped($"History may be partial · Local collection tracking began {config.VoyageTrackingStart.LocalDateTime:g}. Paired records may go back further.");
        if(view.Rows.Length==0){
            ImGui.TextWrapped("No matching returns recorded in this period. Confirmed totals update after Companion collects voyage rewards.");
            return;
        }
        ImGui.SetNextItemWidth(em*10);
        ImGui.Combo("##haul-group",ref haulGroup,"Free companies\0Submarines\0Items\0By day\0Return log\0");
        SameLineIfFits(em*14);
        ImGui.TextDisabled($"{t.Trips:N0} returns · Hover a name for drops");
        string[] headings=["Free company","Submarine","Item","Date","Collected / returned"];
        if(!BeginStockTable("haul-groups-"+haulGroup,[new(headings[haulGroup],13),new("Returns",4),new("Units",4),
            new("NPC gil",7.3f),new("Jewelry gil",7.3f),new("Gil / return",6)],0))return;
        foreach(var row in view.Rows){
            ImGui.TableNextRow();
            StockCell(row.Label);
            if(ImGui.IsItemHovered())ImGui.SetTooltip(row.Label+"\n"+row.Detail);
            if(row.Item>0)ItemRightClick(row.Item);
            StockNumber(row.Total.Trips);
            StockNumber(row.Total.Units);
            StockNumber(row.Total.Npc);
            StockNumber(row.Total.Jewelry);
            StockNumber(row.Total.Average);
        }
        ImGui.EndTable();
    }
}
