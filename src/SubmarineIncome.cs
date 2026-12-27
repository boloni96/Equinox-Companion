using A=EquinoxCompanion.SubmarineJobOptimizer;
using F=EquinoxCompanion.SubmarineForecast;
using L=EquinoxCompanion.SubmarineLedger;
using M=EquinoxCompanion.SubmarineMilestones;
using P=EquinoxCompanion.SubmarineProgression;

namespace EquinoxCompanion;

// A return belongs to the route sailed, at the rank and with the parts used
// before the reward. The next job is chosen only after applying that reward.
internal static class SubmarineIncome
{
    internal sealed record Window(string Label,long From,long Until)
    {
        internal double Days=>(Until-From)/86400d;
        internal bool Contains(long at)=>at>=From && at<Until;
    }
    internal static Window[] Windows(DateTimeOffset now,bool calendar)
    {
        var time=now.LocalDateTime;
        var week=time.Date.AddDays(7-((int)time.DayOfWeek+6)%7);
        var month=new DateTime(time.Year,time.Month,1).AddMonths(1);
        var year=new DateTime(time.Year+1,1,1);
        static long Stamp(DateTime date)=>new DateTimeOffset(date).ToUnixTimeSeconds();
        Window Range(string label,DateTime start,DateTime end)=>new(label,
            calendar?Stamp(start):now.ToUnixTimeSeconds(),Stamp(end));
        var start=calendar?year:time;
        var windows=new List<Window>{
            Range("Next week",week,(calendar?week:time).AddDays(7)),
            Range("Next month",month,(calendar?month:time).AddMonths(1)),
            Range("Next year",year,start.AddYears(1))
        };
        // Always offset the original date. Repeated AddMonths would drift
        // after February for a forecast opened on the 29th, 30th or 31st.
        for(int i=0;i<12;i++){
            var from=start.AddMonths(i);
            windows.Add(new(from.ToString(calendar?"MMM yyyy":"dd MMM yy"),
                i==0?windows[2].From:Stamp(from),Stamp(start.AddMonths(i+1))));
        }
        return windows.ToArray();
    }

    internal sealed record Company(string Fc,string Name,string Person,string World,string[] Names,M.Input Data)
    {
        internal string Operators {get;init;}="";
        internal string Source {get;init;}="";
    }
    internal sealed record Input(long Now,Window[] Windows,F.Inputs Economy,Company[] Companies,
        VoyageHaul[] Hauls,VoyageLootReport[] Reports,bool Older);
    internal sealed class Amount
    {
        internal int Returns,Missing,Personal,Farm,New77,NewCap;
        internal double Npc,LastWeek,Tanks,Kits,Expense;
        internal bool UnknownCost;
        internal double? Net=>UnknownCost || Missing>0?null:Npc-Expense;
        internal void Add(Amount other)
        {
            Returns+=other.Returns;Missing+=other.Missing;Personal+=other.Personal;Farm+=other.Farm;
            New77+=other.New77;NewCap+=other.NewCap;Npc+=other.Npc;LastWeek+=other.LastWeek;
            Tanks+=other.Tanks;Kits+=other.Kits;Expense+=other.Expense;UnknownCost|=other.UnknownCost;
        }
    }
    internal sealed class Vessel(Company company,int index,int periods,long delay)
    {
        internal readonly Company Company=company;
        internal readonly M.Entry Initial=company.Data.Crew[index];
        internal readonly string Name=company.Names[index];
        internal readonly long Delay=delay;
        internal readonly Amount[] Totals=Enumerable.Range(0,periods).Select(_=>new Amount()).ToArray();
        internal readonly int[] Ranks=Enumerable.Repeat(company.Data.Crew[index].Boat.Rank,periods).ToArray();
        internal readonly string[] LastRoute=Enumerable.Repeat("",periods).ToArray();
        internal string Problem="",FirstRoute="";
        internal bool Enabled=>P.Enabled(Initial.Boat);
    }
    internal sealed record Result(long Now,Window[] Windows,Vessel[] Ships,int Samples,int Older,int Timed);
    internal static Amount[] Sum(IEnumerable<Vessel> ships,int count)
    {
        var sums=Enumerable.Range(0,count).Select(_=>new Amount()).ToArray();
        foreach(var ship in ships)
            for(int i=0;i<count;i++)sums[i].Add(ship.Totals[i]);
        return sums;
    }

