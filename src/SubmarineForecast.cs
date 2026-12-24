using System.Numerics;
using static EquinoxCompanion.SubmarineSales;

namespace EquinoxCompanion;

// Numerical projection only. All inputs are snapshots, with no native game reads on the worker.
internal static class SubmarineForecast
{
    internal readonly record struct Sample(long Count,long Hits,long Units)
    {
        internal double Frequency=>Count>0?(double)Hits/Count:0;
        internal double PerHit=>Hits>0?(double)Units/Hits:0;
        internal double Yield=>Count>0?(double)Units/Count:0;
    }
    internal sealed record Drop(Item Item,Sample Community,Sample Personal);
    internal sealed record Stop(uint Id,uint Port,string Label,int Rank,int Tanks,int Survey,int Distance,Vector3 Position,
        int[] Limits,Drop[] Drops);
    internal sealed record Boat(string Key,string Label,string Fc,string World,int Rank,ushort[] Parts,int Speed,int Range,
        int Surveillance,int Retrieval,int Favor,int Slot,uint Registration,long Due,int[] Kits,HashSet<uint> Unlocked,uint[] Assigned);
    internal sealed record Plan(string Name,uint[] Points);
    internal sealed record Trip(Plan Plan,uint[] Order,int Seconds,int Tanks,int Range,int Samples,int LowRetrieval,
        Dictionary<uint,double> Units,int PersonalStops)
    {
        internal double PerDay=>86400d/Seconds;
    }
    internal sealed record Return(Trip Trip,double Npc,double Board,double Fallback,double Fees,double Fuel,
        double Kits,double? Repair,int Learned,int Missing,int Limited,double Potential)
    {
        internal double Gross=>Board+Fallback;
        internal double? Net=>Gross-Fees-Fuel-Repair;
        internal double Score=>Net??(Gross-Fees-Fuel);
    }
    internal sealed record Suggestion(Boat Sub,Return? Best);
    internal sealed record Supply(Dictionary<(string World,uint Id),Demand> Rows,
        Dictionary<(string Key,uint Id),double> Assigned,int Covered,int Planned)
    {
        internal Demand Get(string world,uint item)=>Rows.GetValueOrDefault((world,item))??new(0,0,null);
    }
    internal sealed record Inputs(Dictionary<uint,Item> Items,Dictionary<uint,Stop> Stops,Boat[] Fleet,Boat? Preview,
        Plan[] Plans,Plan? Draft,SubmarineWear Wear,Dictionary<(string World,uint Id),MarketSearch.LootPrices> Prices,
        Costs Cost,bool Personal,bool Strict);
    internal sealed record Report(Inputs Input,Stock Stock,Sale[] Sales,Supply Supply,Suggestion[] Fleet,Return[] Preview,string DraftIssue)
    {
        internal SubmarineLedger.Return[] Returns {get;init;}=[];
    }

    internal static Drop[] Observations(uint[] ids,long records,long[] hits,long[] units,VoyageLootStop[] personal,
        IReadOnlyDictionary<uint,Item> catalog)
    {
        var result=new List<Drop>();
        foreach(var id in ids.Concat(personal.SelectMany(s=>s.Items.Keys)).Distinct()){
            if(!catalog.TryGetValue(id,out var item))continue;
            int i=Array.IndexOf(ids,id);
            var data=i>=0 && i<hits.Length && i<units.Length?new Sample(records,hits[i],units[i]):default;
            var actual=new Sample(personal.Length,personal.Count(p=>p.Items.GetValueOrDefault(id)>0),
                personal.Sum(p=>(long)p.Items.GetValueOrDefault(id)));
            result.Add(new(item,data,actual));
        }
        return result.ToArray();
    }

    internal static (int Seconds,int Distance) Leg(Vector3 from,Vector3 to,int distance,int speed)
    {
        var length=Vector3.Distance(from,to);
        return ((int)(length*3990/(speed*100)*60),(int)(length*.035f)+distance);
    }

    internal static Trip? Evaluate(Inputs data,Boat boat,Plan plan,bool requireLoot,out string issue)
    {
        issue="Invalid or unknown sectors";
        var points=plan.Points;
        if(boat.Speed<1 || points.Length is <1 or >5 || points.Any(id=>id==0 || !data.Stops.TryGetValue(id,out var stop) || stop.Drops.Length==0))return null;
        var stops=data.Stops;
        var port=stops[points[0]].Port;
        if(!stops.ContainsKey(port) || points.Any(id=>stops[id].Port!=port))return null;
        if(points.Any(id=>stops[id].Rank>boat.Rank)){issue="Requires a higher rank";return null;}
        if(points.Any(id=>!boat.Unlocked.Contains(id))){issue="Locked or not yet confirmed in this FC";return null;}
        int low=0;
        foreach(var point in points){
            var s=stops[point];
            if(s.Limits.Length!=5){issue="Loot thresholds unknown";return null;}
            if(boat.Retrieval<s.Limits[3])low++;
            if(requireLoot && (boat.Surveillance<s.Limits[1] || boat.Favor<s.Limits[4] || data.Strict && low>0)){
                issue=$"{s.Label} needs T3 {s.Limits[1]}, favor {s.Limits[4]}"+(data.Strict?$", retrieval {s.Limits[3]}":"");
                return null;
            }
        }
        (int Seconds,int Distance) Travel(uint a,uint b)=>Leg(stops[a].Position,stops[b].Position,stops[b].Distance,boat.Speed);
        var order=SubmarineVoyagePolicy.FastestOrder(points,port,boat.Range,Travel);
        if(order.Length==0){issue="Insufficient range or duplicate stops";return null;}
        int seconds=43200,tanks=0,range=0,own=0,records=0;
        uint prev=port;
        var quantities=new Dictionary<uint,double>();
        foreach(var point in order){
            var leg=Travel(prev,point);
            var s=stops[point];
            seconds+=leg.Seconds+(int)(s.Survey*4200d/boat.Speed);
            range+=leg.Distance;
            tanks+=s.Tanks;
            prev=point;
            bool local=data.Personal && s.Drops[0].Personal.Count>0;
            if(local){own++;records+=(int)s.Drops[0].Personal.Count;}
            if(!local && s.Drops.All(d=>d.Community.Count==0)){issue="No drop observations";return null;}
            foreach(var d in s.Drops){
                double amount=(local?d.Personal:d.Community).Yield;
                if(amount>0)quantities[d.Item.Id]=quantities.GetValueOrDefault(d.Item.Id)+amount;
            }
        }
        issue="";
        return new(plan,order,seconds,tanks,range,records,low,quantities,own);
    }

