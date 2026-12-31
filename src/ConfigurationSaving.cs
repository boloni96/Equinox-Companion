using System.Diagnostics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private LatestSnapshotWriter<Configuration> configurationWriter = null!;
    private readonly ConfigurationFile.HistoryCache saveHistory=new();
    private sealed record SaveMetrics(double ElapsedMs,long AllocatedBytes,int ReusedEvents,int CacheBytes);
    private volatile SaveMetrics? lastSaveMetrics;
    private void WriteConfiguration(string path,Configuration snapshot)
    {
        var started=Stopwatch.GetTimestamp();
        long before=GC.GetAllocatedBytesForCurrentThread();
        ConfigurationFile.Save(path,snapshot,saveHistory);
        lastSaveMetrics=new SaveMetrics(Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            GC.GetAllocatedBytesForCurrentThread()-before,saveHistory.Hits*ConfigurationFile.HistoryCache.BlockSize,saveHistory.Bytes);
    }
    private bool configurationDirty;
    // Pure managed defaults only: prepare serializer metadata away from the game thread.
    private Task? configurationWarmup;
    private void BeginConfigurationWarmup()=>configurationWarmup=Task.Run(()=>{_ = new Configuration().Snapshot();});
    private DateTimeOffset configurationDue;
    private double maxDrawMs,maxUpdateMs,maxSnapshotMs;
    private string configurationError="";
    private Exception? configurationLastFailure;
    private readonly Dictionary<string, double> performanceStages = [];
    private void TrackPerformance(string stage, long started)
    {
        var ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        performanceStages[stage] = Math.Max(performanceStages.GetValueOrDefault(stage), ms);
        RecordPerformanceSample(stage,ms);
    }
    private long configurationRevision;
    private void SaveConfiguration()
    {
        configurationRevision++;
        // Coalesce a burst without postponing persistence indefinitely.
        if(!configurationDirty)configurationDue=DateTimeOffset.UtcNow.AddSeconds(2);
        configurationDirty=true;
    }
    private void PumpConfiguration()
    {
        if(configurationWriter.Failure is {} error)
        {
            configurationError="Local save failed: "+error.GetType().Name+". Retrying; keep Companion loaded.";
            configurationDirty=true;
            if(!ReferenceEquals(configurationLastFailure,error)){
                configurationLastFailure=error;configurationDue=DateTimeOffset.UtcNow.AddSeconds(error is OutOfMemoryException?30:5);
                Log.Error(error,"Equinox configuration write failed; previous save preserved.");
            }
        }
        else {configurationError="";configurationLastFailure=null;}
        // Keep edits dirty while serialization is busy; capture the newest state once free.
        if(configurationWarmup is {IsCompleted:false})return;
        if(configurationWarmup is {} warmup){_ = warmup.Exception;configurationWarmup=null;}
        if(!SaveSnapshotPolicy.Ready(configurationDirty,configurationWriter.Busy,DateTimeOffset.UtcNow,configurationDue))return;
        var started=Stopwatch.GetTimestamp();
        try{var snapshot=config.Snapshot();configurationWriter.Enqueue(snapshot);configurationDirty=false;}
        catch(Exception e){configurationDue=DateTimeOffset.UtcNow.AddSeconds(5);configurationError="Local snapshot failed: "+e.GetType().Name;}
        finally{maxSnapshotMs=Math.Max(maxSnapshotMs,Stopwatch.GetElapsedTime(started).TotalMilliseconds);RecordPerformanceElapsed("Save snapshot",started); }
    }
    private void FlushConfiguration()
    {
        try{configurationWriter.Flush(config.Snapshot());configurationDirty=false;}
        catch(Exception e){Log.Error(e,"Equinox local save failed during unload; retain the previous saved configuration.");}
    }
    private void Update(IFramework framework)
    {
        BeginPerformanceFrame();
        var started=Stopwatch.GetTimestamp();
        try{UpdateCore(framework);PumpConfiguration();WarmTerritorySurface();}
        finally{maxUpdateMs=Math.Max(maxUpdateMs,Stopwatch.GetElapsedTime(started).TotalMilliseconds);RecordPerformanceElapsed("Update",started); }
    }
    private void Draw()
    {
        var started=Stopwatch.GetTimestamp();
        try{DrawCore();}
        finally{maxDrawMs=Math.Max(maxDrawMs,Stopwatch.GetElapsedTime(started).TotalMilliseconds);RecordPerformanceElapsed("Draw",started); }
    }
    private void DrawPerformanceDiagnostics()
    {
        ImGui.TextUnformatted("Performance since reset (milliseconds)");
        ImGui.TextUnformatted($"Peak draw: {maxDrawMs:F2} · update: {maxUpdateMs:F2} · save snapshot: {maxSnapshotMs:F2}");
        ImGui.TextUnformatted(configurationDirty||configurationWriter.Busy?"Local save pending…":"Local save complete.");
        if(configurationError.Length>0)ImGui.TextWrapped(configurationError);
        foreach(var stage in performanceStages.OrderByDescending(x => x.Value)) ImGui.TextUnformatted($"{stage.Key}: {stage.Value:F2} ms peak");
        if(ImGui.Button("Reset timing measurements")) ResetPerformanceReport();
        SettingsHelp("Reset, reproduce one hitch, then note these values. File serialization and writing run on a single background worker. These timings do not measure other plugins or the game's rendering.");
        ImGui.Separator();
    }
}
