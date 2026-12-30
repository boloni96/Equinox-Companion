using System.Runtime.CompilerServices;
using EquinoxCompanion;
using Policy=EquinoxCompanion.VentureRewardPolicy;

internal static class VentureSealRoom975Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why)
        {
            if(!ok)throw new InvalidOperationException("Venture seal space · "+why);
            checks++;
        }
        var cfg=new SupplySettings(Enabled:true,Buy:true,Deliver:true,KeepSeals:10,Batch:200,Daily:2000);
        const int max=90000,reward=1490;
        int seals=89145,tokens=280,today=0;
        int remaining=Policy.RoomBudget(cfg,tokens,seals,max,today,reward);
        bool started=false;
        int Next(SupplySettings settings)=>Policy.RoomBatch(settings,tokens,seals,max,today,reward,remaining,started);
        Check(remaining==445 && Next(cfg)==200,"one blocked reward authorizes the spendable balance");
        Check(!VentureSupplyPolicy.MatchReceipt(tokens,tokens+200,seals,seals-39800,200) &&
              !VentureSupplyPolicy.MatchReceipt(tokens,tokens+199,seals,seals-40000,200),"both balances must match");
        foreach(int expected in new[]{200,200,45})
        {
            int amount=Next(cfg);
            Check(amount==expected && VentureSupplyPolicy.MatchReceipt(tokens,tokens+amount,seals,seals-200*amount,amount),
                "confirmed exchange of "+expected);
            remaining-=amount;today+=amount;tokens+=amount;seals-=amount*200;started=true;
            if(today==200)
            {
                Check(Policy.RoomBudget(cfg,tokens,seals,max,today,reward)==0 && Next(cfg)==200,
                    "the original visit continues after the first reward fits, a new visit cannot start");
                Check(Next(cfg with{KeepSeals=47000})==10 && Next(cfg with{Daily=205})==5 &&
                    Next(cfg with{Batch=3})==3 && Next(cfg with{Buy=false})==0 &&
                    Next(cfg with{Deliver=false})==0 && Next(cfg with{Enabled=false})==0,
                    "recheck protections and permissions during a visit");
            }
        }
        Check(Next(cfg)==0 && seals==145 && tokens==725 && today==445,"last partial batch then return to delivery");
        Check(Policy.RoomBatch(cfg,725,90000,max,0,reward,0,true)==0 &&
            Policy.RoomBatch(cfg,725,90000,max,0,reward,17,true)==17,"never expand a confirmed visit budget");
        Check(Policy.RoomBudget(cfg,280,89145,max,1994,reward)==0 &&
            Policy.RoomBudget(cfg,280,89145,max,1993,reward)==7 &&
            Policy.RoomBudget(cfg,64990,89145,max,0,reward)==10 &&
            Policy.RoomBudget(cfg,64994,89145,max,0,reward)==0,"daily and inventory limits must cover the award");
        Check(Policy.RoomBudget(cfg,280,89145,max,0,0)==0 &&
            Policy.RoomBudget(cfg,280,85000,max,0,reward)==0 &&
            Policy.RoomBudget(cfg,280,90001,max,0,reward)==0,"no purchase for invalid or unblocked offers");
        var normal=new SupplyForecast(10,280,1,0);
        Check(normal.RestockBatch(cfg,89145,0)==0 && (normal with{Tokens=40}).RestockBatch(cfg,89145,0)==200,
            "ordinary restock still requires a trigger and respects the per-purchase limit");
        Console.WriteLine($"PASS 975 seal space · {checks} checks including one visit for 445 Ventures");
    }
}