    internal static Supply FleetSupply(Inputs data,Stock stock)
    {
        var held=stock.Supply();
        var incoming=new Dictionary<(string World,uint Id),double>();
        var assigned=new Dictionary<(string Key,uint Id),double>();
        int planned=0,covered=0;
        foreach(var boat in data.Fleet.DistinctBy(b=>b.Key)){
            if(boat.Assigned.Length==0 || boat.World.Length==0)continue;
            planned++;
            // Also include leveling routes here. Their projected units are approximate
            // when only community data (all builds pooled) is available.
            var trip=Evaluate(data,boat,new("Assigned",boat.Assigned),false,out _);
            if(trip==null)continue;
            covered++;
            foreach(var (id,qty) in trip.Units){
                if(!data.Items[id].Market)continue;
                var key=(boat.World,id);
                assigned[(boat.Key,id)]=qty*trip.PerDay;
                incoming[key]=incoming.GetValueOrDefault(key)+qty*trip.PerDay;
            }
        }
        var rows=held.Keys.Union(incoming.Keys).Union(data.Prices.Keys).ToDictionary(k=>k,
            k=>new Demand(held.GetValueOrDefault(k),incoming.GetValueOrDefault(k),data.Prices.GetValueOrDefault(k)));
        return new(rows,assigned,covered,planned);
    }

    internal static Return Estimate(Inputs data,Supply supply,Boat boat,Trip trip)
    {
        double npc=0,board=0,fallback=0,fees=0,potential=0;
        int missing=0,limited=0;
        foreach(var (id,units) in trip.Units){
            var item=data.Items[id];
            double qty=units*trip.PerDay;
            npc+=item.Vendor*qty;
            var demand=supply.Get(boat.World,id);
            if(item.Market && demand.Price is {Median:>0,Sales:>0} price){
                double after=data.Cost.AfterFee(price.Median);
                if(after>item.Vendor){
                    potential+=qty*price.Median;
                    double room=demand.OpenUnits(data.Cost,supply.Assigned.GetValueOrDefault((boat.Key,id)));
                    double sold=Math.Min(qty,room);
                    if(demand.SoldPerDay==null)missing++;
                    else if(sold<qty)limited++;
                    board+=sold*price.Median;
                    fees+=sold*(price.Median-after);
                    qty-=sold;
                }
            }else if(item.Market)missing++;
            fallback+=qty*item.Vendor;
        }
        var services=data.Wear.Forecast(boat.Fc,boat.Slot,boat.Registration,boat.Parts,trip.Order,boat.Due,boat.Kits);
        double kits=services.Sum(s=>(double)s.Kits/(s.Samples>0?Math.Max(1,s.Interval):Math.Max(1,data.Cost.Interval)))*trip.PerDay;
        double? unit=data.Cost.Kit>=0?data.Cost.Kit:
            data.Prices.GetValueOrDefault((boat.World,10373u)) is {Median:>0,Sales:>0} quote?quote.Median:null;
        return new(trip,npc,board,fallback,fees,trip.Tanks*trip.PerDay*Math.Max(0,data.Cost.Tank),kits,
            kits*unit,services.Count(s=>s.Samples>0),missing,limited,potential);
    }

    internal static Report Calculate(Inputs data,Stock stock)
    {
        var supply=FleetSupply(data,stock);
        var sales=stock.Rows.Select(h=>Value(h,data.Prices.GetValueOrDefault((h.Page.Owner.World,h.Item.Id)),data.Cost)).ToArray();
        var candidates=data.Plans.Concat(data.Stops.Values.Where(s=>s.Drops.Length>0)
            .Select(s=>new Plan(s.Label,[s.Id]))).ToArray();
        Return[] Compare(Boat boat,bool preview){
            var rows=new List<Return>();
            if(preview && data.Draft is {} draft && Evaluate(data,boat,draft,true,out _) is {} selected)
                rows.Add(Estimate(data,supply,boat,selected));
            foreach(var plan in candidates){
                if(plan.Points.Length==1 && !boat.Unlocked.Contains(plan.Points[0]))continue;
                if(Evaluate(data,boat,plan,true,out _) is {} trip)rows.Add(Estimate(data,supply,boat,trip));
            }
            return rows.OrderByDescending(r=>r.Score).ThenBy(r=>r.Trip.Seconds).ToArray();
        }
        var suggestions=data.Fleet.Select(b=>new Suggestion(b,Compare(b,false).FirstOrDefault())).ToArray();
        var preview=data.Preview is {} sub?Compare(sub,true):Array.Empty<Return>();
        string issue="";
        if(data.Draft!=null && data.Preview!=null)Evaluate(data,data.Preview,data.Draft,true,out issue);
        return new(data,stock,sales,supply,suggestions,preview,issue);
    }
}
