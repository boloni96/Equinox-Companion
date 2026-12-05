using Dalamud.Bindings.ImGui;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private int lootSectorSort;
    private readonly Dictionary<uint,double> lootPeakYield = [];
    private sealed record LootOption(LootSector Place,long Hits,long Units,int Rank,int Tanks,int Fit,string Reason)
    {
        public double Frequency => (double)Hits/Place.Records;
        public double Yield => (double)Units/Place.Records;
    }

    private double BestItemYield(uint item)
    {
        double Yield(LootSector s)=>(double)s.Quantities[Array.BinarySearch(s.Items,item)]/s.Records;
        if(planFromLoot && planPoints.Count>0)
            return lootPlacesByItem[item].Where(s=>s.Records>0 && CanTargetSector(s)).Select(Yield).DefaultIfEmpty().Max();
        if (lootPeakYield.TryGetValue(item,out var result)) return result;
        result=lootPlacesByItem[item].Where(s=>s.Records>0)
            .Select(Yield).DefaultIfEmpty().Max();
        return lootPeakYield[item]=result;
    }

    private LootOption[] SortedLootOptions(uint item)
    {
        var known=config.FleetUnlockedSectors.GetValueOrDefault(plannerFc);
        var options=new List<LootOption>();
        foreach(var s in lootPlacesByItem[item])
        {
            var row=Sector(s.Sector);
            int i=Array.BinarySearch(s.Items,item);
            if(i<0 || s.Records<=0) continue;
            var reason=!CanTargetSector(s) ? planPoints.Count==5 ? "No free stop in draft" : "Different sea from draft" :
                plannerVessel.Length>0 && row.RankReq>plannerRank ? $"Needs rank {row.RankReq}" :
                known is {Length:>0} && !known.Contains((byte)s.Sector) ? "Locked for selected FC" : "";
            int fit=reason.Length>0 ? 2 : planPoints.Contains(s.Sector) ? 0 : 1;
            options.Add(new(s,s.Hits[i],s.Quantities[i],row.RankReq,row.CeruleumTankReq,fit,reason));
        }
        return options.OrderBy(o=>o.Fit).ThenByDescending(LootScore).ThenBy(o=>o.Tanks).ThenBy(o=>o.Place.Sector).ToArray();
    }

    private double LootScore(LootOption o)=>lootSectorSort switch { 1=>o.Frequency,2=>-o.Tanks,3=>-o.Rank,_=>o.Yield };

    private void DrawLootSectorComparison()
    {
        if(lootPlacesByItem[lootItem].Skip(1).Any())
        {
            ImGui.SetNextItemWidth(165);
            ImGui.Combo("Sort sectors",ref lootSectorSort,"Target yield\0Drop frequency\0Fewest tanks\0Lowest rank\0");
        }
        var sorted=SortedLootOptions(lootItem);
        if(sorted.Length==0)return;
        var known=config.FleetUnlockedSectors.GetValueOrDefault(plannerFc);
        var first=sorted[0];
        var price=lootSales.GetValueOrDefault(lootItem);
        bool meritTie=sorted.Skip(1).Any(o=>o.Fit==first.Fit && LootScore(o)==LootScore(first));
        bool close=lootSectorSort<=1 && sorted.Skip(1).Any(o=>o.Fit==first.Fit && Math.Abs(LootScore(o)-LootScore(first))<=Math.Abs(LootScore(first))*0.01);
        foreach(var o in sorted)
        {
            var s=o.Place;
            ImGui.PushID((int)s.Sector);
            var label=o.Fit==2 ? o.Reason : o.Fit==0 ? "In draft" : "";
            if(o==first && o.Fit<2 && sorted.Length>1)
            {
                string rankLabel=meritTie ? "Joint first" : close ? (lootSectorSort==1?"Similar frequencies":"Similar yields") : lootSectorSort switch {1=>"Highest frequency",2=>"Fewest tanks",3=>"Lowest rank",_=>"Highest yield"};
                label=label.Length==0?rankLabel:label+" · "+rankLabel;
            }
            ImGui.TextWrapped(LootPlace(s.Sector)+(label.Length>0?" · "+label:""));
            string detail=$"{o.Frequency:P2} of rewards · {o.Yield*100:N2} units/100 · {o.Tanks} C.T · R{o.Rank}";
            void Tooltip()
            {
                if(!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))return;
                string comparison=close && o.Fit==first.Fit && Math.Abs(LootScore(o)-LootScore(first))<=Math.Abs(LootScore(first))*0.01 ? "\nTop options differ by at most 1% on the selected metric." : "";
                string sale=price is {Sales:>0} ? $"\nTarget value: {o.Yield*price.Median:N0} gil per recorded reward at {price.Median:N0} gil/unit." : "";
                string unlock=known is {Length:>0} ? (known.Contains((byte)s.Sector)?"Unlocked for selected FC":"Locked for selected FC") : "FC unlock not recorded";
                string parent=s.From>0 ? $" · unlock from {Sector(s.From).Destination}" : "";
                ImGui.SetTooltip($"{o.Hits:N0} of {s.Records:N0} community rewards contained this item ({o.Frequency:P2}).\n{o.Units:N0} units recorded · {o.Yield*100:N3} units per 100 rewards.{comparison}{sale}\n{unlock}{parent}\nExisting stops and compatible sectors sort first. Rates pool different builds.");
            }
            Tooltip();
            ImGui.TextDisabled(detail); Tooltip();
            DrawLootPlanButton(s,lootItem);
            ImGui.PopID();
        }
    }
}
