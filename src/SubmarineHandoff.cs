using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using Policy=EquinoxCompanion.SubmarineProgression;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private Policy.Choice? Handoff(string fc)=>Policy.Decode(config.VoyageOrders.GetValueOrDefault(Policy.Key(fc)));
    private void SetHandoff(string fc,Policy.Choice? choice)
    {
        if(Handoff(fc)==choice)return;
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

    private string OjBuildStatus(int rank,ushort[] parts)
    {
        if(rank<Policy.Start)return $"Level to R{Policy.Start}";
        if(parts.Length!=4 || parts.Any(id=>id==0) ||
            !DataManager.GetExcelSheet<SubmarineRank>().TryGetRow((uint)rank,out var bonus))return "Verify build";
        var definitions=DataManager.GetExcelSheet<SubmarinePart>();
        int cost=0,surveillance=bonus.SurveillanceBonus,retrieval=bonus.RetrievalBonus,favor=bonus.FavorBonus;
        foreach(var id in parts){
            if(!definitions.TryGetRow(id,out var part)||part.Rank>rank)return "Verify build";
            cost+=part.Components;
            surveillance+=part.Surveillance;retrieval+=part.Retrieval;favor+=part.Favor;
        }
        if(cost>bonus.Capacity)return "Check capacity";
        var limits=OJRequirements();
        if(limits.Length!=5)return "Check OJ thresholds";
        if(!Policy.Fits(surveillance,retrieval,favor,limits)){
            var gaps=new List<string>();
            if(surveillance<limits[1])gaps.Add("Surv +"+(limits[1]-surveillance));
            if(retrieval<limits[3])gaps.Add("Retr +"+(limits[3]-retrieval));
            if(favor<limits[4])gaps.Add("Favor +"+(limits[4]-favor));
            return string.Join(" · ",gaps);
        }
        var stats=FleetStats((uint)rank,parts);
        return OrderFleetRoute(PopularVoyagePlans["Fight Club · OJ"],stats.Speed,stats.Range).Length==2 ? "" : "Needs range";
    }

    // Resolve again after collecting XP. Never write the effective route over a vessel's saved mode.
    private unsafe string LiveHandoff(string fc,string name,string mode,bool remember=false)
    {
        var strategy=Handoff(fc);
        if(mode!=Policy.Best && (!Policy.Leveling(mode) || strategy==null))return mode;
        var preferred=strategy.GetValueOrDefault();
        var housing=HousingManager.Instance();
        if(housing==null || housing->WorkshopTerritory==null)return mode;
        var workshop=housing->WorkshopTerritory;
        var fleet=new List<Policy.Boat>(4);
        Policy.Boat? current=null;
        for(int slot=0;slot<workshop->Submersible.Data.Length;slot++){
            ref var v=ref workshop->Submersible.Data[slot];
            if(v.RegisterTime==0 || string.IsNullOrWhiteSpace(v.NameString))continue;
            var order=Order(fc,v.NameString);
            bool fit=Policy.Leveling(order) && v.RankId>=Policy.Start &&
                AvailableRoute(PopularVoyagePlans["Fight Club · OJ"],v.RankId) &&
                OjBuildStatus(v.RankId,[v.HullId,v.SternId,v.BowId,v.BridgeId]).Length==0;
            var boat=new Policy.Boat(slot,(uint)v.RegisterTime,v.RankId,order,fit);
            fleet.Add(boat);
            if(v.NameString==name)current=boat;
        }
        if(current==null)return mode;
        if(mode!=Policy.Best){
            if(!preferred.Weekly && remember){
                var selected=Policy.Pick(fleet,preferred);
                if(selected.Registration!=0 && selected!=preferred)SetHandoff(fc,selected);
            }
            mode=Policy.Role(fleet,preferred,current,CurrentSubCap(),DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            if(mode!=Policy.Best)return mode;
        }
        ref var sub=ref workshop->Submersible.Data[current.Slot];
        if(!DataManager.GetExcelSheet<SubmarineRank>().TryGetRow((uint)current.Rank,out var rank))return mode;
        var fitted=new ushort[]{sub.HullId,sub.SternId,sub.BowId,sub.BridgeId};
        // Re-check actual FC unlocks here even if the recorded preview is out of date.
        return BestGilOrder(RankGilPlans(rank,fc,fitted),p=>AvailableRoute(p.Points,current.Rank));
    }
}
