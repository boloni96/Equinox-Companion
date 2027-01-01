namespace EquinoxCompanion;

// Keep the actual queue and its terminal group, even if the selected queue
// has the same display name as the previous one. A queue alone isn't a run.
internal sealed class WorkshopReconnectPolicy(WorkshopQueueSave queue,uint home,ulong company)
{
    internal readonly WorkshopQueueSave Queue=queue;
    internal readonly ulong Owner=queue.Character,Company=company;
    internal readonly uint World=home;
    private readonly RetrievalEntry[] source=queue.Items;
    private readonly int completed=queue.Completed;
    private readonly string through=queue.SplitThroughGroup,house=queue.House;
    private readonly bool frames=queue.AutoFrames,quick=queue.QuickSynthesisAll;
    private readonly int buffer=queue.MaterialBufferPercent;

    internal bool Matches(WorkshopQueueSave? current,ulong owner,uint world,ulong fc)=>
        Owner!=0 && Owner==owner && World!=0 && World==world && Company!=0 && Company==fc &&
        ReferenceEquals(Queue,current) && Queue.Character==owner && (Queue.World==0 || Queue.World==world) &&
        ReferenceEquals(source,Queue.Items) && Queue.Completed==completed && Queue.House==house &&
        Queue.SplitThroughGroup==through && Queue.AutoFrames==frames && Queue.QuickSynthesisAll==quick &&
        Queue.MaterialBufferPercent==buffer;

    internal static bool RestartGathering(bool verified,bool running,bool busy,bool complete,bool interrupted)=>
        verified && !running && !busy && !complete && interrupted;

    // Unfinished manual withdrawals use absolute bag targets. A newly received
    // stack (including a transfer that settled during logout) counts exactly once.
    internal static RetrievalEntry[] Targets(WorkshopBulkBatch[] batches,RetrievalQuality quality,Func<uint,int> held)
    {
        var entries=batches.SelectMany(b=>b.RetainerParts.Length==0?new[]{b}:b.RetainerParts)
            .Where(b=>b.Quality==quality).SelectMany(b=>b.Items);
        return RetainerRetrieval.Combine(entries).Select(e=>e with{Quantity=checked(e.Quantity+held(e.ItemId))}).ToArray();
    }
    internal static RetrievalEntry[] Outstanding(RetrievalEntry[] targets,Func<uint,int> held)=>
        targets.Select(e=>e with{Quantity=Math.Max(0,e.Quantity-held(e.ItemId))}).Where(e=>e.Quantity>0).ToArray();
}
