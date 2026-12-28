using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class VentureRewards926Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string label)
        {
            if(!ok)throw new InvalidOperationException("Venture rewards · "+label);
            checks++;
        }
        var now=DateTimeOffset.UtcNow;
        var movement=new QuestMovementPause();
        Check(!movement.Observe(now,false) && movement.Observe(now,true) &&
            movement.Observe(now.AddMilliseconds(300),false) && movement.Observe(now.AddMilliseconds(330),true) &&
            movement.Observe(now.AddMilliseconds(829),false) && !movement.Observe(now.AddMilliseconds(830),false),
            "brief releases do not restart the cleanup walk between movement inputs");
        var cfg=new SupplySettings(Enabled:true,Buy:true,Deliver:true,SaleLimit:25000,ArmouryRewards:true);
        var high=new SupplyForecast(10,80,1,0);
        Check(!cfg.ListRewards && cfg.KeepAppearances,"safe defaults");
        Check(!VentureRewardPolicy.Due(cfg,high,5) && VentureRewardPolicy.Due(cfg,high,4) &&
            !VentureRewardPolicy.Due(cfg,high,-1) && VentureRewardPolicy.Due(cfg,high with{Tokens=79},99) &&
            !VentureRewardPolicy.Due(cfg with{Enabled=false},high,0),"space and restock triggers");
        var stored=new OrganizerDresserSnapshot(now,[],[10]){DresserItems=[11,12],CabinetAt=now};
        Check(VentureRewardPolicy.CollectionBlock(stored,10,true,now)=="" &&
            VentureRewardPolicy.CollectionBlock(stored,11,false,now)=="" &&
            VentureRewardPolicy.CollectionBlock(stored,12,true,now)=="","exact stored copies");
        Check(VentureRewardPolicy.CollectionBlock(stored,13,true,now)!="" &&
            VentureRewardPolicy.CollectionBlock(stored,13,false,now)!="" &&
            VentureRewardPolicy.CollectionBlock(stored with{DresserItems=null},11,false,now)!="" &&
            VentureRewardPolicy.CollectionBlock(stored with{CabinetAt=null},10,true,now)!="" &&
            VentureRewardPolicy.CollectionBlock(stored,11,false,now.AddHours(25))!="" &&
            VentureRewardPolicy.CollectionBlock(null,11,false,now)!="","unknown or missing kept");
        var stamp=new SupplyStamp(11,3200,2,now.ToUnixTimeSeconds(),true,"First");
        var gear=new SupplyPiece(11,3200,2,"Above market ceiling",stamp,true){PriceCandidate=true};
        Check(VentureRewardPolicy.Candidate(gear,cfg) && !VentureRewardPolicy.Candidate(gear,cfg with{ArmouryRewards=false})
            && !VentureRewardPolicy.Candidate(gear,cfg with{SaleLimit=0}),"permissions");
        Check(!VentureRewardPolicy.Candidate(gear with{Receipt=null},cfg with{BagGear=true}) &&
            !VentureRewardPolicy.Candidate(gear with{StoreReward=true},cfg) &&
            !VentureRewardPolicy.Candidate(gear with{Receipt=stamp with{Retired=true}},cfg) &&
            !VentureRewardPolicy.Candidate(gear with{PriceCandidate=false},cfg) &&
            !VentureRewardPolicy.Candidate(gear,cfg,gear with{Slot=4}),"exact drop only");
        var bound=gear with{Block="",Market=false,PriceCandidate=false};
        Check(bound.Automatic && !VentureRewardPolicy.Candidate(bound,cfg) &&
            VentureMarket.Approve([bound],null,null,1,53).Single()==bound,"stored untradeable skips quotes");
        Check(VentureRewardPolicy.CollectionBlock(stored with{DresserItems=null},10,true,now)=="" &&
            VentureRewardPolicy.CollectionBlock(null,10,true,now,true)=="" &&
            VentureRewardPolicy.CollectionBlock(stored,10,true,now,false)!="","independent cabinet evidence");
        Check(VentureRewardPolicy.InRun(bound,[gear]) && !VentureRewardPolicy.InRun(bound,[]) &&
            !VentureRewardPolicy.InRun(bound with{Receipt=null},[gear]) &&
            !VentureRewardPolicy.InRun(bound,[gear with{Receipt=stamp with{At=stamp.At-1}}]),"cleanup only accepts original receipts");
        Check(VentureRewardPolicy.Barracks(3) is {City:130,Interior:535,Entrance:2007529,Exit:2007530,ExitWarp:131244} &&
            VentureRewardPolicy.Barracks(1)?.Interior==536 && VentureRewardPolicy.Barracks(2)?.Interior==534 &&
            VentureRewardPolicy.Barracks(0)==null,"company door and room");
        var flames=VentureRewardPolicy.Barracks(3)!;
        Check(flames.ProbeClimb(130,2007529,8.52f,78.6f) && !flames.ProbeClimb(130,2007529,1.13f,10.9f) &&
            !flames.ProbeClimb(535,2007530,8.52f,78.6f) && !flames.ProbeClimb(130,2007530,8.52f,78.6f) &&
            !flames.ProbeClimb(130,2007529,1,78.6f),"probe only a distant climb to the correct barracks entrance");
        int Room(SupplySettings settings,int seals=90000,int bought=0,int tokens=5000,int reward=2049)=>
            VentureRewardPolicy.RoomBatch(settings,tokens,seals,90000,bought,reward);
        Check(Room(cfg)==99 && Room(cfg,86926)==0 && Room(cfg,86927)==99 && Room(cfg,90000,0,5000,0)==0,
            "full first batch only for a blocked award, exact fit and no officer offer");
        var small=cfg with{Batch=5};
        Check(Room(small)==5 && Room(small,89000,5)==5 && Room(small,88000,10)==5 &&
            Room(small,87000,15)==5 && Room(small,86800,16)==0,"per-exchange limit and no fresh trip after the offer fits");
        Check(Room(cfg with{KeepSeals=87000})==0 && Room(cfg,90000,cfg.Daily-15)==0 &&
            Room(cfg with{Enabled=false})==0 && Room(cfg with{Deliver=false})==0 &&
            Room(cfg with{Buy=false})==0 && Room(cfg,tokens:64990)==0 && Room(cfg,tokens:-1)==0,
            "do not spend if protected, insufficient or disabled");
        var rules=new SellerSettings{Enabled=true,PercentUndercut=true,UndercutPercent=1,RoundTo=1,LowOutlierPercent=0,
            HistoryDays=90,HistoryRule=SellerHistoryRule.Median,MinimumHistorySales=3,HistoryOutlierPercent=50,UseHistory=true};
        var comparison=new SellerComparison(11,53,now,true,[new(4,340748,false,1)],true,[]);
        SellerDecision Price(SellerComparison data,params ulong[] own)=>
            VentureRewardPolicy.Price(11,53,25000,data,own.ToHashSet(),rules,now,false);
        Check(Price(comparison).Price==337340 && Price(comparison,4).Price==340748,"percentage vs own listing");
        rules.RoundTo=100;
        Check(Price(comparison).Price==337300,"rounding");
        rules.MinimumPrices[11]=339000;
        Check(Price(comparison).Price==339000,"item minimum");
        rules.ExcludedItems.Add(11);
        Check(!Price(comparison).CanApply,"seller exclusion");
        rules.ExcludedItems.Clear();rules.MinimumPrices.Clear();
        Check(!Price(comparison with{WorldId=54}).CanApply && !Price(comparison with{ItemId=12}).CanApply &&
            !Price(comparison with{Complete=false}).CanApply && !Price(comparison with{Offers=[new(4,25200,false,1)]}).CanApply,
            "wrong market, partial data or final price too low");
        SellerSale Sale(long value)=>new(value,false,1,now);
        Check(!Price(comparison with{Offers=[],History=[Sale(30000),Sale(35000)]}).CanApply &&
            Price(comparison with{Offers=[],History=[Sale(30000),Sale(35000),Sale(36000)]}).Price==35000,"history fallback");
        var before=new Dictionary<(int,int),uint>{[(3200,2)]=11,[(0,1)]=0,[(0,2)]=44};
        var after=new Dictionary<(int,int),uint>{[(3200,2)]=0,[(0,1)]=11,[(0,2)]=44};
        Check(VentureRewardPolicy.TransferConfirmed(gear,(0,1),before,after) &&
            !VentureRewardPolicy.TransferConfirmed(gear,(0,1),before,before),"one controlled move");
        after[(0,2)]=45;
        Check(!VentureRewardPolicy.TransferConfirmed(gear,(0,1),before,after),"other inventory change");
        var listed=new MarketStock(2,11,"Reward",false,1,337340,now,Materia:"");
        var old=listed with{Slot=1};
        Check(VentureRewardPolicy.Posted([old],[old,listed],11,337340,true) &&
            !VentureRewardPolicy.Posted([old],[old],11,337340,true) &&
            !VentureRewardPolicy.Posted([old],[old,listed],11,337340,false) &&
            !VentureRewardPolicy.Posted([old],[old,listed],11,340748,true) &&
            !VentureRewardPolicy.Posted([old],[old,listed with{Hq=true}],11,337340,true),"new slot plus inventory receipt");
        Console.WriteLine($"PASS Companion 926 · {checks} venture reward groups");
    }
}
