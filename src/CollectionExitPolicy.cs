namespace EquinoxCompanion;

internal enum CollectionExitArea { Unknown, Workshop, Hall, Yard, Other }
internal enum CollectionExitAction { Wait, Approach, Confirm, NextDoor, Arrived, Stop }

// Only a checked estate handoff can use a door. Keep the original door and
// character pinned between interaction and the localized Yes/No question.
internal sealed class CollectionExitPolicy(CollectionExitArea area)
{
    internal CollectionExitArea Area {get;private set;}=area;
    internal uint ExitId=>Area switch {
        CollectionExitArea.Workshop=>2005124, // Stairway to Main Hall
        CollectionExitArea.Hall=>2002738,     // Exit
        _=>0
    };
    internal ulong Door {get;private set;}
    internal bool Confirmed {get;private set;}
    private DateTimeOffset sent;

    internal static bool Eligible(bool donor,bool accepted,string venue,int lines,bool started,bool armed) =>
        donor && accepted && venue=="estate" && lines>0 && !started && !armed;

    internal bool Interacted(ulong door,uint id,DateTimeOffset now)
    {
        if(Door!=0 || door==0 || id==0 || id!=ExitId)return false;
        Door=door;sent=now;
        return true;
    }

    internal CollectionExitAction Next(CollectionExitArea live,DateTimeOffset now)
    {
        if(ExitId==0 || live==CollectionExitArea.Other)return CollectionExitAction.Stop;
        if(live==CollectionExitArea.Unknown)return CollectionExitAction.Wait;
        if(live==CollectionExitArea.Yard)return CollectionExitAction.Arrived;
        if(live!=Area){
            if(Area!=CollectionExitArea.Workshop || live!=CollectionExitArea.Hall)
                return CollectionExitAction.Stop;
            Area=live;Door=0;Confirmed=false;sent=default;
            return CollectionExitAction.NextDoor;
        }
        if(Door==0)return CollectionExitAction.Approach;
        if(now<sent || now-sent>TimeSpan.FromSeconds(Confirmed?45:12))return CollectionExitAction.Stop;
        return Confirmed?CollectionExitAction.Wait:CollectionExitAction.Confirm;
    }

    internal bool CanConfirm(ulong target,uint id,string expected,string actual,DateTimeOffset now) =>
        Door!=0 && Door==target && ExitId==id && !Confirmed && now>=sent && now-sent<=TimeSpan.FromSeconds(12) &&
        !string.IsNullOrWhiteSpace(expected) && NativeEventPolicy.Prompt(expected,actual);

    internal void Confirm(DateTimeOffset now){Confirmed=true;sent=now;}
}
