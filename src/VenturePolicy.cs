using System.Text.Json;
using System.Text.Json.Serialization;

namespace EquinoxCompanion;

public sealed record VentureStep(uint Id, int Runs);
public enum VentureEnd { Restart, Quick, Stop, RepeatLast }
public enum VentureMode { Repeat, Quick, Plan, Level, Collect }
public sealed record VenturePlan(VentureStep[] Steps, VentureEnd End, string Version)
{
    [JsonIgnore] public int Length => Steps.Sum(s=>s.Runs);
    public uint Next(int position)
    {
        if (Steps.Length==0 || position<0) return 0;
        if (position>=Length)
        {
            if (End==VentureEnd.Quick) return VenturePolicy.Quick;
            if (End==VentureEnd.RepeatLast) return Steps[^1].Id;
            if (End!=VentureEnd.Restart) return 0;
            position%=Length;
        }
        foreach(var step in Steps)
        {
            if(position<step.Runs)return step.Id;
            position-=step.Runs;
        }
        return 0;
    }
}
public sealed record VentureOrder(bool Enabled=false,VentureMode Mode=VentureMode.Repeat,string Plan="",string Reset="")
{
    // Remain a standard Level order on the wire until the first verified Quick dispatch.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool QuickAtTen {get;init;}
    public VentureMode EffectiveMode(int level)=>Mode==VentureMode.Level && QuickAtTen && level>=10?
        VentureMode.Quick:Mode;
    public bool RecheckAfterReward(int level)=>Enabled && Mode==VentureMode.Level && QuickAtTen && level<10;
}
public sealed record VentureProgress(string Version,int Assigned,uint Last,long Timer);
public sealed record VentureRetainer(string Id,string Name,int Job,int Level,uint Task,long Return,int Gear=-1,int Gathering=-1,int Perception=-1);
public sealed record VentureRoster(int Tokens,int Free,long Seen,VentureRetainer[] Rows,int Hired=0)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public GcDailyList? GcRequests {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public GcDeliveryOffer? GcAfterDelivery {get;init;}
}
public sealed record VentureLog(long At,string Character,string Message,uint Item=0,int Quantity=0);
public sealed class VentureBook
{
    public Dictionary<string,string> Local {get;set;}=[];
    public Dictionary<string,string> Baseline {get;set;}=[];
    public List<VentureLog> History {get;set;}=[];
    public HashSet<string> Imports {get;set;}=[];
    public VentureSupplies Supplies {get;set;}=new();
    // Local to this pairing. VentureSyncPolicy transmits only Local entries.
    public VentureCheckpoint? Route {get;set;}
    public VentureBook Snapshot()=>new(){Route=Route,Supplies=Supplies.Copy(),Local=new(Local),Baseline=new(Baseline),History=new(History),Imports=new(Imports)};
}

internal static class VenturePolicy
{
    public static string Funds(int tokens,int cost) => tokens<0 ? "Checking Venture balance" :
        tokens<cost ? $"Insufficient Ventures · need {cost}, have {tokens}" : "";

    public static bool MatchesAsk(uint expected,uint agentId,bool loading,string reward,string visible) =>
        expected!=0 && !loading && (agentId==expected ||
            (!string.IsNullOrWhiteSpace(reward) && string.Equals(reward.Trim(),visible.Trim(),StringComparison.OrdinalIgnoreCase)));