    private static string Key(uint[] route)=>string.Join(",",route.Order());
    private sealed class Mean
    {
        private double total;
        private int count;
        internal void Add(double value){total+=value;count++;}
        // Five prior voyages stop one lucky jewelry drop from setting a year's rate.
        internal double Blend(double? prior)=>prior is double p?(total+5*p)/(count+5):total/count;
    }
    private readonly record struct Yield(double? Npc,bool Personal,int Tanks);
    private sealed class History
    {
        private readonly Dictionary<string,Mean> routes=[];
        private readonly Dictionary<uint,Mean> sectors=[];
        private readonly Dictionary<string,long> lags=[];
        private readonly HashSet<(string Fc,uint Reg,long At)> collected=[];
        private readonly HashSet<(string Fc,string Name,long At)> byName=[];
        private readonly long median;
        internal readonly int Samples,Older,Timed;
        internal History(Input input)
        {
            var companies=input.Companies.Select(c=>c.Fc).ToHashSet();
            var reports=input.Reports.DistinctBy(r=>r.Receipt).ToDictionary(r=>r.Receipt);
            var delays=new List<(string Fc,long Seconds)>();
            var prices=input.Economy.Items;
            double? Total(Dictionary<uint,int> items)
            {
                double value=0;
                if(items.Count==0)return null;
                foreach(var (id,n) in items){
                    if(n<=0 || !prices.TryGetValue(id%L.Hq,out var item))return null;
                    value+=(double)item.Vendor*n;
                }
                return value;
            }
            foreach(var h in input.Hauls.OrderBy(h=>h.Historical).DistinctBy(h=>h.Receipt)){
                if(L.Parse(h.Receipt) is not {} id || !companies.Contains(id.Fc) || id.Returned>input.Now)continue;
                if(!uint.TryParse(h.Receipt.Split('/')[1],out uint reg))continue;
                collected.Add((id.Fc,reg,id.Returned));byName.Add((id.Fc,id.Vessel,id.Returned));
                long at=h.At.ToUnixTimeSeconds();
                if(at>input.Now || at<input.Now-8*P.Week || h.Historical && !input.Older)continue;
                if(!h.Historical && at>=id.Returned)delays.Add((id.Fc,at-id.Returned));
                if(!reports.TryGetValue(h.Receipt,out var report) || report.Stops.Length is <1 or >5 ||
                    Total(h.Items) is not double value)continue;
                var points=report.Stops.Select(s=>s.Sector).ToArray();
                if(points.Contains(0u) || points.Distinct().Count()!=points.Length)continue;
                var key=Key(points);
                if(!routes.TryGetValue(key,out var exact))routes[key]=exact=new();
                exact.Add(value);Samples++;if(h.Historical)Older++;
                foreach(var stop in report.Stops){
                    if(Total(stop.Items) is not double npc)continue;
                    if(!sectors.TryGetValue(stop.Sector,out var sample))sectors[stop.Sector]=sample=new();
                    sample.Add(npc);
                }
            }
            static long Median(IEnumerable<long> values)
            {
                var a=values.Order().ToArray();
                return a.Length==0?0:(a[(a.Length-1)/2]+a[a.Length/2])/2;
            }
            Timed=delays.Count;
            median=Median(delays.Select(d=>d.Seconds));
            foreach(var group in delays.GroupBy(d=>d.Fc).Where(g=>g.Count()>=3))
                lags[group.Key]=Median(group.Select(d=>d.Seconds));
        }
        internal long Delay(string fc)=>lags.GetValueOrDefault(fc,median);
        internal bool AlreadyPaid(Vessel ship)=>ship.Initial.Boat.Registration>0?
            collected.Contains((ship.Company.Fc,ship.Initial.Boat.Registration,ship.Initial.Return)):
            byName.Contains((ship.Company.Fc,ship.Name,ship.Initial.Return));

        internal Yield Estimate(F.Inputs economy,uint[] points,double? benchmark)
        {
            if(points.Length is <1 or >5 || points.Contains(0u) || points.Distinct().Count()!=points.Length)
                return new(null,false,-1);
            routes.TryGetValue(Key(points),out var exact);
            double? baseline=0;
            bool local=false;
            int tanks=0;
            foreach(var id in points){
                var stop=economy.Stops.GetValueOrDefault(id);
                if(stop==null)tanks=-1;
                else if(tanks>=0)tanks+=stop.Tanks;
                if(benchmark!=null)continue;
                double? sector=stop!=null && stop.Drops.Any(d=>d.Community.Count>0)?
                    stop.Drops.Sum(d=>d.Community.Yield*d.Item.Vendor):null;
                // Don't count the same observations twice when we have the exact route.
                if(exact==null && sectors.TryGetValue(id,out var observation)){
                    sector=observation.Blend(sector);local=true;
                }
                baseline+=sector;
            }
            baseline=benchmark??baseline;
            return new(exact?.Blend(baseline)??baseline,exact!=null||local,tanks);
        }
    }

