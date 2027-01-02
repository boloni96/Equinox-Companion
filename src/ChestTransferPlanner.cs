namespace EquinoxCompanion;
public sealed record ChestStack(uint Container,int Slot,uint Item,int Quantity,bool Hq,int Limit,bool CanDeposit=true);
public sealed record ChestMove(ChestStack Source,ChestStack Destination,int Quantity);
public static class ChestTransferPlanner
{
    private static bool Same(ChestStack a,ChestStack b)=>a.Item==b.Item&&a.Hq==b.Hq;
    private static ChestStack? Destination(ChestStack source,IReadOnlyList<ChestStack> targets)=>targets.FirstOrDefault(x=>CrystalStorage.CanReceive(source,x)&&Same(source,x)&&x.Quantity<x.Limit&&(x.Container!=source.Container||x.Slot!=source.Slot))??targets.FirstOrDefault(x=>CrystalStorage.CanReceive(source,x)&&x.Item==0);
    private static ChestMove? Move(ChestStack source,ChestStack? target,int wanted)
    {
        if(target==null)return null;
        var room=(target.Item==0?source.Limit:target.Limit)-target.Quantity;
        var quantity=Math.Min(source.Quantity,Math.Min(wanted,room));
        return quantity>0?new(source,target,quantity):null;
    }
    public static ChestMove? Withdraw(IReadOnlyList<ChestStack> chest,IReadOnlyList<ChestStack> bags,IReadOnlyDictionary<uint,int> goals,RetrievalQuality quality)
    {
        foreach(var s in chest.Where(x=>x.Item>0&&RetainerRetrieval.AllowsQuality(x.Hq,quality))){
            var missing=goals.GetValueOrDefault(s.Item)-bags.Where(x=>x.Item==s.Item&&RetainerRetrieval.AllowsQuality(x.Hq,quality)).Sum(x=>x.Quantity);
            if(missing>0&&Move(s,Destination(s,bags),missing) is {} move)return move;
        }
        return null;
    }
    public static ChestMove? Duplicates(IReadOnlyList<ChestStack> chest,IReadOnlyList<ChestStack> bags,int keep,bool includeCrystals=true,IReadOnlySet<uint>? exclusions=null)
    {
        foreach(var s in bags.Where(x=>x.Item>0&&exclusions?.Contains(x.Item)!=true&&(includeCrystals||!CrystalStorage.IsItem(x.Item))&&x.CanDeposit&&chest.Any(c=>Same(c,x)&&c.Quantity>0))){
            var spare=bags.Where(x=>Same(x,s)).Sum(x=>x.Quantity)-Math.Max(0,keep);
            if(spare>0&&Move(s,Destination(s,chest),spare) is {} move)return move;
        }
        return null;
    }
    public static ChestMove? Transfer(IReadOnlyList<ChestStack> source,IReadOnlyList<ChestStack> destination,IReadOnlySet<uint> items,RetrievalQuality quality)
    {
        foreach(var s in source.Where(x=>x.Item>0&&items.Contains(x.Item)&&RetainerRetrieval.AllowsQuality(x.Hq,quality)))
            if(Move(s,Destination(s,destination),s.Quantity) is {} move)return move;
        return null;
    }
    public static ChestMove? Send(IReadOnlyList<ChestStack> bags,IReadOnlyList<ChestStack> chest,IReadOnlyDictionary<uint,int> amounts,RetrievalQuality quality)
    {
        foreach(var s in bags.Where(x=>x.CanDeposit&&x.Item>0&&RetainerRetrieval.AllowsQuality(x.Hq,quality)))
            if(Move(s,Destination(s,chest),amounts.GetValueOrDefault(s.Item)) is {} move)return move;
        return null;
    }
    public static ChestMove? Merge(IReadOnlyList<ChestStack> chest)
    {
        // Only move later stacks into earlier stacks: every move reduces fragmentation.
        for(var i=0;i<chest.Count;i++){
            var target=chest[i];if(target.Item==0||target.Quantity>=target.Limit)continue;
            for(var j=i+1;j<chest.Count;j++)if(Same(target,chest[j])&&Move(chest[j],target,chest[j].Quantity) is {} move)return move;
        }
        return null;
    }
    public static bool Confirmed(ChestMove move,ChestStack source,ChestStack destination)=>
        (source.Item==move.Source.Item&&source.Hq==move.Source.Hq&&source.Quantity==move.Source.Quantity-move.Quantity||source.Item==0&&move.Source.Quantity==move.Quantity)&&
        destination.Item==move.Source.Item&&destination.Hq==move.Source.Hq&&destination.Quantity==move.Destination.Quantity+move.Quantity;
}

