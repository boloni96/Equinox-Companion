using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Decision=EquinoxCompanion.ItemOfferQuantityDecision;

internal static class ItemQuantity974Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Item quantity · "+why);
            checks++;
        }
        static Decision Read(int amount,double ms,bool open=false,bool sent=false,
            int requested=40,int stack=40,int before=0,bool selected=true) =>
            ItemOfferQuantityPolicy.Decide(before,before+amount,requested,stack,selected,open,sent,ms);

        // The observed stack of 40 appeared as one before the game created
        // its quantity editor 1,769 ms after the Trade action.
        Check(Read(0,150)==Decision.Wait,"empty initial offer");
        foreach(int ms in new[]{800,1499,1500,1650,1769,5000,7900})
            Check(Read(1,ms)==Decision.Wait,"temporary one is not final at "+ms+" ms");
        Check(ItemOfferQuantityPolicy.OfferTimeout==TimeSpan.FromSeconds(8),"retain the per-item deadline");
        Check(Read(1,1770,open:true)==Decision.EnterQuantity,"submit 40 when the editor appears");
        Check(Read(1,150,open:true,sent:true)==Decision.Wait,"no duplicate submission");
        Check(Read(1,450,sent:true)==Decision.Wait,"waiting for the updated quantity");
        Check(Read(40,900,open:true,sent:true)==Decision.Wait,"editor must close");
        Check(Read(40,900,sent:true)==Decision.Complete,"accept exactly 40");
        Check(Read(1,1600,sent:true)==Decision.Reject,"a wrong settled result still fails");
        Check(Read(2,1600)==Decision.Reject,"do not excuse other changed quantities");
        Check(Read(1,1600,selected:false)==Decision.Reject,"never adopt an unrelated offer");
        Check(Read(1,1900,before:10)==Decision.Wait && Read(40,900,sent:true,before:10)==Decision.Complete,
            "another stack of the same item only contributes its own change");
        Check(Read(1,1900,requested:1)==Decision.Wait && Read(1,2000,open:true,requested:1)==Decision.EnterQuantity &&
            Read(1,900,sent:true,requested:1)==Decision.Complete,"one requested from a larger stack waits for the editor");
        Check(Read(1,900,requested:1,stack:1)==Decision.Complete,"single-item slot without an editor");
        Check(Read(1,1800,requested:41)==Decision.Reject && Read(41,2000)==Decision.Reject,"invalid stack bounds");
        Console.WriteLine($"PASS 974 Item quantity · {checks} checks · delayed editor and exact receipts");
    }
}
