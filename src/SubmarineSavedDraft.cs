using Lumina.Excel.Sheets;

namespace EquinoxCompanion;

public sealed partial class Plugin
{
    private string savedDraftKey="";
    private DraftRoute savedDraft=null!;
    private string TargetKey(string name)=>config.VoyageSyncScope+"/"+name;

    private void RestoreLootTargets(string name)
    {
        lootTargets.Clear();
        if(name.Length==0 || !config.VoyagePlanLootTargets.TryGetValue(TargetKey(name),out var targets)) return;
        foreach(var pair in targets)
            if(planPoints.Contains(pair.Value)) lootTargets[pair.Key]=pair.Value;
    }

    private DraftRoute OrderedDraft()
    {
        var key=$"{plannerVessel}/{plannerRank}/{string.Join(",",plannerParts)}/{string.Join(",",planPoints)}";
        if(key==savedDraftKey) return savedDraft;
        var stats=FleetStats((uint)plannerRank,plannerParts);
        int range=plannerVessel.Length>0 ? stats.Range : int.MaxValue;
        var points=planPoints.ToArray();
        var rows=points.ToDictionary(id=>id,Sector);
        var port=DataManager.GetExcelSheet<SubmarineExploration>().First(s=>s.StartingPoint && s.Map.RowId==rows[points[0]].Map.RowId);
        rows.Add(port.RowId,port);
        (int Seconds,int Distance) Leg(uint a,uint b)=>FleetLeg(rows[a],rows[b],stats.Speed);
        var order=SubmarineVoyagePolicy.FastestOrder(points,port.RowId,range,Leg);
        bool fits=order.Length>0;
        if(!fits) order=SubmarineVoyagePolicy.FastestOrder(points,port.RowId,int.MaxValue,Leg);
        int Distance(uint[] path)
        {
            int sum=0;
            uint from=port.RowId;
            foreach(var id in path){sum+=Leg(from,id).Distance;from=id;}
            return sum;
        }
        int Minimum(uint[] stops)=>Distance(SubmarineVoyagePolicy.FastestOrder(stops,port.RowId,int.MaxValue,(a,b)=>(Leg(a,b).Distance,0)));
        int rank=points.Max(id=>rows[id].RankReq);
        int minimum=Minimum(points),ceiling=MaximumRange(rank);
        var trims=new List<TrimOption>();
        if(points.Length>1 && (minimum>ceiling || !fits || plannerRank<rank))
            foreach(uint remove in points)
            {
                var left=points.Where(id=>id!=remove).ToArray();
                int need=Minimum(left),lowerRank=left.Max(id=>rows[id].RankReq);
                if(need<=MaximumRange(lowerRank)) trims.Add(new(remove,need,lowerRank));
            }
        savedDraftKey=key;
        return savedDraft=new(order,Distance(order),minimum,rank,ceiling,trims.ToArray());
    }

    private string OrderedDraftLabel(DraftRoute route)=>$"Fastest order · {string.Join(" → ",route.Order.Select(id=>Sector(id).Location.ToString()))} · {route.Distance} range · R{route.Rank}";

    private void SaveOrderedVoyage(bool assign)
    {
        var name=planName.Trim();
        if(name.Length==0 || planPoints.Count==0) return;
        var route=OrderedDraft();
        planPoints=route.Order.ToList();
        config.VoyagePlans[name]=route.Order.ToArray();
        config.VoyagePlanLootTargets[TargetKey(name)]=lootTargets.Where(x=>planPoints.Contains(x.Value)).ToDictionary(x=>x.Key,x=>x.Value);
        if(assign && plannerVessel.Length>0) config.VoyageOrders[plannerFc+"/"+plannerVessel]="Plan · "+name;
        VoyageEdited();
    }
}
