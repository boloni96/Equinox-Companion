using System.Buffers;
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;

namespace EquinoxCompanion;

internal sealed record HouseRouteReports(VentureLog[] History,Dictionary<(string Name,string Key),long> Entries,
    int Files,(string Name,string Key,long At)[] Recovered);

// Runs on a worker. Read only the locally generated diagnostic ZIPs, without
// extracting files, retaining the full report, or looking up game data.
internal static class HouseRouteReportReader
{
    private const int MaxBytes=32*1024*1024;
    private const string Prefix="equinox-test-";
    private sealed record Ventures(VentureLog?[]? History);
    private sealed record Navigation(DateTimeOffset At,ulong Character,string Kind,string Status);
    private sealed record RunLog(Navigation?[]? History);
    private sealed record Report(int SchemaVersion,string Mode,DateTimeOffset ExportedAt,string ReportId,string PluginVersion,
        Ventures? AutoVentures,HouseObservation?[]? HouseObservations,RunLog? KeyboundRunHistory);
    private static readonly JsonSerializerOptions Options=new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase};

    private static long CaptureTime(string path)
    {
        string file=Path.GetFileName(path);
        return file.Length>Prefix.Length+18 && file.AsSpan(Prefix.Length+16,2).SequenceEqual("-v") &&
            DateTimeOffset.TryParseExact(file.AsSpan(Prefix.Length,16),"yyyyMMdd-HHmmss'Z'",CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal,out var at)?at.ToUnixTimeSeconds():0;
    }

    private static Report? Load(string path,long captured)
    {
        using var file=File.OpenRead(path);
        if(file.Length is <=0 or >MaxBytes)return null;
        using var zip=new ZipArchive(file,ZipArchiveMode.Read);
        string stem=Path.GetFileNameWithoutExtension(path);
        if(zip.Entries.Count is <1 or >2 || zip.Entries.Count==2 && zip.GetEntry("PLAN-CHECK.txt")==null ||
            zip.GetEntry(stem+".json") is not {} entry || entry.Length is <=0 or >MaxBytes)return null;
        using var input=entry.Open();
        // Enforce a real decompression limit even if the ZIP header lies.
        int size=(int)entry.Length;
        var buffer=ArrayPool<byte>.Shared.Rent(size);
        try
        {
            input.ReadExactly(buffer,0,size);
            if(input.ReadByte()!=-1)return null;
            var report=JsonSerializer.Deserialize<Report>(buffer.AsSpan(0,size),Options);
            // Schema 9 already recorded approaches, before Auto Ventures shipped.
            if(report is not {SchemaVersion:9 or 10,Mode:"local-diagnostics",HouseObservations.Length:<=10000} ||
                report.AutoVentures?.History?.Length>100 || report.KeyboundRunHistory?.History?.Length>512 ||
                report.ExportedAt.ToUnixTimeSeconds()!=captured ||
                !Guid.TryParseExact(report.ReportId,"N",out _) || !Version.TryParse(report.PluginVersion,out _) ||
                !stem.EndsWith($"-v{report.PluginVersion}-{report.ReportId}",StringComparison.Ordinal))return null;
            return report;
        }
        finally{ArrayPool<byte>.Shared.Return(buffer,clearArray:true);}
    }

    private static bool RouteFailure(string message)
    {
        if(string.IsNullOrWhiteSpace(message) || message.Length>2048)return false;
        int split=message.IndexOf(" · ",StringComparison.Ordinal);
        return split>0 && message[..split] is "inside the FC workshop" or "inside the FC house" or "inside the private house" &&
            HouseRouteBook.PathProblem(message[(split+3)..])!=null;
    }

    private static bool RecoveredApproach(string status)=>!string.IsNullOrWhiteSpace(status) &&
        (status.StartsWith("Forward entry blocked · finding the estate entrance",StringComparison.Ordinal) ||
        status.StartsWith("Entrance forward step stopped: OutsideCorridor",StringComparison.Ordinal) ||
        status.StartsWith("Door approach blocked · trying a different angle",StringComparison.Ordinal));

    internal static HouseRouteReports Read(string directory,long now)
    {
        long oldest=now-30*86400;
        HashSet<VentureLog> history=[];
        Dictionary<(string Name,string Key),long> entries=[];
        HashSet<(ulong Actor,DateTimeOffset At)> stops=[];
        HashSet<(ulong Actor,string Name,string Key,DateTimeOffset At)> visits=[];
        int files=0;
        try
        {
            if(!Directory.Exists(directory))return new([],entries,0,[]);
            var recent=Directory.EnumerateFiles(directory,Prefix+"*-v*.zip")
                .Select(path=>(Path:path,At:CaptureTime(path))).Where(x=>x.At>0 && x.At>=oldest && x.At<=now)
                .OrderByDescending(x=>x.At).ThenBy(x=>x.Path,StringComparer.Ordinal).Take(160);
            foreach(var (path,captured) in recent)
            {
                Report? report;
                try{report=Load(path,captured);}
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or
                    JsonException or NotSupportedException or ArgumentException or OverflowException){continue;}
                if(report==null)continue;
                files++;
                foreach(var row in report.AutoVentures?.History??[])
                {
                    if(row==null || row.At<oldest || row.At>captured || string.IsNullOrWhiteSpace(row.Character) ||
                        row.Character.Length>64 || !RouteFailure(row.Message))continue;
                    // Multiple exports carry overlapping copies of the same 100 rows.
                    history.Add(new(row.At,row.Character.Trim(),row.Message));
                }
                foreach(var stop in report.KeyboundRunHistory?.History??[])
                {
                    if(stop is not {Kind:"navigation-stopped",Character:>0} || !RecoveredApproach(stop.Status))continue;
                    long at=stop.At.ToUnixTimeSeconds();
                    if(at>=oldest && at<=captured)stops.Add((stop.Character,stop.At));
                }
                foreach(var row in report.HouseObservations!)
                {
                    if(row is not {Kind:"house.entered",Actor.Name:{Length:>0 and <=64} name,
                        Address:{WorldId:>0,TerritoryTypeId:>0,Ward:>=1 and <=60,Plot:>=1 and <=60,
                            Room:0,Apartment:false,Workshop:false} house} || string.IsNullOrWhiteSpace(name))continue;
                    long at=row.ObservedAt.ToUnixTimeSeconds();
                    if(at<oldest || at>captured)continue;
                    var key=(name.Trim(),HouseRouteBook.Key(house.WorldId,house.TerritoryTypeId,house.Ward,house.Plot,false));
                    entries[key]=Math.Max(entries.GetValueOrDefault(key),at);
                    if(ulong.TryParse(row.Actor.ContentId,NumberStyles.None,CultureInfo.InvariantCulture,out var actor) && actor>0)
                        visits.Add((actor,key.Item1,key.Item2,row.ObservedAt));
                }
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException){/* Folder unavailable. */}
        // A later house can belong to a different trip. Require exactly one
        // verified door crossing by the same actor within 20 real seconds.
        var actors=visits.ToLookup(v=>v.Actor);
        HashSet<(string Name,string Key,long At)> recovered=[];
        foreach(var stop in stops)
        {
            var matches=actors[stop.Actor].Where(v=>v.At>=stop.At && (v.At-stop.At).TotalSeconds<=20).Take(2).ToArray();
            if(matches.Length==1)
                recovered.Add((matches[0].Name,matches[0].Key,matches[0].At.ToUnixTimeSeconds()));
        }
        return new(history.OrderByDescending(l=>l.At).ToArray(),entries,files,recovered.OrderBy(r=>r.At).ToArray());
    }
}
