using System.Runtime.CompilerServices;
using EquinoxCompanion;
using P=EquinoxCompanion.VentureCreditPolicy;

internal static class VentureCredits1001Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("FC credit forecast · "+label);
            checks++;
        }

        Check(P.Credits(0)==0 && P.Credits(1)==3 && P.Credits(2)==3 && P.Credits(3)==6,
            "round item level up in pairs");
        Check(P.Credits(699)==1050 && P.Credits(700,true)==2100,
            "double the base estimate for high quality gear");
        Check(P.Tanks(158580,100)==1585 && P.Tanks(99,100)==0 && P.Tanks(100,100)==1,
            "use only whole tanks affordable from the available balance");
        Check(P.Tanks(-500,100)==0 && P.Tanks(150,0)==0 && P.Tanks(150,-2)==0,
            "reject nonpositive balances and prices");
        Check(P.Demand(10.25,7)==72 && P.Demand(10.25,30)==308,
            "round fractional tank demand once per forecast window");
        Check(P.RequiredQuick(100,100,1000)==10 && P.RequiredQuick(100.1,100,1000)==11,
            "compare ten retainers against break-even and a small deficit");
        Check(P.RequiredQuick(100,100,0)==null,"no break-even forecast without earnings");

        const string fc="101",other="102",cid="main",alt="alt",retainer="Bell";
        const long midnight=20000L*86400,now=midnight+3600,drop=midnight+60;
        const uint gear=42389;
        var supplies=new VentureSupplies();
        var book=supplies.Credits;
        var stamp=new SupplyStamp(gear,1,4,drop,true,retainer);
        var sent=new SupplyPiece(gear,1,4,"",stamp,false,Index:3,Seals:2000);
        var manual=sent with{Receipt=null};
        book.Record(fc,cid,midnight-1,manual,300,null);
        book.Budgets[fc]=new(){Balance=158580,SavedAt=midnight};
        supplies.TrackQuick(cid,drop+1,retainer,drop,gear,fc);
        var rows=supplies.QuickReturns[cid];
        Check(supplies.ObserveQuickOffer(cid,sent) && rows.Single().Offer==2000 &&
            rows.Single().Credits is not >0 && book.Totals(fc,null,now,1).Credits==0 &&
            book.Budgets[fc].Since==0,"officer offers do not earn FC credits");
        var before=supplies.Copy();
        book.Record(fc,cid,now-1,sent,1050,rows);
        Check(rows.Single().Credits==1050 && rows[0].Offer==2000 && book.Budgets[fc].Since==1050 &&
            book.Budgets[fc].Balance==158580,"link a delayed delivery to its original Quick return within one second");
        Check(before.QuickReturns[cid].Single().Credits is not >0 && before.Credits.Budgets[fc].Since==0 &&
            before.Credits.Totals(fc,cid,now,1).Credits==0,"saving a snapshot isolates the ledger, budget and return history");
        Check(book.Totals(fc,cid,now,1)==(1,1050L,0) && book.Totals(fc,cid,now,7)==(2,1350L,0),
            "UTC day starts at midnight and longer windows include prior days");
        book.Record(fc,alt,now,manual,225,null);
        book.Record(other,cid,now,manual,90,null);
        Check(book.Totals(fc,null,now,1)==(2,1275L,0) && book.Totals(fc,alt,now,1)==(1,225L,0) &&
            book.Totals(other,null,now,1)==(1,90L,0) && book.Budgets[fc].Since==1275,
            "include confirmed manual deliveries and pool only characters in this FC");
        book.Record(fc,alt,now,manual,0,null);
        var unknown=book.Totals(fc,alt,now,1);
        Check(unknown.Unknown==1 && unknown.Credits==225 && book.Budgets[fc].Since==1275,
            "unknown item level is counted but cannot increase the budget");
        foreach(var missing in new[]{"","0"})
        {
            book.Record(missing,cid,now,manual,90,null);
            Check(book.Totals(missing,null,now,1)==(0,0L,0),"ignore a missing FC identity");
        }

        bool Linked(SupplyPiece piece,string? company=fc,long collected=drop,string holder=retainer,uint item=gear)
        {
            var sample=new VentureSupplies();
            sample.TrackQuick(cid,collected,holder,collected,item,company);
            var returns=sample.QuickReturns[cid];
            sample.Credits.Record(fc,cid,now,piece,1050,returns);
            return returns.Single().Credits is >0;
        }
        Check(Linked(sent,collected:drop-1) && !Linked(sent,collected:drop-2) && !Linked(sent,collected:drop+2),
            "match the receipt timestamp instead of the delivery timestamp");
        Check(!Linked(sent,other) && !Linked(sent,null) && !Linked(sent,item:gear+1) && !Linked(sent,holder:"Other"),
            "require the original FC, item and retainer before attributing Quick income");
        Check(!Linked(manual) && !Linked(sent with{Receipt=stamp with{Quick=false}}) &&
            !Linked(sent with{Receipt=stamp with{Retired=true}}) && !Linked(sent with{Slot=5}),
            "exclude manual, non-Quick and invalidated receipts from Quick earnings");
        var recorded=P.Sample(rows,fc,now,_=>9999);
        Check(!recorded.Offers && recorded.Early && recorded.PerReturn==1050 && recorded.Runs==1,
            "a confirmed delayed delivery replaces hypothetical offers");
        QuickReturn[] mixed=[
            new(drop,"One",1,gear,2000){Company=fc,Credits=1050},
            new(drop,"Two",2,gear,2000){Company=fc},
            new(drop+1,"Two",3,0){Company=fc},
            new(drop+1,"One",4,null){Company=fc},
            new(drop,"Another",5,gear){Company=other,Credits=1050},
            new(now-8*86400,"Old",6,gear){Company=fc,Credits=1050}];
        var rate=P.Sample(mixed,fc,now,_=>9000);
        Check(rate.Returns==4 && rate.Retainers==2 && rate.Runs==2 && rate.Delivered==1 &&
            rate.PerReturn==262.5 && !rate.Offers,"all relevant Quick returns contribute to actual yield, even zeroes");
        var early=P.Sample([new(drop,"Old",1,gear,1900),new(drop,"Old",2,0)],fc,now,_=>909);
        Check(early.Offers && early.Credits==909 && early.PerReturn==454.5 && early.Early,
            "old offers can only supply a conditional estimate");
        Check(P.Sample([],fc,now,_=>100).PerReturn==0,"no imaginary earnings before any returns");
        var week=P.Project(7,rate.Runs*rate.PerReturn*10,50.1,100,158580);
        Check(week.Earned==36750 && week.Tanks==351 && week.Net==1650 && week.Balance==160230,
            "project income from ten retainers and subtract whole fuel purchases once");
        Check(P.Project(1,0,40,100,50).Balance==-3950 && P.Project(30,300,4,100,-1).Balance==null,
            "show a deficit with an observed balance and omit an unknown one");
        var restored=Newtonsoft.Json.JsonConvert.DeserializeObject<VentureSupplies>(
            Newtonsoft.Json.JsonConvert.SerializeObject(supplies))!;
        Check(restored.Credits.Budgets[fc].Since==1275 && restored.QuickReturns[cid].Single().Credits==1050 &&
            restored.Credits.Totals(fc,cid,now,1).Credits==1050,"save and reload observations and FC balance");
        Console.WriteLine($"PASS Companion 1001 · {checks} FC credit forecast checks");
    }
}
