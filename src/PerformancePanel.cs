using System.Diagnostics;
using Dalamud.Bindings.ImGui;
namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private readonly RollingPerformance rollingPerformance=new();
    private PerformanceReading[] performancePanelRows=[];
    private PerformanceReading? performanceGameRow;
    private double nextPerformancePanelRead;
    private static double PerformanceClock=>(double)Stopwatch.GetTimestamp()/Stopwatch.Frequency;
    private void RecordPerformanceElapsed(string stage,long started)=>RecordPerformanceSample(stage,Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    private void ExportPerformanceReport()
    {
        if(DiagnosticExportBusy)return;
        diagnosticExportError="";exportPath=null;
        try{
            var directory=System.IO.Path.Combine(Pi.GetPluginConfigDirectory(),"exports");
            var at=DateTimeOffset.UtcNow;
            var version=typeof(Plugin).Assembly.GetName().Version?.ToString();
            diagnosticExportTask=DiagnosticExportWriter.StartPerformance(directory,CapturePerformanceReport(),version,at,json);
        }catch(Exception ex){
            diagnosticExportError="Performance export failed ("+ex.GetType().Name+"). Try again or open the logs folder.";
        }
    }
    private void DrawRecentPerformanceDiagnostics()
    {
        var clock=PerformanceClock;
        if(clock>=nextPerformancePanelRead){performancePanelRows=rollingPerformance.Snapshot(clock);performanceGameRow=frameworkIntervals.Snapshot(clock).FirstOrDefault();nextPerformancePanelRead=clock+.5;}
        if(performanceGameRow is {RecentSamples:>0} game){
            ImGui.TextWrapped($"Whole game · {game.AverageMs:F1} ms average · {game.RecentPeakMs:F1} ms peak · {game.RecentOver50Ms} intervals ≥50 ms");
            if(ImGui.IsItemHovered())ImGui.SetTooltip("Includes the game, loading screens and other plugins. Individual Companion times appear below.");
        }
        ImGui.TextDisabled("Companion · last 60 seconds · milliseconds");
        SettingsHelp("Average and peak use only samples from the last 60 seconds. Hover for the last measurement and session peak. Stages can overlap; do not add them together. These timings measure Companion work, not game FPS or other plugins.");
        if(ImGui.BeginTable("Performance941", 4, ImGuiTableFlags.SizingFixedFit))
        {
            ImGui.TableSetupColumn("Work");ImGui.TableSetupColumn("Average");ImGui.TableSetupColumn("Peak");ImGui.TableSetupColumn("≥16 ms");ImGui.TableHeadersRow();
            foreach(var row in performancePanelRows)
            {
                ImGui.TableNextRow();ImGui.TableNextColumn();ImGui.TextUnformatted(row.Stage);
                if(ImGui.IsItemHovered())ImGui.SetTooltip($"Last: {row.LastMs:F2} ms · {row.AgeSeconds:F0}s ago\nSession peak: {row.LifetimePeakMs:F2} ms\nRecent samples: {row.RecentSamples}\n≥8 ms {row.RecentOver8Ms} · ≥16 ms {row.RecentOver16Ms} · ≥33 ms {row.RecentOver33Ms} · ≥50 ms {row.RecentOver50Ms}\nSession ≥16 ms {row.LifetimeOver16Ms}");
                ImGui.TableNextColumn();ImGui.TextUnformatted(row.RecentSamples>0?row.AverageMs.ToString("F2"):"—");
                ImGui.TableNextColumn();ImGui.TextUnformatted(row.RecentSamples>0?row.RecentPeakMs.ToString("F2"):"—");
                ImGui.TableNextColumn();ImGui.TextUnformatted(row.RecentSamples>0?row.RecentOver16Ms.ToString("N0"):"—");
            }
            ImGui.EndTable();
        }
        ImGui.TextWrapped("Exports include these timings and up to 256 slow-stage samples from the last 10 minutes, with activity context. No recording needs to be started.");
        ImGui.BeginDisabled(DiagnosticExportBusy);
        if(ImGui.SmallButton("Export performance report"))ExportPerformanceReport();
        ImGui.EndDisabled();
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Timings and activity only. Use Export diagnostics above for full plans and logs.");
        DrawDiagnosticReportResult("performance");
        ImGui.TextDisabled(configurationDirty||configurationWriter.Busy?"Local save pending…":"Local save complete.");
        if(configurationError.Length>0)ImGui.TextWrapped(configurationError);
        if(ImGui.SmallButton("Reset measurements"))ResetPerformanceReport();
    }
}
