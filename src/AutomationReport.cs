using System.Text;
using System.Text.Json;

namespace EquinoxCompanion;

// Game APIs are thread-affine. Cooperatively advance the report on framework
// updates, yielding between characters/FCs. Never block waiting for a worker.
internal sealed class DiagnosticSlices : IDisposable
{
    private readonly Queue<(string Label,IEnumerator<object?> Items)> work=new();
    internal void Add(string label,IEnumerable<object?> items)=>work.Enqueue((label,items.GetEnumerator()));
    internal void Once(string label,Action read)=>Add(label,Single(read));
    private static IEnumerable<object?> Single(Action read){read();yield break;}

    internal bool Advance(Func<string,Func<bool>,bool> measure,Action<string,Exception> failed,Func<bool> expired)
    {
        // The time budget is soft. Always do at least one unit, then check it.
        for(int i=0;i<16 && work.TryPeek(out var part);i++){
            bool more;
            try{more=measure(part.Label,part.Items.MoveNext);}
            catch(Exception e){failed(part.Label,e);more=false;}
            if(!more)work.Dequeue().Items.Dispose();
            if(expired())break;
        }
        return work.Count==0;
    }
    public void Dispose(){while(work.TryDequeue(out var part))part.Items.Dispose();}
}

// The game thread copies the inputs. Only pure forecasts over those copies may be deferred.
// Neither an unreadable character nor a failed prediction should cost us the diagnostic ZIP.
internal sealed class AutomationReport(DateTimeOffset capturedAt)
{
    internal sealed record Row(object Facts,string[] Lines,string[] Checks);
    internal sealed record Output(JsonElement Data,string Text);
    private readonly List<(string Group,string Name,Func<Row> Read)> sections=[];

    internal void Capture(string group,string name,Func<Row> read)
    {
        try{Add(group,name,read());}
        catch(Exception ex){Add(group,name,Unavailable(ex));}
    }
    internal void Add(string group,string name,Row row)=>sections.Add((group,name,()=>row));
    internal void Forecast(string group,string name,Func<Row> calculate)=>sections.Add((group,name,calculate));
    private static Row Unavailable(Exception ex)=>new(new{unavailable=ex.GetType().Name},[],
        ["Unavailable ("+ex.GetType().Name+"). Check the latest observation and export again."]);

    internal Output Render(JsonSerializerOptions options)
    {
        var entries=new List<object>();
        var flags=new List<string>();
        var body=new StringBuilder();
        string prior="";
        foreach(var (group,name,read) in sections){
            Row row;
            JsonElement data;
            try{
                row=read();
                data=JsonSerializer.SerializeToElement(row.Facts,options);
            }catch(Exception ex){
                row=Unavailable(ex);
                data=JsonSerializer.SerializeToElement(row.Facts,options);
            }
            entries.Add(new{group,name,checks=row.Checks,data});
            if(group!=prior){body.AppendLine().AppendLine(group.ToUpperInvariant());prior=group;}
            body.AppendLine().AppendLine(name);
            foreach(var check in row.Checks.Distinct()){
                flags.Add(name+" · "+check);
                body.Append("  ! ").AppendLine(check);
            }
            foreach(var line in row.Lines)body.Append("  ").AppendLine(line);
        }
        const string note="Forecasts use recorded observations. Live ranks, stock, unlocks and bell checks can change the result.";
        var text=new StringBuilder().AppendLine("EQUINOX COMPANION    ·    PLAN CHECK")
            .AppendLine(capturedAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'")).AppendLine(note)
            .AppendLine("Confirmed activity is in voyageHistory and autoVentures.history in the JSON.")
            .AppendLine().AppendLine($"WHAT TO CHECK    ·    {flags.Count}");
        if(flags.Count==0)text.AppendLine("No issues flagged in the available observations.");
        foreach(var line in flags)text.Append("  • ").AppendLine(line);
        return new(JsonSerializer.SerializeToElement(new{capturedAt,note,checks=flags,entries},options),
            text.Append(body).ToString());
    }

    internal static string At(long seconds)=>seconds is >0 and <=253402300799
        ?DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'"):"unknown";
}
