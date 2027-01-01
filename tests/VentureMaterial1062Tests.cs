using System.Runtime.CompilerServices;
using EquinoxCompanion;
using static EquinoxCompanion.VentureMaterialPolicy;

internal static class VentureMaterial1062Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Material priority · "+why);
            checks++;
        }
        var cfg=new SupplySettings(Enabled:true,Buy:true,Deliver:true,Target:24,Restock:4,
            Recover:4,Resume:8,Reserve:3,KeepSeals:10,Batch:200,Daily:2000)
        {
            BuyMaterials=true,WorkshopMaterials=false,MaterialHours=48,
            MaterialDailySeals=1000000,MaterialTargets=new(500,500,500,500,500,500)
        };
        var full=new SupplyForecast(20,1662,10,0);
        Check(Covered(cfg,full,false) && Target(cfg,full)==960,"material threshold");
        // Four verified officer offers from the incident. The old fallback
        // spent 7,200 seals after a stale chest page blocked stock checks.
        (int Balance,int Reward,int OldAmount)[] offers=[
            (89119,1700,9),(89019,1700,8),(89119,1789,10),(88908,1829,9)];
        int historical=0;
        foreach(var (balance,reward,old) in offers)
        {
            var forecast=full with{Tokens=full.Tokens+historical};
            int room=VentureRewardPolicy.RoomBudget(cfg,forecast.Tokens,balance,90000,historical,reward);
            Check(RoomMinimum(room,balance,90000,reward)==old,"reproduce the old exchange");
            Check(ForSealRoom(cfg,forecast,true,room)==0,"stock-only check failed, keep seals");
            Check(ForSealRoom(cfg with{WorkshopMaterials=true},forecast,true,room)==0,"no workshop quote");
            Check(ForSealRoom(cfg,forecast,false,room)==0,"manual hand-in, no material grant");
            Check(ForSealRoom(cfg,forecast,true,old)==0,"reject stale in-flight Venture quantity");
            historical+=old;
        }
        Check(historical==36 && historical*200==7200,"reported totals");
        Check(ForSealRoom(cfg,full with{Unknown=1},false,200)==0,"unknown forecast cannot authorize room purchases");
        Check(ForSealRoom(cfg,full with{Tokens=960},false,200)==0,"exact threshold");
        Check(ForSealRoom(cfg,full with{Tokens=950},false,200)==10,"stop at target");
        Check(ForSealRoom(cfg,full with{Tokens=950},true,200)==0,"partial material purchase cannot switch back");
        Check(ForSealRoom(cfg,full with{Tokens=950},false,3)==3,"never widen a smaller limit");
        Check(ForSealRoom(cfg with{BuyMaterials=false},full,false,200)==200,"legacy room policy");
        Check(ForSealRoom(cfg with{BuyMaterials=false},full,true,200)==0,"no conversion if permissions change");
        Check(full.Buy(cfg,88937,36)==200 && full.RestockBatch(cfg,88937,36)==0,"explicit restock remains separate");
        Check(Quantity(cfg,88937,0,200,1093,999)==200,"first eligible material exchange");
        Check(Quantity(cfg,88937,1000000,200,1093,999)==0 &&
            ForSealRoom(cfg,full,true,200)==0,"daily cap cannot authorize a substitute");
        Check(Quantity(cfg,88937,0,200,1093,0)==0 && ForSealRoom(cfg,full,true,200)==0,"full bags");
        Check(ForSealRoom(cfg,full with{Tokens=40},false,200)==200,"genuine shortage");
        Check(ForSealRoom(cfg,full with{Tokens=960,DispatchCost=910},false,200)==10,"keep the dispatch reserve");
        Console.WriteLine($"PASS GC material priority · {checks} checks");
    }
}