// The native command is sent once. Extend only the observation window, scoped
// to the same move and storage owner/page. A stalled frame cannot restart it.
internal sealed class ChestReceiptWatch
{
    private ChestMove? issued;
    private ulong holder;
    private DateTimeOffset firstDeadline;
    private bool lateMatch;
    internal int Rechecks { get; private set; }
    internal DateTimeOffset Deadline=>firstDeadline.AddSeconds(4*Rechecks);

    internal void Arm(ChestMove move,ulong ownerOrPage,DateTimeOffset until)
    {
        if(ownerOrPage==0 || move.Source.Item==0 || move.Quantity<=0 || move.Quantity>move.Source.Quantity ||
            move.Source.Container==move.Destination.Container && move.Source.Slot==move.Destination.Slot ||
            move.Destination.Item!=0 && (move.Source.Item!=move.Destination.Item || move.Source.Hq!=move.Destination.Hq))
            throw new InvalidOperationException("Invalid storage transfer.");
        issued=move;
        holder=ownerOrPage;
        firstDeadline=until;
        Rechecks=0;
        lateMatch=false;
    }

    // One normal confirmation suffices. After the original timeout, require
    // two fresh matching reads, never evidence spliced across different ticks.
    internal bool Recheck(ChestMove move,DateTimeOffset now)
    {
        if(!ReferenceEquals(move,issued))
            throw new InvalidOperationException("The pending storage transfer changed.");
        if(now<=Deadline)return false;
        if(now>firstDeadline.AddSeconds(8))
            throw new InvalidOperationException("Transfer still unconfirmed after rechecking both slots. Check storage before resuming. No move was repeated.");
        Rechecks=now>firstDeadline.AddSeconds(4)?2:1;
        lateMatch=false;
        return true;
    }

    internal bool Confirmed(ChestMove move,ulong ownerOrPage,ChestStack source,ChestStack destination)
    {
        static bool At(ChestStack current,ChestStack expected)=>
            current.Container==expected.Container && current.Slot==expected.Slot;
        static bool Same(ChestStack current,ChestStack expected)=>
            current.Item==expected.Item && current.Quantity==expected.Quantity &&
            (current.Item==0 || current.Hq==expected.Hq);
        bool After(ChestStack current,int quantity)=>
            current.Quantity==quantity && (quantity==0 && current.Item==0 ||
                current.Item==move.Source.Item && current.Hq==move.Source.Hq);

        if(!ReferenceEquals(move,issued) || holder!=ownerOrPage ||
            !At(source,move.Source) || !At(destination,move.Destination))
            throw new InvalidOperationException("The storage owner or transfer slots changed.");
        bool sent=After(source,move.Source.Quantity-move.Quantity);
        bool received=After(destination,move.Destination.Quantity+move.Quantity);
        if(!sent && !Same(source,move.Source) || !received && !Same(destination,move.Destination))
            throw new InvalidOperationException("Storage contents conflict with the pending transfer. Check both slots.");
        if(!sent || !received || !ChestTransferPlanner.Confirmed(move,source,destination))
        {
            lateMatch=false;
            return false;
        }
        if(Rechecks==0 || lateMatch)return true;
        lateMatch=true;
        return false;
    }
}
