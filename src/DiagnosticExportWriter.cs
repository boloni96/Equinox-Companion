using System.IO.Compression;
using System.Text.Json;
namespace EquinoxCompanion;
public sealed record DiagnosticExportResult(string? Path,string? Error);

// No game, UI or plugin services run on this worker. The caller supplies an
// immutable managed snapshot and thread-safe log readers. Work may finish after
// plugin unload without accessing disposed Dalamud services or blocking unload.
public static class DiagnosticExportWriter
{
    // Timing-only captures never read the fleet, venture plans, player inventories or log files.
    internal static Task<DiagnosticExportResult> StartPerformance(string directory,object performance,
        string? version,DateTimeOffset capturedAt,JsonSerializerOptions options)
    {
        var reportId=Guid.NewGuid().ToString("N");
        var path=System.IO.Path.Combine(directory,$"equinox-performance-{capturedAt:yyyyMMdd-HHmmss}Z-v{version}-{reportId}.zip");
        var snapshot=new {schemaVersion=1,mode="local-performance",reportId,pluginVersion=version,exportedAt=capturedAt,performance};
        return Start(path,snapshot,options,static ()=>[],static ()=>[]);
    }
    public static Task<DiagnosticExportResult> Start(string path,object snapshot,JsonSerializerOptions options,Func<string[]> errors,Func<string[]> gardenMessages)
        =>Start(path,snapshot,options,errors,gardenMessages,null);
    internal static Task<DiagnosticExportResult> Start(string path,object snapshot,JsonSerializerOptions options,Func<string[]> errors,Func<string[]> gardenMessages,AutomationReport? plans)
        =>Task.Run(()=>Write(path,snapshot,options,errors,gardenMessages,plans));
    private static DiagnosticExportResult Write(string path,object snapshot,JsonSerializerOptions options,Func<string[]> errors,Func<string[]> gardenMessages,AutomationReport? plans)
    {
        var temporary=path+".tmp";
        AutomationReport.Output? audit=null;
        try
        {
            audit=plans?.Render(options);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                if(System.IO.Path.GetExtension(path).Equals(".zip",StringComparison.OrdinalIgnoreCase))
                {
                    using var archive=new ZipArchive(stream,ZipArchiveMode.Create);
                    var entry=archive.CreateEntry(System.IO.Path.GetFileNameWithoutExtension(path)+".json",CompressionLevel.Fastest);
                    using(var report=entry.Open())WriteSnapshot(report);
                    if(audit!=null){
                        using var summary=new StreamWriter(archive.CreateEntry("PLAN-CHECK.txt",CompressionLevel.Fastest).Open());
                        summary.Write(audit.Text);
                    }
                }
                else WriteSnapshot(stream);
            }
            File.Move(temporary,path);
            return new(path,null);
        }
        catch(Exception ex)
        {
            try{File.Delete(temporary);}catch{/* Retain the original failure. */}
            return new(null,ex.GetType().Name);
        }

        void WriteSnapshot(Stream destination)
        {
            using var writer=new Utf8JsonWriter(destination,new JsonWriterOptions{Indented=options.WriteIndented});
            writer.WriteStartObject();
            if(audit!=null){writer.WritePropertyName("automationPlan");audit.Data.WriteTo(writer);}
            // Stream properties without creating a second large JSON DOM/string.
            foreach(var property in snapshot.GetType().GetProperties())
            {
                writer.WritePropertyName(options.PropertyNamingPolicy?.ConvertName(property.Name)??property.Name);
                JsonSerializer.Serialize(writer,property.GetValue(snapshot),property.PropertyType,options);
            }
            writer.WritePropertyName("errorLog");JsonSerializer.Serialize(writer,errors(),options);
            writer.WritePropertyName("recentGardenMessages");JsonSerializer.Serialize(writer,gardenMessages(),options);
            writer.WriteEndObject();writer.Flush();
        }
    }
}