    public const uint Quick=395;
    public static int Category(int job)=>job switch{16=>17,17=>18,18=>19,0=>0,_=>34};
    public static bool CanPack(int stackLimit,bool gear,bool excluded,int total,int amount,int keep,int room)=>
        !gear && !excluded && stackLimit>1 && amount>0 && amount<=room && total-amount>=Math.Max(0,keep);
    public static bool Ready(long[] returns,long now)
    {
        if(returns.Length==0)return false;
        var first=returns.Min();
        if(first>now)return false;
        var due=returns.Count(t=>t<=now);
        if(due==returns.Length || now-first>=600)return true;
        return due>=3 && !returns.Any(t=>t>now && t<=first+600);
    }
    public static int Index(VenturePlan plan,VentureOrder order,VentureProgress? progress)=>
        progress?.Version==plan.Version+order.Reset ? Math.Clamp(progress.Assigned,0,plan.Length) : 0;
    public static VentureProgress Advance(VenturePlan plan,VentureOrder order,VentureProgress? old,uint id,long timer)
    {
        var index=Index(plan,order,old);
        if(id==0 || timer<=0 || timer==old?.Timer || plan.Next(index)!=id)
            throw new InvalidOperationException("Assignment does not match the expected step or return timer.");
        if(index==plan.Length && plan.End==VentureEnd.Restart)index=0;
        return new(plan.Version+order.Reset,Math.Min(plan.Length,index+1),id,timer);
    }
    public static bool Valid(VenturePlan? plan)=>plan is {Steps.Length:>0 and <=100,Version.Length:>0 and <=64}
        && Enum.IsDefined(plan.End) && plan.Steps.All(s=>s is {Id:>0 and <=65535,Runs:>0 and <=9999});
    public static Dictionary<string,VenturePlan> Import(string json)
    {
        using var doc=JsonDocument.Parse(json,new(){MaxDepth=96,AllowTrailingCommas=true,CommentHandling=JsonCommentHandling.Skip});
        var result=new Dictionary<string,VenturePlan>(StringComparer.OrdinalIgnoreCase);
        static JsonElement ArrayBody(JsonElement element)=>element.ValueKind==JsonValueKind.Object && element.TryGetProperty("$values",out var v)?v:element;
        if(!doc.RootElement.TryGetProperty("SavedPlans",out var raw)||ArrayBody(raw).ValueKind!=JsonValueKind.Array)return result;
        foreach(var entry in ArrayBody(raw).EnumerateArray().Take(500))
        {
            if(entry.ValueKind!=JsonValueKind.Object || !entry.TryGetProperty("Name",out var label) || label.ValueKind!=JsonValueKind.String ||
                !entry.TryGetProperty("List",out var list) || ArrayBody(list).ValueKind!=JsonValueKind.Array)continue;
            var name=label.GetString()!.Trim();
            if(name.Length is 0 or >60 || name.Any(char.IsControl))continue;
            var end=entry.TryGetProperty("PlanCompleteBehavior",out var e)?e.ToString():"0";
            var behavior=end switch{"0" or "Restart_plan"=>VentureEnd.Restart,"1" or "Assign_Quick_Venture"=>VentureEnd.Quick,
                "2" or "Do_nothing"=>VentureEnd.Stop,"3" or "Repeat_last_venture"=>VentureEnd.RepeatLast,_=>(VentureEnd)99};
            List<VentureStep> steps=[];
            foreach(var step in ArrayBody(list).EnumerateArray().Take(101))
            {
                if(step.ValueKind!=JsonValueKind.Object || !step.TryGetProperty("ID",out var id) || !uint.TryParse(id.ToString(),out var task) ||
                    !step.TryGetProperty("Num",out var n) || !int.TryParse(n.ToString(),out var runs)){steps.Clear();break;}
                steps.Add(new(task,runs));
            }
            var plan=new VenturePlan(steps.ToArray(),behavior,Guid.NewGuid().ToString("N"));
            if(Valid(plan))result.TryAdd(name,plan);
        }
        return result;
    }
}

// Bell openings must not inherit the idle inventory polling delay from another screen or character.
internal sealed class VentureObservation
{
    private ulong owner;
    private bool listVisible;
    private DateTimeOffset next;
    public void Reset(){owner=0;listVisible=false;next=default;}
    public bool Due(ulong current,bool bell,bool list,DateTimeOffset now)
    {
        if(owner!=current){Reset();owner=current;}
        bool opened=list&&!listVisible;
        listVisible=list;
        if(current==0 || (!opened && now<next))return false;
        next=now.AddSeconds(bell?2:20);
        return true;
    }
    public void Retry(DateTimeOffset now,bool bell)=>next=now.AddMilliseconds(bell?250:2000);
}
