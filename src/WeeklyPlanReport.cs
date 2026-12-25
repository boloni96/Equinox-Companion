using A=EquinoxCompanion.SubmarineJobOptimizer;
using P=EquinoxCompanion.SubmarineProgression;

namespace EquinoxCompanion;

// A scheduled pair can differ from the crew that can actually depart in its current gear.
// Keep those two answers separate. Slot numbers here (including moves) start at 1.
internal static class WeeklyPlanReport
{
    private static readonly string[] Components=["hull","stern","bow","bridge"];
    internal static string Component(int i)=>i is >=0 and <4?Components[i]:"unknown";
    internal static object[] Moves(IEnumerable<VoyageFit> moves)=>moves.Select(m=>(object)new{
        slot=m.Slot+1,component=Component(m.Part),from=m.From,to=m.To}).ToArray();

    internal sealed record Job(int Slot,string Name,int Rank,bool Pinned,string Duty,string Fitted,string Build,
        string Route,string RouteLabel,uint UnlockGoal,double BeforeDaily,double Daily,int Seconds,string Unit,string[] Changes)
    {
        internal string Line(){
            var path=Fitted==Build?Build:Fitted+" → "+Build;
            var rate=Daily<=0?"no qualifying route":$"{RouteLabel} · {Seconds/3600}h {Seconds/60%60:00}m · {Daily:N0} {Unit}";
            var delta=BeforeDaily>0 && Daily>0 && Daily!=BeforeDaily?$" ({(Daily/BeforeDaily-1)*100:+0.0;-0.0}%)":"";
            return $"#{Slot} {Name} R{Rank} · {Duty} · {path} · {rate}{delta}"+(Pinned?" · fixed build":"");
        }
    }

    internal sealed record Pair(Job Gil,Job Level,bool Linked,string[] SpareTypes,string Reason);
    internal static Pair Explain(A.Request q,A.Result result,string[] names,IReadOnlyDictionary<uint,string> sectors)
    {
        var change=result.Pick;
        Job Describe(A.Vessel boat,A.Score before,A.Score after,bool farm){
            var route=farm?after.Route:string.Join(" → ",after.Route.Split(',',StringSplitOptions.RemoveEmptyEntries)
                .Select(s=>uint.TryParse(s,out var id) && sectors.TryGetValue(id,out var label)?label:s));
            return new(boat.Slot+1,names[boat.Slot],boat.Rank.Rank,boat.Fixed,
                farm?"Gil":q.Unlock?"Level + unlock":"Level",P.Code(before.Parts),P.Code(after.Parts),
                after.Route,route,after.Goal,before.Daily,after.Daily,after.Seconds,farm?"gil/day":"base EXP/day",
                Components.Where((_,i)=>before.Parts[i]!=after.Parts[i]).ToArray());
        }
        var gil=Describe(q.Gil,result.Gil,change?.Gil??result.Gil,true);
        var level=Describe(q.Level,result.Level,change?.Level??result.Level,false);
        bool linked=change?.Linked==true;
        var reason=change==null?result.Note:result.Gil.Daily<=0?"Qualify the scheduled farmer":
            result.Level.Daily<=0?"Restore a reachable leveling route":"Higher combined gil/day and EXP/day";
        return new(gil,level,linked,linked?gil.Changes.Intersect(level.Changes).ToArray():[],reason);
    }

    // Run only on the export worker. Like Compare both shifts, each week starts
    // from the same recorded parts. The spare parts are hypothetical.
    internal static AutomationReport.Row Compare(A.Request[] requests,string[] names,IReadOnlyDictionary<uint,string> sectors)
    {
        var pairs=requests.Select(q=>Explain(q,A.Find(q),names,sectors)).ToArray();
        var lines=new List<string>{"Separate forecasts from today's fitted parts and recorded sectors. Temporary spares assumed. Live stock is checked on return."};
        var checks=new List<string>();
        for(int i=0;i<pairs.Length;i++){
            var p=pairs[i];
            string when=i<2?"This week":"Next week";
            if(i%2==0)lines.Add(when);
            lines.Add("  "+p.Gil.Line());
            lines.Add("  "+p.Level.Line());
            lines.Add("  "+p.Reason);
            if(p.Linked)lines.Add("  Wait for both returns · spare in bags for "+string.Join(", ",p.SpareTypes));
            if(p.Gil.Daily<=0 || p.Level.Daily<=0)checks.Add($"{when} · {p.Gil.Name} + {p.Level.Name} · {p.Reason}");
        }
        return new(new{basis="fitted parts, recorded sectors, assumed temporary spares",thisWeek=pairs.Take(2).ToArray(),
            nextWeek=pairs.Skip(2).ToArray()},lines.ToArray(),checks.ToArray());
    }
}
