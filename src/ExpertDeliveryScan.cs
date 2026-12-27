namespace EquinoxCompanion;

// The game reuses the visible rows. A requested scroll is not proof that a
// new row has rendered. Only advance coverage after actually reading a page.
internal sealed class ExpertDeliveryScan
{
    internal enum Step { Wait, Scroll, Read }
    internal readonly record struct Page(Step Action, int First=0, int End=0);
    internal readonly record struct Gear(uint Item,int Bag,int Slot,bool Hq,bool Plain);
    internal readonly record struct Offer(uint Item,int Location,int Bag,int Slot,int Seals,bool GearSet,bool HqHint)
    {
        internal string? Block(SupplyPiece piece,Gear? live)
        {
            if(Item!=piece.Id || Location!=(piece.Bag>3?2:1) || Bag!=piece.Bag || Slot!=piece.Slot)
                return "Officer inventory location or slot differs";
            if(GearSet)return "In a gear set";
            if(Seals is <=0 or >10000)return "Unverified seal reward";
            // The officer flag can be set for normal-quality crafted gear.
            // Quality belongs to the exact inventory copy, on both reads.
            return SlotBlock(piece,live);
        }
    }

    internal static string? SlotBlock(SupplyPiece piece,Gear? live)
    {
        if(live is not {} gear || gear.Item==0 || gear.Item!=piece.Id || gear.Bag!=piece.Bag || gear.Slot!=piece.Slot)
            return "Inventory slot or item changed";
        if(gear.Hq)return "HQ gear";
        if(!gear.Plain || !piece.CanDeliver)return "Protected or modified gear";
        return null;
    }

    private int count=-1, first=-1, end=-1, covered;
    private bool secondPass;
    private DateTimeOffset settled, retryScroll;
    internal int Count=>count;
    internal readonly Dictionary<uint,string> Reasons=[];

    internal void Reset()
    {
        first=count=end=-1;
        covered=0;
        secondPass=false;
        settled=retryScroll=default;
        Reasons.Clear();
    }

    internal Page Inspect(int rows,int rendered,int top,int visible,int maxScroll,DateTimeOffset now)
    {
        if(rows is <0 or >500 || rendered!=rows || rows>0 && (top<0 || top>=rows || visible<1)){
            first=-1;
            return new(Step.Wait);
        }
        if(count!=rows){
            Reset();
            count=rows;
        }
        if(rows==0)top=0;
        int stop=rows==0?0:Math.Min(rows,top+visible);
        // The bottom edge may contain one additional partially visible row.
        if(top==maxScroll && rows==stop+1)stop=rows;
        if(top!=first || stop!=end){
            first=top;end=stop;
            settled=now.AddMilliseconds(100);
            return new(Step.Wait);
        }
        if(now<settled)return new(Step.Wait);
        if(rows>0 && (first>covered || end<=covered)){
            if(now<retryScroll)return new(Step.Wait);
            retryScroll=now.AddMilliseconds(350);
            return new(Step.Scroll,covered);
        }
        return new(Step.Read,first,end);
    }

    // An unconfirmed item gets one more pass, including a genuinely empty list.
    // The caller never repeats a hand-in to resolve an uncertain outcome.
    internal bool Exhausted(DateTimeOffset now)
    {
        covered=end;
        retryScroll=default;
        if(covered<count)return false;
        if(secondPass)return true;
        secondPass=true;
        covered=0;
        settled=now.AddMilliseconds(350);
        Reasons.Clear();
        return false;
    }

    internal static string Summary(int requested,int delivered)
    {
        int kept=Math.Max(0,requested-delivered);
        return $"Expert Delivery · {delivered} delivered · {kept} kept"+(kept>0?" · see Activity":"");
    }
}
