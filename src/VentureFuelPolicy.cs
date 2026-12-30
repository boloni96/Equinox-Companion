using A=EquinoxCompanion.SubmarineJobOptimizer;
using B=EquinoxCompanion.SubmarineBuildSearch;
using P=EquinoxCompanion.SubmarineProgression;
using V=EquinoxCompanion.SubmarineVoyagePolicy;

namespace EquinoxCompanion;

internal static class VentureFuelPolicy
{
    internal sealed record Tables(B.Level[] Levels,A.Chart Chart,Dictionary<uint,int> Fuel);
    internal sealed record TankVessel(string Fc,P.Boat Boat,ushort[] Parts,string Order,uint[] Assigned,
        byte[] Open,byte Milestone,uint[] Last,uint[] Older,bool Current);
    internal sealed class TankForecast
    {
        internal readonly Dictionary<string,(double Daily,int Ships,int Unknown,int Estimated)> ByFc=[];
        internal (double Daily,int Ships,int Unknown,int Estimated) Total;
    }

    // Worker only. Each input is a managed snapshot of the fleet and game sheets.
    internal static TankForecast Compute(Tables tables,TankVessel[] ships)
    {
        var result=new TankForecast();
        var sites=tables.Chart.Sites.ToDictionary(s=>s.Id);
        var ports=tables.Chart.Sites.Where(s=>s.XP==0).ToDictionary(s=>s.Map);
        foreach(var ship in ships)
        {
            if(!P.Enabled(ship.Boat))continue;
            var total=result.ByFc.GetValueOrDefault(ship.Fc);
            (double Daily,bool Estimated) rate;
            try{rate=VentureTankRate(tables,ship,sites,ports);}
            catch(Exception){rate=default;} // An unreadable ship must not discard other FCs.
            if(rate.Daily>0)
            {
                total.Daily+=rate.Daily;total.Ships++;
                if(rate.Estimated)total.Estimated++;
            }
            else total.Unknown++;
            result.ByFc[ship.Fc]=total;
        }
        foreach(var total in result.ByFc.Values)
        {
            result.Total.Daily+=total.Daily;
            result.Total.Ships+=total.Ships;
            result.Total.Unknown+=total.Unknown;
            result.Total.Estimated+=total.Estimated;
        }
        return result;
    }

    private static (double Daily,bool Estimated) VentureTankRate(Tables tables,TankVessel ship,
        Dictionary<uint,A.Site> sites,Dictionary<uint,A.Site> ports)
    {
        var fuel=tables.Fuel;
        int rank=ship.Boat.Rank;
        if(rank<=0 || rank>=tables.Levels.Length || !SubmarineExchange.Valid(ship.Parts))return default;
        var level=tables.Levels[rank];
        var parts=ship.Parts.Select(id=>tables.Chart.Parts[id]).ToArray();
        if(level.Rank!=rank || parts.Any(p=>p.Rank>rank || p.Id==0) || parts.Sum(p=>p.Cost)>level.Capacity)return default;
        int speed=Math.Max(1,level.Speed+parts.Sum(p=>p.Speed)),range=level.Range+parts.Sum(p=>p.Range);
        bool Open(byte id)=>ship.Open.Contains(id);
        int Required(uint id)=>sites.TryGetValue(id,out var s)?s.Rank:int.MaxValue;
        (int Seconds,int Distance) Leg(uint from,uint to)
        {
            var b=sites[to];
            var leg=SubmarineForecast.Leg(sites[from].Position,b.Position,b.Distance,speed);
            return (leg.Seconds+(int)(b.Minutes*4200d/speed),leg.Distance);
        }
        bool Legal(uint[] route)=>route.Length is >=1 and <=5 && route.Distinct().Count()==route.Length &&
            route.All(id=>fuel.ContainsKey(id) && Required(id)<=rank && sites[id].Map==sites[route[0]].Map);
        int Seconds(uint[] route)
        {
            if(!Legal(route))return 0;
            uint from=ports[sites[route[0]].Map].Id;
            int seconds=43_200,left=range;
            foreach(uint to in route)
            {
                var leg=Leg(from,to);
                if((left-=leg.Distance)<0)return 0;
                seconds+=leg.Seconds;
                from=to;
            }
            return seconds;
        }

        uint[] route=[];
        if(P.Leveling(ship.Order))
        {
            // Mirror BuildFleetSuggestions and SuggestFleetRoute. Search every reachable
            // sector, prioritizing the next slot, a new map and other discovery paths.
            bool unlock=ship.Order=="Level up + unlock";
            byte stop=unlock?V.SlotProgressStop(ship.Milestone,(uint)rank,Open,Required):(byte)0;
            int Goal(A.Site s)
            {
                if(!unlock)return 0;
                if(s.Id==stop)return 3;
                var children=V.CurrentUnlockTargets(s.Id,(uint)rank,Open,Required).ToArray();
                return children.Any(id=>sites[id].Map!=s.Map)?2:children.Length>0?1:0;
            }
            var options=sites.Values.Where(s=>s.XP>0 && s.Rank<=rank && s.Id<=255 && Open((byte)s.Id) &&
                    fuel.ContainsKey(s.Id) && ports.ContainsKey(s.Map))
                .Select(s=>(Site:s,Travel:Leg(ports[s.Map].Id,s.Id),Goal:Goal(s)))
                .Where(t=>t.Travel.Distance<=range).OrderByDescending(t=>t.Goal)
                .ThenByDescending(t=>t.Site.XP).ThenBy(t=>t.Travel.Seconds).ThenBy(t=>t.Site.Id).ToArray();
            var target=options.FirstOrDefault(t=>t.Goal>0).Site;
            double best=0;
            foreach(var sea in options.Select(t=>t.Site).GroupBy(s=>s.Map))
            {
                if(target!=null && target.Map!=sea.Key)continue;
                var rows=sea.Prepend(ports[sea.Key]).Select(s=>(s.Id,s.XP,Fuel:fuel.GetValueOrDefault(s.Id))).ToArray();
                var legs=new (int Seconds,int Range)[rows.Length,rows.Length];
                for(int i=0;i<rows.Length;i++)
                    for(int j=1;j<rows.Length;j++)legs[i,j]=Leg(rows[i].Id,rows[j].Id);
                var candidate=V.FindPlannerRoute(rows,legs,target==null?[]:[target.Id],range,int.MaxValue,int.MaxValue);
                int duration=Seconds(candidate);
                if(duration<=0)continue;
                double xp=(double)candidate.Sum(id=>sites[id].XP)/duration;
                if(xp>best){best=xp;route=candidate;}
            }
        }
        else if(Legal(ship.Assigned) && ship.Assigned.All(id=>id<=255 && Open((byte)id)))
            route=V.FastestOrder(ship.Assigned,ports[sites[ship.Assigned[0]].Map].Id,range,Leg);

        int seconds=Seconds(route);
        bool estimated=!ship.Current || !route.SequenceEqual(ship.Last);
        if(seconds<=0)
        {
            // Redeploy repeats the recorded order. A legal prior voyage is also
            // a budget estimate when a changed order requires a different build.
            route=ship.Last;
            seconds=Seconds(route);
            estimated=!ship.Current || ship.Order!="Redeploy";
            if(seconds<=0){route=ship.Older;seconds=Seconds(route);estimated=true;}
        }
        return seconds>0?(route.Sum(id=>fuel[id])*86_400d/seconds,estimated):default;
    }
}
