namespace EquinoxCompanion;
public sealed partial class Plugin
{
    private readonly Dictionary<(string Name,string Phase),(string Label,long Frame)> measuredWindows=[];
    private string measuredWindow="",measuredOperation="",measuredWindowPhase="";
    private bool measuredWindowOpening;
    // Stack-only timing for frame callbacks. Does not create a delegate per stage.
    private readonly struct StageTimer : IDisposable
    {
        private readonly Plugin owner;
        private readonly string stage,previousStage;
        private readonly long start;
        internal StageTimer(Plugin plugin,string label){
            previousStage=plugin.callbackStage;plugin.callbackStage=label;
            owner=plugin;stage=label;start=System.Diagnostics.Stopwatch.GetTimestamp();
        }
        public void Dispose(){owner.callbackStage=previousStage;owner.RecordPerformanceElapsed(stage,start);}
    }
    private StageTimer TimeStage(string label)=>new(this,label);
    private void MeasureWindow(string name,Action draw,string phase="Draw",bool resizable=true)
    {
        if(phase=="Draw" && resizable && PauseWindowDraw(name))return;
        var previous=measuredWindow;var previousOpening=measuredWindowOpening;var previousPhase=measuredWindowPhase;
        var known=measuredWindows.TryGetValue((name,phase),out var cached);
        var label=known?cached.Label:"Window: "+name.Split("###")[0].TrimStart('#')+(phase=="Draw"?"":" · "+phase);
        measuredWindow=name;measuredWindowPhase=phase;measuredWindowOpening=phase=="OnOpen"||(phase=="Draw"&&(!known||cached.Frame<performanceFrame-1));
        measuredWindows[(name,phase)]=(label,performanceFrame);
        var started=System.Diagnostics.Stopwatch.GetTimestamp();
        try{draw();}finally{
            RecordPerformanceElapsed(label,started);
            measuredWindow=previous;measuredWindowOpening=previousOpening;measuredWindowPhase=previousPhase;
        }
    }
    private void MeasureWork(string stage,Action work)
    {
        var previous=measuredOperation;measuredOperation=stage;
        var started=System.Diagnostics.Stopwatch.GetTimestamp();
        try{work();}finally{
            RecordPerformanceElapsed(stage,started);measuredOperation=previous;
        }
    }
    private T MeasureWork<T>(string stage,Func<T> work)
    {
        var previous=measuredOperation;measuredOperation=stage;
        var started=System.Diagnostics.Stopwatch.GetTimestamp();
        try{return work();}finally{
            RecordPerformanceElapsed(stage,started);measuredOperation=previous;
        }
    }

}
