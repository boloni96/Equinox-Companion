namespace EquinoxCompanion;

// A retry may only top up the initial bag targets. A timeout awaiting a
// transaction is ambiguous even when its receipt has not appeared in bags.
internal enum WorkshopReceiptStep { Wait, Complete, TopUp, Review }
internal sealed class WorkshopReceiptRecovery
{
    internal int Retries {get;private set;}
    private DateTimeOffset until,stable;
    private RetrievalEntry[]? sample;

    internal static RetrievalEntry[] Missing(RetrievalEntry[] items,IReadOnlyDictionary<uint,int> goals,Func<uint,int> held)=>
        items.Select(e=>e with{Quantity=Math.Max(0,goals[e.ItemId]-held(e.ItemId))})
            .Where(e=>e.Quantity>0).ToArray();

    internal WorkshopReceiptStep Check(DateTimeOffset now,bool settled,RetrievalEntry[] missing,string status,bool chest=false)
    {
        // Positive end states only. Stops, user cancellations and unverified receipts never retry.
        bool finished=chest ? status.Contains(" transfers confirmed · ",StringComparison.Ordinal)
            :status=="Ready" || status.StartsWith("Complete · ",StringComparison.Ordinal) ||
                status.StartsWith("Finished checking retainers · ",StringComparison.Ordinal);
        if(!finished)return WorkshopReceiptStep.Review;
        if(until==default)until=now.AddSeconds(15);
        if(now>=until)return WorkshopReceiptStep.Review;
        if(!settled){sample=null;return WorkshopReceiptStep.Wait;}
        if(missing.Length==0)return WorkshopReceiptStep.Complete;
        if(sample==null || !sample.SequenceEqual(missing)){
            sample=missing;stable=now.AddSeconds(2);return WorkshopReceiptStep.Wait;
        }
        if(now<stable)return WorkshopReceiptStep.Wait;
        if(Retries>=2)return WorkshopReceiptStep.Review;
        Retries++;
        until=default;sample=null;
        return WorkshopReceiptStep.TopUp;
    }
}

// Preserve the original queue and its receipts across a World Visit or DC login.
internal sealed class WorkshopHomeGuard(WorkshopQueueSave queue,uint home,ulong company)
{
    private readonly string signature=WorkshopHelpPlan.Key(queue);
    private readonly bool quick=queue.QuickSynthesisAll;
    private readonly WorkshopBatchCheckpoint? checkpoint=queue.BatchCheckpoint;
    internal bool Matches(WorkshopQueueSave? current,ulong character,uint world,ulong fc)=>
        home!=0 && world==home && company!=0 && company==fc && character!=0 &&
        ReferenceEquals(current,queue) && queue.Character==character && (queue.World==0 || queue.World==home) &&
        queue.DepositInFlight==0 && quick==queue.QuickSynthesisAll && ReferenceEquals(queue.BatchCheckpoint,checkpoint) &&
        signature==WorkshopHelpPlan.Key(queue) && (checkpoint==null ||
            !checkpoint.VerifyFrames && checkpoint.Matches(queue,character,world,fc));
}
