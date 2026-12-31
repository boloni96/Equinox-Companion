using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using Policy=EquinoxCompanion.SubmarineProgression;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private Policy.Choice? Handoff(string fc)=>Policy.Decode(config.VoyageOrders.GetValueOrDefault(Policy.Key(fc)));
    private void SetHandoff(string fc,Policy.Choice? choice)
    {
        if(!Policy.HasCompany(fc) || Handoff(fc)==choice)return;
        config.MissingVoyageSpares.Remove(fc);
        weeklyPartNotes.Remove(fc);
        config.VoyageOrders[Policy.Key(fc)]=choice is {} pin ? Policy.Encode(pin) : "Off";
        VoyageEdited();
    }

    private int[]? ojRequirements;
    private int[] OJRequirements()
    {
        if(ojRequirements!=null)return ojRequirements;
        LoadFleetLoot();
        var points=PopularVoyagePlans["Fight Club · OJ"];
        var sectors=fleetLoot!.Where(s=>points.Contains(s.Sector)&&s.Breakpoints.Length==5).ToArray();
        return ojRequirements=sectors.Length!=points.Length ? [] :
            Enumerable.Range(0,5).Select(i=>sectors.Max(s=>s.Breakpoints[i])).ToArray();
    }

    private int? ojMinimumRange;
    private int OjMinimumRange()
    {
        if(ojMinimumRange is {} known)return known;
        var points=PopularVoyagePlans["Fight Club · OJ"];
        var sheet=DataManager.GetExcelSheet<SubmarineExploration>();
        var o=sheet.GetRow(points[0]);
        var j=sheet.GetRow(points[1]);
        var port=sheet.First(r=>r.StartingPoint && r.Map.RowId==o.Map.RowId);
        // Range is independent of speed. Consider both orders, just like dispatch.
        int Range(SubmarineExploration a,SubmarineExploration b)=>
            FleetLeg(port,a,100).Distance+FleetLeg(a,b,100).Distance;
        int required=Math.Min(Range(o,j),Range(j,o));
        ojMinimumRange=required;
        return required;
    }

    private Policy.BuildCheck OjBuildStatus(int rank,ushort[] parts)
    {
        if(rank<Policy.Start)return new($"Level to R{Policy.Start}");
        if(parts.Length!=4 || parts.Any(id=>id==0) ||
            !DataManager.GetExcelSheet<SubmarineRank>().TryGetRow((uint)rank,out var bonus))return new("Verify build");
        var definitions=DataManager.GetExcelSheet<SubmarinePart>();
        int cost=0,surveillance=bonus.SurveillanceBonus,retrieval=bonus.RetrievalBonus,favor=bonus.FavorBonus;
        foreach(var id in parts){
            if(!definitions.TryGetRow(id,out var part)||part.Rank>rank)return new("Verify build");
            cost+=part.Components;
            surveillance+=part.Surveillance;retrieval+=part.Retrieval;favor+=part.Favor;
        }
        if(cost>bonus.Capacity)return new($"Capacity {cost}/{bonus.Capacity} · Fit lighter parts");
        var gates=Policy.CheckOjStats(surveillance,retrieval,favor,OJRequirements());
        if(!gates.Ready && !gates.NeedsParts)return gates;
        int gap=OjMinimumRange()-FleetStats((uint)rank,parts).Range;
        return gap<=0?gates:new((gates.Ready?"":gates.Reason+" · ")+$"Range +{gap}",true);
    }

    // Resolve again after collecting XP. Never write the effective route over a vessel's saved mode.
    private unsafe string LiveHandoff(string fc,string name,string mode,bool remember=false)
    {
        var strategy=Handoff(fc);
        if(mode=="Off" || (strategy==null && mode!=Policy.Best))return mode;
        var housing=HousingManager.Instance();
        if(housing==null || housing->WorkshopTerritory==null)return mode;
        var workshop=housing->WorkshopTerritory;
        var fleet=new List<Policy.Boat>(4);
        Policy.Boat? current=null;
        for(int slot=0;slot<workshop->Submersible.Data.Length;slot++){
            ref var v=ref workshop->Submersible.Data[slot];
            if(v.RegisterTime==0 || string.IsNullOrWhiteSpace(v.NameString))continue;
            var order=Order(fc,v.NameString);
            bool fit=strategy!=null && order!="Off" && v.RankId>=Policy.Start &&
                AvailableRoute(PopularVoyagePlans["Fight Club · OJ"],v.RankId) &&
                OjBuildStatus(v.RankId,[v.HullId,v.SternId,v.BowId,v.BridgeId]).Ready;
            var boat=new Policy.Boat(slot,(uint)v.RegisterTime,v.RankId,order,fit);
            fleet.Add(boat);
            if(v.NameString==name)current=boat;
        }
        if(current==null)return mode;
        if(strategy is {} preferred){
            var rotation=Policy.PlanFleet(fleet,preferred,CurrentSubCap(),DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            if(rotation.Active && !preferred.Weekly && remember){
                var selected=Policy.Pick(fleet,preferred);
                if(selected.Registration!=0 && selected!=preferred)SetHandoff(fc,selected);
            }
            mode=rotation.Order(current);
            if(mode!=Policy.Best)return mode;
        }
        ref var sub=ref workshop->Submersible.Data[current.Slot];
        if(!DataManager.GetExcelSheet<SubmarineRank>().TryGetRow((uint)current.Rank,out var rank))return mode;
        var fitted=new ushort[]{sub.HullId,sub.SternId,sub.BowId,sub.BridgeId};
        // Re-check actual FC unlocks here even if the recorded preview is out of date.
        return BestGilOrder(RankGilPlans(rank,fc,fitted),p=>AvailableRoute(p.Points,current.Rank));
    }
}
