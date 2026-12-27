using System.Text.Json;
using EquinoxCompanion;
internal static class DiagnosticExportTests
{
    internal static async Task Run()
    {
        var folder=Path.Combine(Path.GetTempPath(),"equinox-export-"+Guid.NewGuid().ToString("N"));
        try
        {
            var rows=new List<string>{"before"};var snapshot=new{schemaVersion=7,observedDetails=rows.ToArray()};
            var path=Path.Combine(folder,"test.json");
            var task=DiagnosticExportWriter.Start(path,snapshot,new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase},()=>["error"],()=>["garden"]);
            rows.Clear();rows.Add("after");
            var result=await task;
            if(result.Path!=path||result.Error is not null)throw new Exception("Diagnostic export failed");
            using var json=JsonDocument.Parse(await File.ReadAllTextAsync(path));
            if(json.RootElement.GetProperty("observedDetails")[0].GetString()!="before"||json.RootElement.GetProperty("errorLog")[0].GetString()!="error"||json.RootElement.GetProperty("recentGardenMessages")[0].GetString()!="garden"||File.Exists(path+".tmp"))throw new Exception("Export snapshot or atomic finalization failed");
            // Even when a previous JSON is present, package only this request.
            var zip=Path.Combine(folder,"new-report.zip");
            var current=await DiagnosticExportWriter.Start(zip,new {reportId="current",pluginVersion="test"},new(),()=>[],()=>[]);
            if(current.Path!=zip||current.Error!=null)throw new Exception("Archive was not published");
            using(var archive=System.IO.Compression.ZipFile.OpenRead(zip)){
                var entry=archive.Entries.Single();
                using var input=entry.Open(); using var captured=JsonDocument.Parse(input);
                if(entry.FullName!="new-report.json" || captured.RootElement.GetProperty("reportId").GetString()!="current")
                    throw new Exception("Archive used the wrong report");
            }
            var timings=new RollingPerformance();
            timings.Record("Organizer: inventory",125.1,2);
            var capture=DiagnosticExportWriter.StartPerformance(folder,new {framesObserved=82460,recent=timings.Snapshot(2)},
                "0.5.1.941",DateTimeOffset.UnixEpoch,new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase});
            timings.Clear();
            var timingResult=await capture;
            if(timingResult.Path==null||timingResult.Error!=null||
                !Path.GetFileName(timingResult.Path).StartsWith("equinox-performance-19700101-000000Z-v0.5.1.941-"))
                throw new Exception("Performance export was not published separately");
            using(var bundle=System.IO.Compression.ZipFile.OpenRead(timingResult.Path)){
                using var input=bundle.Entries.Single().Open();
                using var file=JsonDocument.Parse(input);
                var root=file.RootElement;
                var perf=root.GetProperty("performance");
                var sample=perf.GetProperty("recent")[0];
                if(root.GetProperty("mode").GetString()!="local-performance"||root.TryGetProperty("automationPlan",out _)||
                    root.GetProperty("errorLog").GetArrayLength()!=0||root.GetProperty("recentGardenMessages").GetArrayLength()!=0||
                    perf.GetProperty("framesObserved").GetInt32()!=82460||sample.GetProperty("recentOver16Ms").GetInt64()!=1||
                    sample.GetProperty("stage").GetString()!="Organizer: inventory"||sample.GetProperty("recentPeakMs").GetDouble()!=125.1)
                    throw new Exception("Performance-only ZIP must preserve timing data without including full reports");
            }
            Console.WriteLine("PASS 941 · isolated performance archive and immutable frame timings");
            var audit=new AutomationReport(DateTimeOffset.UnixEpoch);
            audit.Add("Submarines","The Sneaky Haven",new(new{strategy="2+2",slot=3},["Honesty · SUSU"],[]));
            audit.Capture("Auto Ventures","Unreadable",()=>throw new InvalidOperationException("private exception text"));
            audit.Forecast("Submarines","Forecast",()=>new(new{route="OJ"},["Hope → OJ"],["Verify spare hull"]));
            audit.Forecast("Submarines","Unavailable",()=>throw new InvalidDataException("private exception text"));
            audit.Add("Auto Ventures","Broken reading",new(new{bad=double.NaN},[],[]));
            var zip2=Path.Combine(folder,"plan.zip");
            var verified=await DiagnosticExportWriter.Start(zip2,new{schemaVersion=10,voyageHistory=new[]{"departed"}},
                new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase},()=>[],()=>[],audit);
            if(verified.Path!=zip2 || verified.Error!=null)throw new Exception("Failed to publish plan audit");
            using(var archive=System.IO.Compression.ZipFile.OpenRead(zip2)){
                if(archive.Entries.Count!=2)throw new Exception("Expected one report and one summary");
                using var input=archive.GetEntry("plan.json")!.Open();
                using var captured=JsonDocument.Parse(input);
                var root=captured.RootElement;
                var entries=root.GetProperty("automationPlan").GetProperty("entries");
                using var summary=new StreamReader(archive.GetEntry("PLAN-CHECK.txt")!.Open());
                var text=await summary.ReadToEndAsync();
                if(entries.GetArrayLength()!=5 || entries[0].GetProperty("data").GetProperty("strategy").GetString()!="2+2" ||
                    entries[2].GetProperty("data").GetProperty("route").GetString()!="OJ" ||
                    !entries[4].GetProperty("data").TryGetProperty("unavailable",out _) ||
                    root.GetProperty("voyageHistory")[0].GetString()!="departed" ||
                    !text.Contains("Hope → OJ") || !text.Contains("Verify spare hull") || !text.Contains("Honesty · SUSU") ||
                    text.IndexOf("Verify spare hull",StringComparison.Ordinal)>text.IndexOf("Honesty · SUSU",StringComparison.Ordinal) ||
                    text.Contains("private exception text") || root.ToString().Contains("private exception text"))
                    throw new Exception("Forecast, evidence, warning order or section isolation lost");
            }
            Console.WriteLine("PASS plan check: readable ZIP summary, structured data, optional forecast and bad record isolation");
            await WeeklySpare958Tests.Run(folder);
            var partial=Path.Combine(folder,"incomplete.zip");
            var broken=await DiagnosticExportWriter.Start(partial,snapshot,new(),()=>throw new IOException(),()=>[]);
            if(broken.Error==null || File.Exists(partial) || File.Exists(partial+".tmp"))throw new Exception("Partial archive was published");
            var failed=await DiagnosticExportWriter.Start(Path.Combine(path,"blocked.json"),snapshot,new(),()=>[],()=>[]);
            if(failed.Path is not null||failed.Error is null)throw new Exception("Export failure was reported as success");
            Console.WriteLine("PASS diagnostic export: copied snapshot, background log readers, complete file publication, failure result");
        }
        finally{if(Directory.Exists(folder))Directory.Delete(folder,true);}
    }
}
