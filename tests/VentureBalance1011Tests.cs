using System.Runtime.CompilerServices;
using EquinoxCompanion;
using P=EquinoxCompanion.VentureCreditPolicy;

internal static class VentureBalance1011Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("FC balance · "+label);
            checks++;
        }

        const string fc="101",other="102";
        const long now=20000L*86400+3600;
        DateTimeOffset At(int ms)=>DateTimeOffset.FromUnixTimeSeconds(now).AddMilliseconds(ms);
        var company=new FcBalanceReading(17,101,33,400,1234,FcBalanceSource.Company,179469);
        var shop=company with{Source=FcBalanceSource.Shop,Window=5678,Amount=179369};
        var old=new VentureCreditBudget{Balance=158580,SavedAt=now-100,Price=100,Scope=2,DailyTanks=732,
            Total=14,Garden=4,Runs=6,Manual=true,ItemLevel=700,Percent=80,DailyOverride=true,DailyIncome=38016};
        var book=new VentureCreditBook();
        book.Budgets[fc]=old;
        var sent=new SupplyPiece(42389,1,4,"",null,false,Index:3,Seals:2000);
        book.Record(fc,"main",now-1,sent,1050,null);
        var before=book.Budgets[fc];
        var monitor=new FcBalanceMonitor();
        bool Poll(FcBalanceReading? reading,int ms)=>monitor.Observe(book,reading,At(ms));

        Check(before.Source==FcBalanceSource.Manual && before.Since==1050 &&
            !Poll(company,800) && !Poll(company,1099) && book.Budgets[fc]==before,
            "preserve the manual balance and receipts while the window loads");
        var saved=old with{Balance=179469,SavedAt=now+1,Source=FcBalanceSource.Company};
        Check(Poll(company,1100) && book.Budgets[fc]==saved && book.Totals(fc,"main",now,1)==(1,1050L,0),
            "confirm after 300ms, reset only post-snapshot income and retain settings and history");
        var budget=book.Budgets[fc];
        Check(P.Tanks(budget.Balance,budget.Price)==1794 &&
            P.ReserveDays(budget.Balance,budget.DailyIncome,731.9,budget.Price) is >5.10 and <5.11,
            "179469 credits buy 1794 tanks and cover about 5.1 days at 38016 credits earned per day");
        var week=P.Project(7,budget.DailyIncome,731.9,budget.Price,budget.Balance);
        Check(week.Earned==266112 && week.Tanks==5124 && week.Net==-246288 && week.Balance==-66819,
            "use the observed balance and round purchases once over the full week");

        book.Record(fc,"alt",now+2,sent,225,null);
        var accrued=saved with{Since=225};
        Check(!Poll(company,2100) && !Poll(company,3100) && !Poll(company,4100) &&
            book.Budgets[fc]==accrued,"ongoing polls cannot erase new income or refresh the timestamp");
        Check(!Poll(shop,4500) && book.Budgets[fc]==accrued && Poll(shop,4900) &&
            book.Budgets[fc]==(saved with{Balance=179369,SavedAt=now+4,Source=FcBalanceSource.Shop}) &&
            book.Totals(fc,null,now+4,1)==(2,1275L,0),"a shop purchase replaces the snapshot and retains both receipts");
        var spent=shop with{Amount=179269};
        Check(!Poll(spent,5000) && Poll(spent,5300) && book.Budgets[fc].Balance==179269,
            "confirm a second purchase while the same shop stays open");
        var keep=book.Budgets[fc];
        var separate=company with{Company=102,Amount=uint.MaxValue};
        Check(!Poll(separate,5800) && !book.Budgets.ContainsKey(other) && Poll(separate,6100) &&
            book.Budgets[other].Balance==uint.MaxValue && book.Budgets[fc]==keep &&
            book.Totals(other,null,now+6,1)==(0,0L,0),"accept the full unsigned range and isolate each FC");
        var restored=Newtonsoft.Json.JsonConvert.DeserializeObject<VentureCreditBook>(
            Newtonsoft.Json.JsonConvert.SerializeObject(book))!;
        Check(restored.Budgets[fc]==keep && restored.Budgets[other].Source==FcBalanceSource.Company,
            "save and reload each balance with its origin");

        foreach(var bad in new FcBalanceReading?[]{null,company with{Owner=0},company with{Company=0},
            company with{World=0},company with{Territory=0},company with{Window=0},
            company with{Source=FcBalanceSource.Manual},company with{Amount=-1},company with{Amount=1L+uint.MaxValue}})
        {
            monitor=new();
            Check(!Poll(company,7000) && !Poll(bad,7400) && !Poll(bad,8600) && !Poll(company,8800) &&
                book.Budgets.Count==2 && book.Budgets[fc]==keep,
                $"missing or invalid observations interrupt confirmation and preserve the budget · {bad}");
        }

        foreach(var change in new[]{company with{Owner=18},company with{Company=102},company with{World=34},
            company with{Territory=401},company with{Window=7890},company with{Source=FcBalanceSource.Shop},
            company with{Amount=179470}})
        {
            monitor=new();
            var fresh=new VentureCreditBook();
            Check(!monitor.Observe(fresh,company,At(0)) && !monitor.Observe(fresh,change,At(400)) &&
                fresh.Budgets.Count==0 && monitor.Observe(fresh,change,At(700)) && fresh.Budgets.Count==1 &&
                fresh.Budgets[change.Company.ToString()].Balance==change.Amount,
                $"a changed identity or amount needs a new confirmation · {change}");
        }

        monitor=new();
        var copy=book.Copy();
        Check(!Poll(company,9000) && !monitor.Observe(copy,company,At(9400)) &&
            copy.Budgets[fc]==keep && monitor.Observe(copy,company,At(9700)) && book.Budgets[fc]==keep,
            "changing the active credit book discards the previous pending observation");
        monitor=new();
        Check(!Poll(company,10000) && !Poll(company,12100) && book.Budgets[fc]==keep && Poll(company,12400),
            "a gap longer than two seconds requires another fresh sample");
        var zero=company with{Amount=0};
        Check(!Poll(zero,13000) && !Poll(zero,13999) && book.Budgets[fc].Balance==179469 &&
            Poll(zero,14000) && book.Budgets[fc].Balance==0 && book.Budgets[fc].SavedAt==now+14,
            "distinguish a loading zero from an empty balance after a full second");
        Console.WriteLine($"PASS Companion 1011 · {checks} FC balance checks");
    }
}
