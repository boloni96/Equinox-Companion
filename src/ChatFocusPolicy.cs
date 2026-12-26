namespace EquinoxCompanion;

internal enum ChatWait { Walk, Flight, FollowStop, QuestScene, WorkshopScene, HelperScene, Keybound }

// Only an active step waiting on text entry can request a focus change.
// A later step, another character or a newly opened field starts over.
internal sealed class ChatFocusPolicy
{
    private (ChatWait Step,ulong Owner,uint Zone,nint Field) key;
    private DateTimeOffset since,last,attempted;
    private int attempts;

    internal void Reset()
    {
        key=default;
        since=last=attempted=default;
        attempts=0;
    }

    internal static bool Empty(long rawBytes,long evaluatedBytes,int inputLength,int completionDepth)=>
        rawBytes==1 && evaluatedBytes==1 && inputLength==0 && completionDepth==0;

    internal bool Ready(DateTimeOffset now,ChatWait step,ulong owner,uint zone,nint field,bool empty)
    {
        if(!empty || owner==0 || zone==0 || field==0){Reset();return false;}
        var current=(step,owner,zone,field);
        if(current!=key || now<last || now-last>TimeSpan.FromSeconds(1)){
            Reset();
            key=current;since=now;
        }
        last=now;
        if(now-since<TimeSpan.FromMilliseconds(1500) || attempts>=2 ||
           attempts>0 && now-attempted<TimeSpan.FromSeconds(3))return false;
        attempts++;attempted=now;
        return true;
    }
}
