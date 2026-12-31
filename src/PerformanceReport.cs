using System.Diagnostics;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private readonly PerformanceHitchHistory performanceHitches=new();
    private readonly RollingPerformance frameworkIntervals=new();
    private readonly PerformanceHitchHistory frameworkHitches=new();
    private long performanceFrame,performanceContextFrame=-1;
    private double previousFrameworkClock;
    private TimeSpan previousGcPause;
    private int previousFullCollections;
    private double frameUpdateMs,frameDrawMs;
    private object? performanceHitchContext;
    private string performanceContextStage="";
    private readonly DateTimeOffset performanceStartedAt=DateTimeOffset.UtcNow;
    private DateTimeOffset performanceResetAt=DateTimeOffset.UtcNow;
    private void BeginPerformanceFrame()
    {
        performanceFrame++;
        var clock=PerformanceClock;
        var pause=GC.GetTotalPauseDuration();
        var full=GC.CollectionCount(2);
        if(previousFrameworkClock>0){
            var elapsed=(clock-previousFrameworkClock)*1000;
            frameworkIntervals.Record("Whole-game framework interval",elapsed,clock);
            // A gap ends before this update begins. Preserve the work in the
            // preceding frame even when no individual callback crossed 16 ms.
            object? context=elapsed>=100?new {
                previousFrame=performanceFrame-1,companionUpdateMs=frameUpdateMs,companionDrawMs=frameDrawMs,
                processGcPauseMs=(pause-previousGcPause).TotalMilliseconds,
                processGen2Collections=full-previousFullCollections,saveWorkerBusy=configurationWriter?.Busy==true
            }:null;
            frameworkHitches.Record(performanceFrame,"Whole-game framework interval",elapsed,clock,DateTimeOffset.UtcNow,context);
        }
        previousFrameworkClock=clock;
        previousGcPause=pause;
        previousFullCollections=full;
        frameUpdateMs=frameDrawMs=0;
    }
    private void RecordPerformanceSample(string stage,double milliseconds)
    {
        if(stage=="Update")frameUpdateMs+=milliseconds;
        if(stage=="Draw")frameDrawMs+=milliseconds;
        var clock=PerformanceClock;rollingPerformance.Record(stage,milliseconds,clock);
        if(!double.IsFinite(milliseconds)||milliseconds<PerformanceHitchHistory.ThresholdMs)return;
        // The first slow stage holds the most specific window / operation.
        // Reuse that snapshot for enclosing stages instead of scanning every window again.
        if(performanceContextFrame!=performanceFrame){
            performanceContextFrame=performanceFrame;performanceContextStage=stage;
            try{performanceHitchContext=CapturePerformanceContext();}
            catch{performanceHitchContext=null;} // Diagnostics must never stop the plugin.
        }
        performanceHitches.Record(performanceFrame,stage,milliseconds,clock,DateTimeOffset.UtcNow,performanceHitchContext);
    }
    private object CapturePerformanceContext()
    {
        var work=CurrentIndicatorWork();
        var open=windows.Windows.Concat(welcomeWindows.Windows)
            .Where(w=>w.IsOpen).Select(w=>w.WindowName).Distinct().ToArray();
        static string Brief(string? s)=>s is null?"":s.Length<=240?s:s[..240];
        return new {
            loggedIn=Player.IsLoaded,territory=Client.TerritoryType,section=config.CompanionSection,openWindows=open,window=measuredWindow,windowPhase=measuredWindowPhase,windowOpening=measuredWindowOpening,operation=measuredOperation,
            firstSlowStage=performanceContextFrame==performanceFrame?performanceContextStage:"",marketActiveTab,retrievalInventoryView,retrievalPlansView,
            organizerPlanItems=retrievalItems.Length,organizerPreviewItems=retrievalPreview.Length,retainerToolsMaterials,
            lastBellMaterialRows=retainerMaterialRowsDrawn,
            activity=work?.Label??"Idle",progress=work?.Count??"",detail=Brief(work?.Detail),
            celebrationChecking=celebrationEventWork!=null,celebrationStatus=Brief(eventCelebrationStatus),celebrationLastTrigger,celebrationLastTriggerAt,
            cofferAutoStatus=Brief(cofferAutoStatus),cofferStatus=Brief(cofferStatus),
            gardenCare=gardenCareRun?.Running==true,seller=sellerRun?.Running==true,organizer=organizeRunning,
            keyboundBuying,keyboundPlanDataPending,keyboundPlanWaiting,keyboundStartPending=keyboundStartRequest!=null,followArmed=followSession.Armed,
            saveWarmupPending=configurationWarmup is {IsCompleted:false},savePending=configurationDirty,saveWorkerBusy=configurationWriter?.Busy==true,
            syncInFlight=syncTask!=null,syncStatus=Brief(syncStatus),pendingSyncRecords,
            managedBytes=GC.GetTotalMemory(false),allocatedBytes=GC.GetTotalAllocatedBytes(false),
            gc0=GC.CollectionCount(0),gc1=GC.CollectionCount(1),gc2=GC.CollectionCount(2)
        };
    }
    private T CaptureDiagnosticState<T>(string stage,Func<T> capture)
    {
        var started=Stopwatch.GetTimestamp();
        try{return capture();}
        finally{RecordPerformanceElapsed("Export: "+stage,started);}
    }
    private object CapturePerformanceReport()
    {
        var clock=PerformanceClock;var recent=rollingPerformance.Snapshot(clock);
        return new {
            schemaVersion=1,capturedAtUtc=DateTimeOffset.UtcNow,pluginVersion=typeof(Plugin).Assembly.GetName().Version?.ToString(),
            startedAtUtc=performanceStartedAt,resetAtUtc=performanceResetAt,framesObserved=performanceFrame,
            units="milliseconds",recentWindowSeconds=60,hitchThresholdMs=PerformanceHitchHistory.ThresholdMs,
            hitchCapacity=PerformanceHitchHistory.Capacity,hitchRetentionSeconds=PerformanceHitchHistory.RetentionSeconds,
            notes="Stage timings overlap: do not add nested stages. Frame IDs correlate samples from the same framework update/draw. Whole-game intervals include game work, other plugins, loading and frame limiting; they do not attribute blame to Companion. GC/memory counters are process-wide. Histories are bounded; exports contain no pairing key.",
            maxDrawMs,maxUpdateMs,maxSnapshotMs,configurationError,lastSaveMetrics,
            stages=performanceStages.ToDictionary(x=>x.Key,x=>x.Value),recent,
            worstStageHistory=performanceHitches.WorstSnapshot(clock),worstWholeGameIntervals=frameworkHitches.WorstSnapshot(clock),
            slowStageHistory=performanceHitches.Snapshot(clock),totalSlowStageSamples=performanceHitches.TotalRecorded,
            wholeGameFrameIntervals=frameworkIntervals.Snapshot(clock),current=CapturePerformanceContext(),
            dataSizes=new {discoveries=config.Discoveries.Count,houses=config.Houses.Count,planting=config.Planting.Count,tending=config.Tending.Count,
                people=config.SharedRoster?.People.Length??0,characters=config.SharedRoster?.People.Sum(p=>p.Characters.Length)??0,
                itemLocations=config.SharedRoster?.ItemLocations?.Length??0,adventures=adventureBoards.Length,
                housingHistoryBuildMs=housingHistoryProjection.BuildMs,housingHistoryInFlight=housingHistoryProjection.Busy,submarineHistoryBuildMs=submarineDisplayCache.BuildMs,submarineHistoryInFlight=submarineDisplayCache.Busy,keyboundStorageInFlight=keyboundStorageTask is {IsCompleted:false},keyboundStorageCount,gardenNoticeBuildMs,gardenNoticeInFlight=gardenNoticeTask is {IsCompleted:false},celebrationHistoryRecords=celebrationHistory.IndexedRecords,celebrationHistoryBuildMs,celebrationHistoryInFlight=celebrationHistoryTask is {IsCompleted:false},
                observationIndexRecords=discoveryReads.IndexedRecords,observationIndexRevision=discoveryReads.Revision},
            features=new {config.SyncEnabled,config.SyncCharacterDetails,config.SyncCollections,config.EnableFollowThem,config.EnableRetriever,
                config.EnableGilTrader,config.EnableCofferMarkers,config.EnableKeyboundBrawler,config.WorkIndicatorEnabled},
            optionalTools=optionalToolFailures.ToDictionary(x=>x.Key,x=>x.Value),
            runtime=new {version=Environment.Version.ToString(),os=Environment.OSVersion.VersionString,processors=Environment.ProcessorCount,is64Bit=Environment.Is64BitProcess}
        };
    }
    private void ResetPerformanceReport()
    {
        rollingPerformance.Clear();frameworkIntervals.Clear();frameworkHitches.Clear();performanceHitches.Clear();performanceStages.Clear();
        performancePanelRows=[];performanceGameRow=null;performanceContextStage="";nextPerformancePanelRead=0;maxDrawMs=maxUpdateMs=maxSnapshotMs=0;
        previousFrameworkClock=0;performanceContextFrame=-1;performanceHitchContext=null;performanceResetAt=DateTimeOffset.UtcNow;
    }
}
