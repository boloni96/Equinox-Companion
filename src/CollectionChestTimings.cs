using System;
using System.Collections.Generic;

namespace EquinoxCompanion;

// Measured on the game thread. These observations never authorize a move.
internal sealed class CollectionChestTimings
{
    private const int Capacity=40;
    private readonly Queue<object> samples=new(Capacity);
    private int count;
    private uint page,item;
    private DateTimeOffset? observed,previous,started,sent;
    private bool request,locked;
    private long gapRequest,gapLock,gapBoth,dispatchLock,nativeLock;

    internal void Reset()
    {
        samples.Clear();
        count=0;
        observed=previous=started=sent=null;
        request=locked=false;
        ClearWaits();
    }

    private void ClearWaits()=>gapRequest=gapLock=gapBoth=dispatchLock=nativeLock=0;
    private static long Ms(long ticks)=>ticks/TimeSpan.TicksPerMillisecond;
    private static long Elapsed(DateTimeOffset from,DateTimeOffset to)=>Ms(Math.Max(0,(to-from).Ticks));

    // Attribute each frame interval to the flags observed at its start.
    // Split intervals at state transitions even if Poll runs later in the frame.
    private void Advance(DateTimeOffset now)
    {
        if(observed is {} last && now>last){
            long ticks=(now-last).Ticks;
            if(started==null && previous!=null){
                if(request)gapRequest+=ticks;
                if(locked)gapLock+=ticks;
                if(request && locked)gapBoth+=ticks;
            }else if(locked && started!=null){
                if(sent==null)dispatchLock+=ticks;
                else nativeLock+=ticks;
            }
        }
        observed=now;
    }

    internal void Poll(DateTimeOffset now,bool waitingRequest,bool waitingChestLock)
    {
        Advance(now);
        request=waitingRequest;
        locked=waitingChestLock;
    }

    internal void Start(DateTimeOffset now,uint page,uint item)
    {
        Advance(now);
        if(started!=null){previous=null;ClearWaits();} // Abandoned plan, no confirmed interval.
        this.page=page;
        this.item=item;
        started=now;
        sent=null;
    }

    internal void Sent(DateTimeOffset now)
    {
        if(started==null || sent!=null)return;
        Advance(now);
        sent=now;
    }

    private object Reading(DateTimeOffset at)=>new {
        started, page=started.HasValue?page:(uint?)null, item=started.HasValue?item:(uint?)null,
        gapMs=previous is {} end?Elapsed(end,started??at):(long?)null,
        gapJournalMs=Ms(gapRequest),gapChestLockMs=Ms(gapLock),gapOverlapMs=Ms(gapBoth),
        dispatchMs=started is {} begin?Elapsed(begin,sent??at):(long?)null,dispatchLockMs=Ms(dispatchLock),
        nativeMs=sent is {} dispatched?Elapsed(dispatched,at):(long?)null,nativeLockMs=Ms(nativeLock)
    };

    internal void Confirmed(DateTimeOffset now)
    {
        if(sent==null)return;
        Advance(now);
        if(samples.Count==Capacity)samples.Dequeue();
        samples.Enqueue(Reading(now));
        count++;
        previous=now;
        started=sent=null;
        ClearWaits();
    }

    internal object Snapshot(DateTimeOffset now)=>new {
        count,observed,lastConfirmed=previous,
        current=started==null && previous==null?null:Reading(observed??now),
        samples=samples.ToArray()
    };
}
