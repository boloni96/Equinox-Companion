namespace EquinoxCompanion;

// Only the navigation steps may be repeated. An order needs two separate
// reads of the same verified row and the same row at confirmation.
internal enum GcPageStep { Wait, High, Materials, Ready, Skip }
internal enum GcRowFlag { Unknown, Unset, No, Yes }
internal readonly record struct GcMaterialRow(int Index,uint Item,uint Price,uint Required,
    GcRowFlag Stackable,GcRowFlag Currency)
{
    internal string Reject(VentureMaterialQuote quote,int rank,int stackLimit)
    {
        if(Index is <0 or >=50 || Item!=quote.Item || Item==0 || quote.Price<=0 ||
            VentureMaterialPolicy.UnitSeals(Item)!=quote.Price)return "Unknown material or offer";
        if(Price!=quote.Price)return $"Row {Index+1} · price {Price}, expected {quote.Price}";
        // High / Materials returned 8 on the live Coke, Peacock Ore and
        // Scheelite rows. The shop field and the player's rank are separate.
        // Accept only recognized row values and keep the officer minimum.
        if(Required is not (8 or 9))return $"Row {Index+1} · unexpected shop rank field {Required}";
        if(rank<9)return $"Row {Index+1} · requires Second Lieutenant (9), current {rank}";
        if(quote.Amount is <1 or >99 || stackLimit<=1 || stackLimit<quote.Amount)
            return $"Row {Index+1} · invalid quantity {quote.Amount} or stack limit {stackLimit}";
        // Some pages omit a false currency flag. Never infer stackability
        // from an empty field alone, or treat a dialog purchase as a stack.
        if(Stackable is not (GcRowFlag.Yes or GcRowFlag.Unset) ||
            Currency is not (GcRowFlag.No or GcRowFlag.Unset))
            return $"Row {Index+1} · stackable {Stackable}, currency dialog {Currency}";
        return "";
    }
}

internal sealed class GcMaterialPage
{
    private DateTimeOffset nextTab,since;
    private int high,materials;
    internal GcMaterialRow? Candidate {get;private set;}
    internal string Attempts=>$"High ×{high} · Materials ×{materials}";

    internal GcPageStep Observe(DateTimeOffset now,DateTimeOffset opened,GcPageStep need,GcMaterialRow? verified)
    {
        var elapsed=now-opened;
        if(elapsed>=TimeSpan.FromSeconds(12))return GcPageStep.Skip;
        if(elapsed<TimeSpan.FromMilliseconds(700))return GcPageStep.Wait;
        if(verified is {} row)
        {
            if(Candidate!=row){Candidate=row;since=now;}
            return now-since>=TimeSpan.FromMilliseconds(350)?GcPageStep.Ready:GcPageStep.Wait;
        }
        Candidate=null;
        if(now<nextTab)return GcPageStep.Wait;
        if(need==GcPageStep.High && high<3)high++;
        else if(need==GcPageStep.Materials && materials<3)materials++;
        else return GcPageStep.Wait;
        nextTab=now.AddMilliseconds(1200);
        return need;
    }
}
