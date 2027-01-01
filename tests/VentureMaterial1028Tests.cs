using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;
using static EquinoxCompanion.VentureMaterialPolicy;

internal static class VentureMaterial1028Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool result,string reason)
        {
            if(!result)throw new InvalidOperationException("GC materials · "+reason);
            checks++;
        }

        var old=JsonSerializer.Deserialize<SupplySettings>(
            """{"Enabled":true,"Buy":true,"KeepSeals":10,"Batch":200}""")!;
        var cfg=old with{BuyMaterials=true,MaterialHours=168,MaterialDailySeals=90000};
        var stocked=new SupplyForecast(2,336,1,0);
        Check(!old.BuyMaterials && !Covered(old,stocked,false),"settings migration cannot grant purchases");
        var defaults=old with{BuyMaterials=true};
        var main=new SupplyForecast(20,1439,10,0);
        Check(defaults.MaterialHours==120 && defaults.WorkshopMaterials && Target(defaults,main)==2400 &&
            !Covered(defaults,main,false) && Covered(defaults,main with{Tokens=2400},false),"five days at 20 per hour");
        Check(LimitVentures(defaults,main with{Tokens=2373},200)==27 &&
            LimitVentures(defaults,main with{Tokens=2400},200)==0 &&
            LimitVentures(old,main with{Tokens=2373},200)==200,"switch at threshold between receipts");
        var recovering=new SupplyForecast(2,2,1,0);
        var twoDays=defaults with{MaterialHours=48};
        Check(LimitVentures(twoDays,recovering,200)==94 &&
            LimitVentures(twoDays,recovering with{Tokens=96},200)==0 &&
            !Covered(twoDays,recovering with{Tokens=96},true),"cap the recovery exchange before the recovery flag clears");
        Check(Target(defaults with{MaterialHours=720},main)==14400 &&
            Target(defaults,main with{Rate=2})==240,"each character uses its own orders and day setting");
        var needs=new Dictionary<uint,int>{{7597,3},{21072,7},{1,1}};
        var stock=new VentureMaterialTargets(Coke:9,Scheelite:10).Desired();
        Check(Offers(needs,stock).Single()==(7597u,1500,3),"active list excludes both personal offers");
        Check(Offers(new Dictionary<uint,int>(),stock).SequenceEqual(new[]{(5530u,200,9),(7597u,1500,10)}),
            "all chosen targets when there is no workshop demand");
        Check(RoomMinimum(400,90000,90000,1000)==8 && RoomMinimum(7,90000,90000,1000)==0 &&
            RoomMinimum(400,88500,90000,1000)==0 && RoomMinimum(400,88600,90000,1000)==1,
            "only cover the remaining seal gap on a blocked offer");
        Check(Covered(cfg,stocked,false) && !Covered(cfg,stocked with{Tokens=335},false),"one week of Ventures");
        Check(!Covered(cfg with{MaterialHours=12},stocked with{Tokens=47},false),"hourly Venture target still applies");
        Check(Covered(cfg with{Buy=false},stocked,false),"material and Venture permissions are independent");
        Check(!Covered(cfg,stocked,true) && !Covered(cfg,stocked with{Unknown=1},false) &&
            !Covered(cfg,stocked with{Rate=0},false) && !Covered(cfg,stocked with{Tokens=-1},false),
            "never divert recovery or spend with an unknown forecast");
        var gap=new SupplyForecast(3*2/18d,2,3,0){DispatchCost=2};
        var reserve=cfg with{Reserve=3,Restock=4,Daily=2000};
        Check(gap.DispatchGap(reserve)==1 && !Covered(reserve,gap,false) &&
            gap.PurchaseTotal(reserve,41772,0)==208 && gap.RestockBatch(reserve,41772,0)==200,
            "keep maximum Venture recovery and per-exchange limit");
        Check(!Covered(cfg,stocked with{DispatchCost=335},false) &&
            Covered(cfg,stocked with{DispatchCost=334},false),"protect dispatch cost plus emergency reserve");
        foreach(var blocked in new[]{old,cfg with{Enabled=false},cfg with{Batch=0},
            cfg with{MaterialHours=0},cfg with{MaterialDailySeals=0}})
            Check(!Covered(blocked,stocked,false) && Quantity(blocked,90000,0,200,100,100)==0,
                "permissions and valid limits on every quote");

        Check(Quantity(cfg,410,0,200,100,100)==2 && Quantity(cfg,409,0,200,100,100)==1 &&
            Quantity(cfg,209,0,200,100,100)==0,"respect reserve down to the last seal");
        Check(Quantity(cfg,90000,0,200,500,500)==200,"per-exchange cap");
        Check(Quantity(cfg,90000,89550,200,500,500)==2 && Quantity(cfg,90000,90000,200,500,500)==0,
            "daily material budget in seals");
        Check(Quantity(cfg,90000,0,200,3,9)==3 && Quantity(cfg,90000,0,200,9,3)==3,
            "limit by remaining shortage and bag capacity");
        Check(Quantity(cfg,-1,0,200,100,100)==0 && Quantity(cfg,90000,-1,200,100,100)==0 &&
            Quantity(cfg,90000,0,0,100,100)==0 && Quantity(cfg,90000,0,200,0,100)==0 &&
            Quantity(cfg,90000,0,200,100,-1)==0,"unknown budget, invalid price or no need");

        var q=new VentureMaterialQuote(12345,"Coke",200,200,9);
        Check(ExchangePrompt("Exchange 40,000 seals for 200 coke?",q) &&
            ExchangePrompt("Exchange\u00a040000 \ue000seals for\n200 Coke?",q),"full English confirmation");
        Check(ExchangePrompt("Exchange 40,000 seals for 200 lumps of coke?",q,plural:"lumps of coke"),
            "exact sheet plural");
        var one=q with{Amount=1};
        Check(ExchangePrompt("Exchange 200 seals for a lump of coke?",one,"lump of coke") &&
            ExchangePrompt("Exchange 200 seals for 1 Coke?",one),"single item confirmation");
        foreach(var wrong in new[]{"Exchange 4,000 seals for 200 Coke?","Exchange 40,000 seals for 20 Coke?",
            "Exchange 40,000 seals for 200 Ventures?","Exchange 40,000 seals for 200 Coke Dust?",
            "Exchange 40,000 seals for 200 Coke? Yes","Exchange 40,00,0 seals for 200 Coke?"})
            Check(!ExchangePrompt(wrong,q),"reject altered confirmation");
        Check(MatchReceipt(q,41772,1772,209),"exact NQ count and seals");
        Check(!MatchReceipt(q,41772,1772,208) && !MatchReceipt(q,41772,1772,210) &&
            !MatchReceipt(q,41772,1773,209) && !MatchReceipt(q,41772,41772,209),"both deltas required");
        Check(!MatchReceipt(q,39999,-1,209) && !MatchReceipt(q with{Before=-1},41772,1772,199) &&
            !MatchReceipt(q with{Amount=0},41772,41772,9) && !MatchReceipt(q with{Item=21072},41772,1772,209) &&
            !ExchangePrompt("Exchange 40,000 seals for 200 Coke?",q with{Price=int.MaxValue}),
            "invalid quotes and unreadable balances");
        Console.WriteLine($"GC materials 1028 · {checks} checks passed");
    }
}
