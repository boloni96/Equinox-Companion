using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private bool planFromLoot;
    private ILookup<uint,LootSector> lootPlacesByItem = null!;
    private readonly Dictionary<uint,uint> lootTargets = [];
    private string? lootFleetResult;
    private string lootBestFc="",lootBestBoat="";
    private string lootFleetKey = "";

    private bool CanTargetSector(LootSector s) => planPoints.Contains(s.Sector) ||
        planPoints.Count<5 && (planPoints.Count==0 || Sector(s.Sector).Map.RowId==planMap);

    private void LootItemChoice(string label,uint id)
    {
        bool compatible = !planFromLoot || lootPlacesByItem[id].Any(CanTargetSector);
        ImGui.BeginDisabled(!compatible);
        if (ImGui.Selectable(label,lootItem==id))
        {
            lootItem=id;
            if (planFromLoot)
            {
                var options=lootPlacesByItem[id].Where(CanTargetSector).ToArray();
                var place=options.FirstOrDefault(s=>planPoints.Contains(s.Sector)) ?? (options.Length==1 ? options[0] : null);
                if (place!=null)
                {
                    if (!planPoints.Contains(place.Sector))
                    {
                        planMap=Sector(place.Sector).Map.RowId;
                        planPoints.Add(place.Sector);
                    }
                    lootTargets[id]=place.Sector;
                }
            }
        }
        ImGui.EndDisabled();
        if (!compatible && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(planPoints.Count==5 ? "No selected stop drops this item and the route already has five stops." : "This item drops in a different sea.");
    }

    private void DrawLootDraft()
    {
        foreach (var target in lootTargets.Where(x=>!planPoints.Contains(x.Value)).ToArray()) lootTargets.Remove(target.Key);
        ImGui.TextWrapped(planPoints.Count==0 ? "Choose an item to start a route. If it drops in several sectors, choose a sector below." :
            $"{DataManager.GetExcelSheet<SubmarineMap>().GetRow(planMap).Name} · {planPoints.Count}/5 stops");
        foreach (var target in lootTargets)
        {
            ImGui.TextWrapped($"{Sector(target.Value).Location} · {SearchItemName(target.Key)}");
            ImGui.SameLine();
            if (ImGui.SmallButton("Remove target##"+target.Key)) { lootTargets.Remove(target.Key); break; }
        }
        if (planPoints.Count==0) return;
        if (ImGui.SmallButton("Compare fleet for draft")) CompareLootFleet();
        ImGui.SameLine();
        if (ImGui.SmallButton("Clear draft##loot")) { planPoints.Clear(); planName=""; lootTargets.Clear(); }
        if (lootFleetKey!=LootFleetKey() || lootFleetResult==null) return;
        ImGui.TextWrapped(lootFleetResult);
        if (lootBestBoat.Length>0 && ImGui.SmallButton("Open draft for "+lootBestBoat))
        {
            var view=GetFleetView();
            var sub=view?.Index.Direct.GetValueOrDefault(lootBestFc)?.Submarines.FirstOrDefault(x=>x.Name==lootBestBoat);
            var cached=view?.Index.CompanyCaches.GetValueOrDefault(lootBestFc)?.Data.Submarines.FirstOrDefault(x=>x.Name==lootBestBoat);
            if (sub==null && cached==null) { lootFleetKey=""; return; }
            var draft=planPoints;
            var sea=planMap;
            var name=planName;
            OpenVoyagePlanner(lootBestFc,lootBestBoat,sub?.Rank??cached!.Rank,sub?.Parts,cached,sub?.Route);
            planPoints=draft;
            planMap=sea;
            planName=name;
        }
    }

    private string LootFleetKey() => plannerFc+"/"+config.PairingKey.GetHashCode()+"/"+string.Join(",",planPoints);
    private void CompareLootFleet()
    {
        lootBestFc=lootBestBoat="";
        var view=GetFleetView();
        if(view==null){lootFleetKey=LootFleetKey();lootFleetResult="Loading fleet records. Compare again once loaded.";return;}
        var index=view.Index;
        var requiredRank=planPoints.Max(id=>Sector(id).RankReq);
        var points=planPoints.ToArray();
        var rows=points.ToDictionary(id=>id,Sector);
        var port=DataManager.GetExcelSheet<SubmarineExploration>().First(s=>s.StartingPoint && s.Map.RowId==planMap);
        var results=new List<(bool Verified,int Seconds,string Fc,string Name,string Boat,string Route)>();
        foreach(var fc in index.Direct.Keys.Union(index.CompanyCaches.Keys).Where(fc=>plannerFc.Length==0 || fc==plannerFc))
        {
            var unlocked=config.FleetUnlockedSectors.GetValueOrDefault(fc);
            bool verified=unlocked is {Length:>0};
            if(verified && points.Any(id=>!unlocked!.Contains((byte)id))) continue;
            var live=index.Direct.GetValueOrDefault(fc);
            var cache=index.CompanyCaches.GetValueOrDefault(fc);
            foreach(var name in (live?.Submarines.Select(s=>s.Name)??[]).Union(cache?.Data.Submarines.Select(s=>s.Name)??[]))
            {
                var sub=live?.Submarines.FirstOrDefault(s=>s.Name==name);
                var saved=cache?.Data.Submarines.FirstOrDefault(s=>s.Name==name);
                int rank=sub?.Rank??saved?.Rank??0;
                if(rank<requiredRank)continue;
                var parts=sub?.Parts;
                if(parts is not {Length:4} || parts.Contains((ushort)0))
                    parts=saved?.PartItems.Select(x=>(ushort)(x>0 ? DataManager.GetExcelSheet<Item>().GetRowOrDefault((uint)x)?.AdditionalData.RowId??0 : 0)).ToArray();
                if(parts is not {Length:4} || parts.Any(x=>x==0 || !DataManager.GetExcelSheet<SubmarinePart>().TryGetRow(x,out _)))continue;
                var stats=FleetStats((uint)rank,parts);
                var order=OrderFleetRoute(points,stats.Speed,stats.Range);
                if(order.Length==0)continue;
                var from=port;
                int seconds=43200;
                foreach(var id in order)
                {
                    var to=rows[id];
                    seconds+=FleetLeg(from,to,stats.Speed).Seconds+(int)(to.SurveyDurationmin*4200.0/stats.Speed);
                    from=to;
                }
                results.Add((verified,seconds,fc,name,$"{name} · {live?.FcName??cache?.FcName??fc}",string.Join(" → ",order.Select(id=>rows[id].Location.ToString()))));
            }
        }
        lootFleetKey=LootFleetKey();
        var best=results.OrderByDescending(x=>x.Verified).ThenBy(x=>x.Seconds).FirstOrDefault();
        if(results.Count>0) { lootBestFc=best.Fc; lootBestBoat=best.Name; }
        lootFleetResult=results.Count==0 ? "No recorded build can be recommended for these stops with the available rank, parts and FC unlock data." :
            $"Fastest recorded vessel{(plannerFc.Length==0?"":" in selected FC")} · {best.Boat} · {best.Seconds/3600}h {best.Seconds/60%60}m\n{best.Route}"+(best.Verified?"":" · FC unlocks unverified");
    }

    private int lootPriceRevision;
    private string? lootTipKey;
    private string lootTipText="";
    private void HoverVoyageLoot(uint[] points)
    {
        if(points.Length==0 || !ImGui.IsItemHovered())return;
        var key=$"{string.Join(",",points)}/{lootPriceRevision}/{config.VoyageLootReports.LastOrDefault()?.Receipt}";
        if(key==lootTipKey) { ImGui.SetTooltip(lootTipText); return; }
        var text=new System.Text.StringBuilder();
        LoadFleetLoot();
        var stops=config.VoyageLootReports.SelectMany(x=>x.Stops).Where(x=>points.Contains(x.Sector)).ToLookup(x=>x.Sector);
        var items=DataManager.GetExcelSheet<Item>();
        long Vendor(uint id)=>items.GetRowOrDefault(id)?.PriceLow??0;
        long Market(uint id)=>lootSales.GetValueOrDefault(id)?.Median??0;
        var covered=points.Count(id=>stops.Contains(id));
        var sectorData=fleetLoot!.Where(s=>points.Contains(s.Sector)).ToArray();
        if (sectorData.Length==points.Length && sectorData.All(s=>s.Records>0 && s.Items.Length==s.Quantities.Length))
        {
            double npc=0,mixed=0;
            foreach(var sector in sectorData)
                for(int n=0;n<sector.Items.Length;n++)
                {
                    uint item=sector.Items[n];
                    var quantity=(double)sector.Quantities[n]/sector.Records;
                    var vendor=Vendor(item);
                    npc+=quantity*vendor;
                    mixed+=quantity*Math.Max(vendor,Market(item));
                }
            text.AppendLine($"Community estimate · one reward per stop · NPC {npc:N0} gil");
            if(lootSales.Count>0) text.AppendLine($"With priced market drops · {mixed:N0} gil gross · {lootSaleScope}");
        }
        if(SubmarineVoyagePolicy.EstimateLoot(points,stops,Vendor,Market) is {} quote)
        {
            text.AppendLine($"Your recorded average per voyage · NPC {quote.Vendor:N0} gil · best priced sale {quote.Mixed:N0} gil");
            text.AppendLine($"{stops.Count()} sectors · {stops.Sum(g=>g.Count())} recorded sector returns · before tax, fuel and repairs");
        }
        else text.AppendLine($"Personal estimate needs returns · {covered}/{points.Length} sectors recorded");
        var drops=fleetLoot!.Where(s=>points.Contains(s.Sector)).SelectMany(s=>s.Items).Distinct().ToArray();
        void Prices(string title,Func<uint,long> price)
        {
            var sorted=drops.Select(id=>(Id:id,Price:price(id))).Where(x=>x.Price>0).OrderByDescending(x=>x.Price).Take(5).ToArray();
            text.AppendLine(title);
            if(sorted.Length==0)text.AppendLine("No prices recorded");
            foreach(var item in sorted) text.AppendLine($"{SearchItemName(item.Id)} · {item.Price:N0} gil");
        }
        Prices("Top possible NPC sales · gil each",Vendor);
        Prices("Top priced Market Board drops · median gil each",Market);
        if(lootSales.Count==0) text.AppendLine("Check Selling prices to include Market Board values.");
        lootTipKey=key;
        lootTipText=text.ToString().TrimEnd();
        ImGui.SetTooltip(lootTipText);
    }
}
