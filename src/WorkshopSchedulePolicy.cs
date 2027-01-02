namespace EquinoxCompanion;

// One entry per observed voyage or retainer. Equal timestamps can refer to
// several different vessels or retainers and all count towards a visit.
internal readonly record struct WorkshopDue(bool Fleet,string Id,string Character,bool Here,long Return,long Earliest);
internal sealed record WorkshopSchedulePlan(long Stamp,WorkshopDue[] Events,bool Incomplete);

internal static class WorkshopSchedulePolicy
{
    internal readonly record struct Stop(long At,bool Fleet,double? Seconds);
    internal sealed record Estimate(double Active,double Added,int Fleets,int Bells,int Unmeasured,bool Incomplete)
    {
        internal double Seconds=>Active+Added;
        internal bool Partial=>Incomplete || Unmeasured>0;
    }

    internal sealed record Schedule(Stop[] Stops,bool Incomplete)
    {
        // Time spent on the first visit may push the finish past another
        // recorded return. Never count the same stop twice or replay a past
        // pause which was already excluded from the active pace.
        internal Estimate Project(double active,long now)
        {
            int fleets=0,bells=0,unknown=0;
            double added=0;
            foreach(var stop in Stops)
            {
                if(active<=0 || stop.At>=now+active+added)break;
                if(stop.Fleet)fleets++;else bells++;
                if(stop.Seconds is double seconds)added+=seconds;
                else unknown++;
            }
            return new(active,added,fleets,bells,unknown,Incomplete);
        }
    }

    private static long Due(WorkshopDue row)=>Math.Max(row.Return,row.Earliest);

    // A visit on another character waits for the normal retainer grouping
    // rule. Test only the instants at which that rule can change.
    private static long BellTime(WorkshopDue[] rows,long stamp)
    {
        long start=Math.Max(stamp,Due(rows[0]));
        if(rows[0].Here)return start;
        long[] times=rows.Select(r=>r.Return).ToArray();
        if(VenturePolicy.Ready(times,start))return start;
        long timeout=times.Min()+600;
        foreach(long time in times)
            if(time>start && time<timeout && VenturePolicy.Ready(times,time))return time;
        return timeout;
    }

    internal static Schedule Build(WorkshopSchedulePlan plan,Dictionary<string,VisitSample[]> history,int warning)
    {
        List<Stop> stops=[];
        Dictionary<(string Kind,int Units),double>? comparable=null;
        double? Duration(TimedVisit visit)
        {
            if(VisitHistory.Typical(history,visit,plan.Stamp).Seconds is {} exact)return exact;
            return (comparable??=VisitHistory.Comparable(history,plan.Stamp))
                .TryGetValue((visit.Kind,visit.Units),out double typical)?typical:null;
        }
        var fleet=plan.Events.Where(r=>r.Fleet && r.Return>0).OrderBy(Due).ToArray();
        List<(long Ready,long Start,Dictionary<string,long> BellAt)> rounds=[];
        for(int i=0;i<fleet.Length;)
        {
            long ready=Math.Max(plan.Stamp,Due(fleet[i]));
            // The player can still craft during the warning. It moves the
            // interruption boundary, never the duration of the interruption.
            long start=ready+(i==0?Math.Clamp(warning,0,FleetStartWarning.Duration):FleetStartWarning.Duration);
            int first=i;
            while(i<fleet.Length && Due(fleet[i])<=start)i++;
            Dictionary<string,long> bellAt=[];
            long through=start;
            foreach(var company in fleet[first..i].GroupBy(r=>r.Id))
            {
                var row=company.First();
                var visit=new TimedVisit(row.Here?"fleet-here":"fleet-switch",row.Id,company.Count());
                double? duration=Duration(visit);
                stops.Add(new(start,true,duration));
                through+=(long)Math.Floor(duration??0);
                bellAt[row.Character]=through;
            }
            rounds.Add((ready,start,bellAt));
        }

        foreach(var character in plan.Events.Where(r=>!r.Fleet && r.Return>0).GroupBy(r=>r.Id))
        {
            var rows=character.OrderBy(Due).ToArray();
            while(rows.Length!=0)
            {
                long at=BellTime(rows,plan.Stamp);
                var row=rows[0];
                bool joint=false;
                foreach(var round in rounds)
                {
                    // A bell at the current operator's workshop can take
                    // retainers that finish while the fleet is being served.
                    if(round.BellAt.TryGetValue(row.Character,out var bellAt) &&
                        bellAt>=Due(row) && round.Ready<=at+300)
                    {
                        at=bellAt;
                        joint=true;
                        break;
                    }
                    if(round.Start<at)continue;
                    if(round.Ready>at+300)break;
                    at=round.Start;
                }
                int units=rows.TakeWhile(r=>Due(r)<=at).Count();
                if(units==0)return new(stops.OrderBy(s=>s.At).ToArray(),true);
                var visit=new TimedVisit(joint?"ventures-joint":row.Here?"ventures-here":"ventures-switch",row.Id,units);
                stops.Add(new(at,false,Duration(visit)));
                rows=rows[units..];
            }
        }
        return new(stops.OrderBy(s=>s.At).ToArray(),plan.Incomplete);
    }
}
