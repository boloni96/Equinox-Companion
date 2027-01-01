namespace EquinoxCompanion;

// A transition belongs to one uninterrupted run, character and location.
// Never adopt dialogue or a movie already open when the run starts/resumes.
internal sealed class RoutineStoryGate
{
    private object? owner;
    private ulong actor;
    private uint world, territory;
    private bool inherited;
    private string page="";
    private DateTimeOffset pageReady,sceneReady,sceneEnded;
    private int attempts;
    internal readonly WorkshopEscapeRetry Escape=new();
    internal bool Scene {get;private set;}
    internal bool Confirmed {get;private set;}
    internal bool Active=>owner!=null;
    internal bool Matches(object? run,ulong cid,uint w,uint zone)=>
        run!=null && ReferenceEquals(owner,run) && actor==cid && world==w && territory==zone;

    internal void Reset()
    {
        owner=null;
        inherited=Scene=Confirmed=false;sceneEnded=default;
        Escape.Reset();
        ForgetPage();
    }

    internal bool Observe(object? run,ulong cid,uint w,uint zone,bool talk,bool scene,DateTimeOffset now)
    {
        if(run==null || cid==0 || w==0 || zone==0){Reset();return false;}
        if(!Matches(run,cid,w,zone))
        {
            Reset();
            owner=run;actor=cid;world=w;territory=zone;
            inherited=talk || scene;
        }
        if(!talk && !scene)inherited=false;
        if(inherited)return false;
        // A single missed movie flag must not restart its retry budget or
        // confirm the same question a second time. Input still stops at once.
        if(Scene && !scene)
        {
            if(sceneEnded==default)sceneEnded=now;
            if(now-sceneEnded<TimeSpan.FromMilliseconds(650))return false;
        }
        sceneEnded=default;
        if(Scene!=scene)
        {
            Scene=scene;Confirmed=false;Escape.Reset();ForgetPage();
            sceneReady=now.AddMilliseconds(550);
        }
        if(!talk)ForgetPage();
        return talk || scene;
    }

    internal bool CanOpen(DateTimeOffset now)=>Scene && !Confirmed && now>=sceneReady && Escape.Ready(now);
    internal bool Confirm(bool verified,bool enabled)
    {
        if(!Scene || Confirmed || !verified || !enabled)return false;
        Confirmed=true;
        return true;
    }
    internal void ForgetPage(){page="";attempts=0;pageReady=default;}
    internal void HoldPage(DateTimeOffset now)
    {
        if(pageReady<now.AddMilliseconds(850))pageReady=now.AddMilliseconds(850);
    }
    internal bool Advance(string line,bool blocked,DateTimeOffset now,DateTimeOffset lastClick)
    {
        if(!Active || inherited || Confirmed || blocked || string.IsNullOrWhiteSpace(line))
        {HoldPage(now);return false;}
        if(line!=page){page=line;attempts=0;pageReady=now.AddMilliseconds(850);}
        if(now<pageReady || now-lastClick<TimeSpan.FromMilliseconds(1000) || attempts>=3)return false;
        attempts++;
        pageReady=now.AddSeconds(2);
        return true;
    }
}
