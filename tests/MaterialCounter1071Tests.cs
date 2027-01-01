using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class MaterialCounter1071Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Material counter · "+reason);
            checks++;
        }
        var at=DateTimeOffset.UnixEpoch;
        foreach(var (rank,amount) in new[]{(11,99),(9,8),(9,26)})
        foreach(var (name,number,id) in new[]{("Coke",32,5530u),("Peacock Ore",23,5119u),("Scheelite",15,7597u)})
        {
            int cost=VentureMaterialPolicy.UnitSeals(id);
            var quote=new VentureMaterialQuote(id,name,cost,name=="Coke"?amount:1,17);
            var live=new GcMaterialRow(number-1,id,(uint)cost,8,GcRowFlag.Yes,GcRowFlag.No);
            Check(live.Reject(quote,rank,999)=="","reported shop row and officer");
            Check((live with{Required=9}).Reject(quote,rank,999)=="","supported officer metadata");
            Check(live.Reject(quote,8,999)!="","player below Second Lieutenant");
            foreach(uint bad in new uint[]{0,7,10,uint.MaxValue})
                Check((live with{Required=bad}).Reject(quote,rank,999)!="","unrecognized shop rank");
            Check((live with{Price=live.Price+1}).Reject(quote,rank,999)!="" &&
                (live with{Currency=GcRowFlag.Yes}).Reject(quote,rank,999)!="" &&
                (live with{Stackable=GcRowFlag.No}).Reject(quote,rank,999)!="","price and flags");
            var page=new GcMaterialPage();
            GcPageStep Read(int ms,GcMaterialRow r)=>page.Observe(at.AddMilliseconds(ms),at,GcPageStep.Wait,
                r.Reject(quote,rank,999)==""?r:null);
            Check(Read(800,live)==GcPageStep.Wait && Read(1200,live)==GcPageStep.Ready &&
                page.Candidate==live,"two stable reads of reported row");
            Check(Read(1250,live with{Required=9})==GcPageStep.Wait &&
                Read(1600,live)==GcPageStep.Wait && Read(2000,live)==GcPageStep.Ready,"row changed before purchase");
        }
        Console.WriteLine($"PASS GC counter 1071 · {checks} checks");
    }
}
