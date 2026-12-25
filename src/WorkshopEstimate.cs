namespace EquinoxCompanion;

// Sample remaining units rather than counting animation ticks. A pause is
// measured separately, so a long character switch is never a slow craft.
internal sealed class WorkshopEstimate
{
    internal readonly string Key,Kind;
    internal readonly ulong Owner;
    private DateTimeOffset last;
    private long baseline;
    internal long Left {get;private set;}
    internal double Active {get;private set;}
    internal double Breaks {get;private set;}
    internal string Pause {get;private set;}="";
    internal int Samples {get;private set;}
    internal WorkshopEstimate(ulong owner,string kind,string key,long units,DateTimeOffset now)
    {
        Owner=owner;Kind=kind;Key=key;last=now;baseline=Left=units;
    }
    internal void Sample(DateTimeOffset now,long units,string pause="")
    {
        if(now<last)return;
        double dt=(now-last).TotalSeconds;
        last=now;
        if(pause.Length>0 || Pause.Length>0)Breaks+=dt;
        else Active+=dt;
        Pause=pause;
        if(Pause.Length>0)return;
        if(units>Left){
            // Material consumption or a changed queue invalidates the old rate.
            Active=Breaks=0;baseline=units;Samples=0;
        }else if(units<Left)Samples++;
        Left=units;
    }
    internal double? RemainingSeconds(bool includeBreaks)
    {
        long progress=baseline-Left;
        if(Left==0)return 0;
        if(progress<=0 || Samples<2 || Active<20)return null;
        return (Active+(includeBreaks?Breaks:0))*Left/progress;
    }
}
