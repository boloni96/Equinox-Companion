namespace EquinoxCompanion;
public enum OrganizerTransferState { Waiting, Confirmed, Unchanged, Changed }
public static class OrganizerTransferRecovery
{
    // A native move can update one container before the other. Only the original
    // and exact expected states may settle. Never send another move to verify.
    internal static OrganizerTransferState CheckLive(ChestMove move,ChestStack source,ChestStack destination,TimeSpan elapsed)
    {
        static bool At(ChestStack a,ChestStack b)=>a.Container==b.Container && a.Slot==b.Slot;
        static bool Same(ChestStack a,ChestStack b)=>a.Item==b.Item && a.Quantity==b.Quantity && (a.Item==0 || a.Hq==b.Hq);
        var from=move.Source;
        var to=move.Destination;
        if(!At(from,source) || !At(to,destination) || from.Item==0 || move.Quantity<=0 || move.Quantity>from.Quantity)
            return OrganizerTransferState.Changed;
        bool sourceBefore=Same(from,source),targetBefore=Same(to,destination);
        bool sourceAfter=source.Quantity==from.Quantity-move.Quantity &&
            (source.Item==from.Item && source.Hq==from.Hq || source.Item==0 && source.Quantity==0);
        bool targetAfter=destination.Item==from.Item && destination.Hq==from.Hq &&
            destination.Quantity==to.Quantity+move.Quantity;
        if(sourceAfter && targetAfter)return OrganizerTransferState.Confirmed;
        if(!sourceBefore && !sourceAfter || !targetBefore && !targetAfter)return OrganizerTransferState.Changed;
        // One extra four-second read-only window after the ordinary eight seconds.
        if(elapsed<TimeSpan.FromSeconds(12))return OrganizerTransferState.Waiting;
        return sourceBefore && targetBefore?OrganizerTransferState.Unchanged:OrganizerTransferState.Changed;
    }

    public static OrganizerTransferState Check(ChestMove move,ChestStack source,ChestStack destination,TimeSpan elapsed)
    {
        if(ChestTransferPlanner.Confirmed(move,source,destination))return OrganizerTransferState.Confirmed;
        if(elapsed<TimeSpan.FromSeconds(8))return OrganizerTransferState.Waiting;
        bool Same(ChestStack a,ChestStack b)=>a.Item==b.Item&&a.Quantity==b.Quantity&&(a.Item==0||a.Hq==b.Hq);
        return Same(move.Source,source)&&Same(move.Destination,destination)?OrganizerTransferState.Unchanged:OrganizerTransferState.Changed;
    }
    // Remove dependent deliveries too: an unconfirmed withdrawal is never cargo.
    // Remaining visits are rebound to live slots before sending another move.
    public static RoutedMove[] DeferItem(RoutedMove[] moves,int index)=>moves.Take(index).Concat(moves.Skip(index).Where(x=>x.Move.Source.Item!=moves[index].Move.Source.Item||x.Move.Source.Hq!=moves[index].Move.Source.Hq)).ToArray();
}