    internal static Result Calculate(Input input,CancellationToken token=default)
    {
        var history=new History(input);
        var windows=input.Windows;
        long end=windows.Max(w=>w.Until);
        var ships=new List<Vessel>();
        var economy=input.Economy;
        var costs=economy.Cost;
        foreach(var fc in input.Companies.DistinctBy(c=>c.Fc)){
            token.ThrowIfCancellationRequested();
            var data=fc.Data;
            long delay=history.Delay(fc.Fc);
            var fleet=data.Crew.Select((_,i)=>new Vessel(fc,i,windows.Length,delay)).ToArray();
            if(!fleet.Any(s=>s.Enabled)){ships.AddRange(fleet);continue;}
            var plans=data.Chart.Routes.GroupBy(r=>Key(r.Points)).ToDictionary(g=>g.Key,g=>g.First());
            double? unit=costs.Kit>=0?costs.Kit: economy.Prices.GetValueOrDefault((fc.World,10373u))
                is {Median:>0,Sales:>0} price?price.Median:null;
            var estimates=new Dictionary<(string Route,bool Qualified),Yield>();
            var repairs=new Dictionary<(int Index,string Parts,string Route),double>();
            void Collect(M.Landing landing)
            {
                var ship=fleet[landing.Index];
                var trip=landing.Voyage;
                var route=trip.Points;
                if(trip.Seconds==0 && history.AlreadyPaid(ship))return;
                string key=Key(route);
                var plan=plans.GetValueOrDefault(key);
                var fit=landing.Parts;
                bool valid=SubmarineExchange.Valid(fit) && fit.All(p=>p<data.Chart.Parts.Length);
                var level=data.Levels[landing.Rank];
                bool qualifies=valid && plan is {Limits.Length:5} && P.Fits(
                    level.Surveillance+fit.Sum(p=>data.Chart.Parts[p].Surveillance),
                    level.Retrieval+fit.Sum(p=>data.Chart.Parts[p].Retrieval),
                    level.Favor+fit.Sum(p=>data.Chart.Parts[p].Favor),plan.Limits);
                if(!estimates.TryGetValue((key,qualifies),out var estimate))
                    estimates[(key,qualifies)]=estimate=history.Estimate(economy,route,qualifies?plan!.Pay.PerTrip:null);
                var id=(landing.Index,P.Code(fit),string.Join(",",route));
                if(valid && !repairs.ContainsKey(id)){
                    var boat=ship.Initial.Boat;
                    var intervals=economy.Wear.Forecast(fc.Fc,boat.Slot,boat.Registration,fit,route,
                        ship.Initial.Return,fit.Select(p=>data.Chart.Parts[p].Repair).ToArray());
                    repairs[id]=intervals.Sum(x=>(double)x.Kits/Math.Max(1,x.Samples>0?x.Interval:costs.Interval));
                }
                double kits=repairs.GetValueOrDefault(id);
                string name=trip.Seconds==0?"Incoming":plan?.Pay.Route??trip.Label;
                if(ship.FirstRoute.Length==0)ship.FirstRoute=name;
                for(int i=0;i<windows.Length;i++){
                    var w=windows[i];
                    if(landing.At>=w.Until)continue;
                    ship.Ranks[i]=landing.NextRank;
                    if(!w.Contains(landing.At))continue;
                    var amount=ship.Totals[i];
                    amount.Returns++;
                    ship.LastRoute[i]=name;
                    if(landing.Rank<P.Start && landing.NextRank>=P.Start)amount.New77++;
                    if(landing.Rank<data.Levels.Length-1 && landing.NextRank>=data.Levels.Length-1)amount.NewCap++;
                    if(plan!=null && qualifies)amount.Farm++;
                    if(estimate.Personal)amount.Personal++;
                    if(estimate.Npc is double gil){
                        amount.Npc+=gil;
                        if(landing.At>=w.Until-P.Week)amount.LastWeek+=gil;
                    }else amount.Missing++;
                    amount.Tanks+=Math.Max(0,estimate.Tanks);
                    amount.Kits+=kits;
                    amount.Expense+=Math.Max(0,estimate.Tanks)*(double)costs.Tank+kits*(unit??0);
                    if(!valid || estimate.Tanks<0 || kits>0 && unit==null)amount.UnknownCost=true;
                }
            }
            var schedule=new M.Schedule(end,Enumerable.Repeat(delay,fleet.Length).ToArray(),Collect);
            var rows=M.Project(data,token,schedule);
            for(int i=0;i<rows.Length;i++)fleet[i].Problem=rows[i].Problem;
            ships.AddRange(fleet);
        }
        return new(input.Now,windows,ships.ToArray(),history.Samples,history.Older,history.Timed);
    }
}
