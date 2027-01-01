using System.Runtime.CompilerServices;
using EquinoxCompanion;
using static EquinoxCompanion.VentureMaterialPolicy;
using static EquinoxCompanion.GcPageStep;

internal static class GcMaterialShop1066Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int tests=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("GC shop · "+reason);
            tests++;
        }
        var cfg=new SupplySettings(Enabled:true,Buy:true,Deliver:true,Target:24,Restock:4,
            Recover:4,Resume:8,Reserve:3,KeepSeals:10,Batch:200,Daily:2000)
            {BuyMaterials=true,MaterialHours=48,MaterialDailySeals=1000000};
        var quote=new VentureMaterialQuote(5530,"Coke",200,99,6590);
        var row=new GcMaterialRow(7,5530,200,9,GcRowFlag.Yes,GcRowFlag.No);
        var page=new GcMaterialPage();
        var opened=DateTimeOffset.UnixEpoch;
        GcPageStep Tick(int ms,GcPageStep need,GcMaterialRow? offer=null)=>
            page.Observe(opened.AddMilliseconds(ms),opened,need,offer);
        Check(Tick(600,High)==Wait && Tick(700,High)==High,"initial settle");
        Check(Tick(1000,High)==Wait && Tick(1900,High)==High,"missed High click");
        Check(Tick(2000,Materials)==Wait && Tick(3100,Materials)==Materials,"wait after changing rank");
        Check(Tick(4300,Materials)==Materials,"retry beyond old four seconds");
        Check(Tick(4800,Wait,row)==Wait && Tick(5050,Wait,row)==Wait,"sample stability");
        Check(Tick(5300,Wait)==Wait && page.Candidate==null,"stale row disappeared");
        Check(Tick(5800,Wait,row)==Wait && Tick(6200,Wait,row with{Index=9})==Wait,"row moved");
        Check(Tick(6600,Wait,row with{Index=9})==Ready,"stable verified offer");
        page=new();
        Check(Tick(700,High)==High && Tick(2000,High)==High && Tick(3400,High)==High &&
            Tick(4900,High)==Wait && Tick(12000,High)==Skip,"bounded retries");
        Check(row.Reject(quote,11,999)=="","officer rank");
        foreach(uint id in new uint[]{5530,5532,5119,5501,7596,7597})
        {
            int price=UnitSeals(id);
            var direct=row with{Item=id,Price=(uint)price,Currency=GcRowFlag.Unset};
            var q=quote with{Item=id,Price=price};
            Check(direct.Reject(q,9,999)=="","ordinary material "+id);
        }
        bool Reject(GcMaterialRow offer)=>offer.Reject(quote,11,999).Length>0;
        Check(Reject(row with{Price=201}) && Reject(row with{Item=21072}),"wrong price or Venture");
        Check(Reject(row with{Required=10}) && row.Reject(quote,8,999)!="","rank mismatch");
        Check(Reject(row with{Currency=GcRowFlag.Yes}) && Reject(row with{Currency=GcRowFlag.Unknown}),
            "no currency dialog or malformed flag");
        Check(Reject(row with{Stackable=GcRowFlag.No}) && Reject(row with{Index=50}) &&
            row.Reject(quote with{Amount=100},11,999)!="","nonstack, bounds, callback cap");
        var unset=row with{Stackable=GcRowFlag.Unset};
        Check(unset.Reject(quote,11,999)=="" && unset.Reject(quote,11,1)!="","independent stack evidence");
        Check(Quantity(cfg with{Batch=25},88937,0,200,200,999)==25,"retain lower user cap");
        int seals=88937,paid=0;
        var sizes=new List<int>();
        foreach(var (id,before,units) in new (uint,int,int)[]{(5119,3790,297),(5530,6590,147)})
        {
            for(int bought=0;bought<units;)
            {
                int n=Quantity(cfg,seals,paid,200,units-bought,999);
                Check(n is >0 and <=99,"native stack size");
                var q=quote with{Item=id,Name=id==5119?"Peacock Ore":"Coke",Before=before+bought,Amount=n};
                Check(!MatchReceipt(q,seals,seals-200*n,q.Before) &&
                    !MatchReceipt(q,seals,seals,q.Before+n),"no repeat for delayed half of receipt");
                Check(MatchReceipt(q,seals,seals-200*n,q.Before+n),"both deltas settled");
                sizes.Add(n);seals-=200*n;paid+=200*n;bought+=n;
            }
        }
        Check(sizes.SequenceEqual(new[]{99,99,99,99,48}) && seals==137 && paid==88800,"manual purchase replay");
        Check(Quantity(cfg,seals,0,200,99,999)==0 && Quantity(cfg,210,0,200,99,999)==1,"ten-seal floor");
        Check(ExchangePrompt("Exchange 19,800 seals for 99 lumps of coke?",quote,plural:"lumps of coke") &&
            !ExchangePrompt("Exchange 19,800 seals for 99 Ventures?",quote),"direct purchase prompt");
        Console.WriteLine($"PASS GC material shop · {tests} checks");
    }
}
