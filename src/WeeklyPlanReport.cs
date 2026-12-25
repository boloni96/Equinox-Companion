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

    internal sealed record Pair(Job Gil,Job Level,bool Linked,string[] SpareTypes,string Reason,bool? SparesAvailable);
    internal static Pair Explain(A.Request q,A.Result result,string[] names,IReadOnlyDictionary<uint,string> sectors,int[]? bags=null)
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
        // Test the exact proposed changes against the operator's current bags.
        // Do not use chest stock as a temporary spare or silently change the preview.
        bool? ready=null;
        if(change is {Linked:true} && bags is {Length:41}){
            var actual=q with{Items=new(bags,new int[41],0,false)};
            ready=A.Arrange(actual,result.Gil,result.Level,change.Gil,change.Level)!=null;
        }
        return new(gil,level,linked,linked?gil.Changes.Intersect(level.Changes).ToArray():[],reason,ready);
    }

    // Run only on the export worker. Like Compare both shifts, each week starts
    // from the same recorded parts. The spare parts are hypothetical.
    internal static AutomationReport.Row Compare(A.Request[] requests,string[] names,IReadOnlyDictionary<uint,string> sectors,
        int[]? bags=null,string? operatorName=null,bool borrow=false)
    {
        var pairs=requests.Select(q=>Explain(q,A.Find(q),names,sectors,bags)).ToArray();
        var lines=new List<string>{"Separate forecasts from today's fitted parts and recorded sectors. Temporary spares assumed. Live stock is checked on return."};
        var checks=new List<string>();
        int perShift=Math.Max(1,pairs.Length/2);
        for(int i=0;i<pairs.Length;i++){
            var p=pairs[i];
            string when=i<perShift?"This week":"Next week";
            if(i%perShift==0)lines.Add(when);
            lines.Add("  "+p.Gil.Line());
            lines.Add("  "+p.Level.Line());
            lines.Add("  "+p.Reason);
            if(p.Linked && p.SpareTypes.Length>0){
                var required=string.Join(", ",p.SpareTypes);
                var state=p.SparesAvailable switch{true=>"available on "+operatorName,false=>"missing or incompatible on "+operatorName,
                    _=>"operator bags unverified"};
                lines.Add("  Wait for both returns · temporary spares for "+required+" · "+state);
                if(borrow && p.SparesAvailable!=true)
                    lines.Add("  Check FC chest on return. Borrow missing normal spares and return them after the exchange.");
                else if(p.SparesAvailable==false)
                    checks.Add($"{when} · Check temporary spares in {operatorName}'s bags for {required}. FC chest restocking is off.");
            }
            if(p.Gil.Daily<=0 || p.Level.Daily<=0)checks.Add($"{when} · {p.Gil.Name} + {p.Level.Name} · {p.Reason}");
        }
        return new(new{basis="fitted parts, recorded sectors, assumed temporary spares",operatorName,borrowFromChest=borrow,thisWeek=pairs.Take(perShift).ToArray(),
            nextWeek=pairs.Skip(perShift).ToArray()},lines.ToArray(),checks.Distinct().ToArray());
    }
}
