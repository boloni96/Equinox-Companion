using EquinoxCompanion;
using System.Text.Json;

internal static class VentureSupplyTests
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Run()
    {
        void Test(bool expected,string name)
        {
            if(!expected)throw new Exception("Venture management: "+name);
        }
        var cfg=new SupplySettings(Enabled:true,Buy:true,Deliver:true);
        var f=new SupplyForecast(15,137,10,0);
        Test(f.Time=="9h 08m" && !f.Below(8),"Leonis, five quick and five targeted");
        Test((f with{Rate=20}).Time=="6h 51m" && (f with{Rate=10}).Time=="13h 42m","coverage follows plan");
        Test((f with{Rate=4,Active=2}).For(24)==96,"alt scale");
        Test(VentureSupplyPolicy.Minutes(60,20,true)==40 && VentureSupplyPolicy.Minutes(60,10,true)==50 &&
            VentureSupplyPolicy.Minutes(60,25,false)==60 && VentureSupplyPolicy.Minutes(1080,30,false)==1080,"duration");
        Test(Math.Abs(VentureSupplyPolicy.Rate(2,1080)-1d/9)<.00001 && VentureSupplyPolicy.Rate(1,40)==1.5,"long and short tasks");
        Test(!(f with{Tokens=60}).Recovery(cfg,false) && (f with{Tokens=59}).Recovery(cfg,false),"enter below four hours");
        Test((f with{Tokens=119}).Recovery(cfg,true) && !(f with{Tokens=120}).Recovery(cfg,true),"release at eight, not twenty-four");
        Test(!(f with{Tokens=16}).CanSpend(cfg,2) && (f with{Tokens=17}).CanSpend(cfg,2),"floor holds one hour");
        Test(f.Buy(cfg,10999,0)==4 && f.Buy(cfg,9999,0)==0 && f.Buy(cfg,90000,0)==99 &&
            f.Buy(cfg,90000,498)==2 && f.Buy(cfg,90000,501)==0,"reserve and spending limits");
        Test((f with{Tokens=358}).Buy(cfg,90000,0)==2 && (f with{Tokens=361}).Buy(cfg,90000,0)==0 &&
            (f with{Tokens=0}).Buy(cfg,12000,0)==10 && (f with{Unknown=1}).Buy(cfg,90000,0)==0,"target and unknown");
        Test(f.Buy(new(),90000,0)==0 && !new SupplySettings(Recover:10).Valid(),"opt-in only");
        // A partial purchase used to suppress all deliveries for the entire visit.
        var recovery=new SupplyForecast(16,16,10,0);
        var reserve=cfg with{KeepSeals=100};
        Test(recovery.Buy(reserve,3105,0)==15 &&
            recovery.NeedsDeliveryForRestock(reserve,3105,0,false) &&
            recovery.Buy(reserve,3105+2039+2029,0)==35,
            "check eligible drops on entry even if a small purchase is possible");
        var afterPurchase=recovery with{Tokens=31};
        Test(afterPurchase.NeedsDeliveryForRestock(reserve,105,15,true) && afterPurchase.Buy(reserve,105,15)==0 &&
            afterPurchase.Buy(reserve,105+2039+2029,15)==20 &&
            afterPurchase.Buy(cfg,105+2039+2029,15)==0,"fresh seals after delivery and exact configured reserve");
        var sustained=recovery with{Tokens=80};
        Test(!sustained.NeedsDeliveryForRestock(reserve,3105,0,false) &&
            sustained.NeedsDeliveryForRestock(reserve,3105,0,true) &&
            sustained.NeedsDeliveryForRestock(reserve,100+48*200-1,0,true) &&
            !sustained.NeedsDeliveryForRestock(reserve,100+48*200,0,true),
            "recovery persists to the restore threshold while ordinary restocks use seals first");
        Test(recovery.Buy(reserve,22500,0)==99 &&
            !recovery.NeedsDeliveryForRestock(reserve,22500,0,true) &&
            !recovery.NeedsDeliveryForRestock(reserve,3105,485,true) &&
            recovery.NeedsDeliveryForRestock(reserve,3105,484,true) &&
            !recovery.NeedsDeliveryForRestock(reserve,105,500,true),
            "no extra delivery just because the batch or daily limit constrains purchases");
        Test(!recovery.NeedsDeliveryForRestock(reserve with{Deliver=false},3105,0,true) &&
            !recovery.NeedsDeliveryForRestock(reserve with{Buy=false},3105,0,true) &&
            !recovery.NeedsDeliveryForRestock(reserve with{Enabled=false},3105,0,true) &&
            !recovery.NeedsDeliveryForRestock(reserve with{Assist=false},3105,0,true) &&
            !(recovery with{Unknown=1}).NeedsDeliveryForRestock(reserve,105,0,true) &&
            !(recovery with{Tokens=128}).NeedsDeliveryForRestock(reserve,105,0,true) &&
            sustained.NeedsDeliveryForRestock(reserve,299,0,false),
            "respect permissions and known demand, keep normal delivery when a purchase is impossible");
        Console.WriteLine("PASS Recovery checks delivery before a partial restock and respects seal and purchase limits");
        var plan=new VenturePlan([new(1,3),new(395,1)],VentureEnd.Restart,"r");
        (int,int) Terms(uint id)=>id==395?(2,60):(1,40);
        Test(Math.Abs(VentureSupplyPolicy.PlanRate(plan,0,1440,Terms)-5d/3)<1e-7,"time-weighted mixed plan");
        Test(VentureSupplyPolicy.PlanRate(plan with{End=VentureEnd.Stop},4,1440,Terms)==0 &&
            VentureSupplyPolicy.PlanRate(plan with{End=VentureEnd.Quick},4,1440,Terms)==2,"terminal and fallback rates");
        Test(VentureSupplyPolicy.PlanRate(new([new(1,9999)],VentureEnd.Restart,"x"),8,1440,Terms)==1.5,"long repeat rate");
        var row=new VentureRetainer("11","Sir",16,100,395,500);
        var order=new VentureOrder(true);
        Test(VentureSupplyPolicy.Repeat(row,order,null,new(41,"",500))==41 &&
            VentureSupplyPolicy.Repeat(row with{Task=0},order,null,new(41,"",500))==41 &&
            VentureSupplyPolicy.Repeat(row,order,null,new(41,"",490))==395 &&
            VentureSupplyPolicy.Repeat(row,order with{Reset="edited"},null,new(41,"",500))==395,"temporary repeat and manual changes");
        Test(VentureSupplyPolicy.HelperCount(10,7,13,0,0,0)==2 && VentureSupplyPolicy.HelperCount(10,7,13,10,3100,0)==0 &&
            VentureSupplyPolicy.HelperCount(2,7,13,20,12000,3)==2,"limited trial, losses and cap");
        Test(VentureSupplyPolicy.PriceAllowed(5000,2000,1500,5,TimeSpan.FromMinutes(3)) &&
            !VentureSupplyPolicy.PriceAllowed(5000,2000,null,5,TimeSpan.Zero) &&
            !VentureSupplyPolicy.PriceAllowed(5000,2000,7500,5,TimeSpan.Zero) &&
            !VentureSupplyPolicy.PriceAllowed(5000,2000,950,6,TimeSpan.FromHours(1)),"expensive or stale prices protected");
        Test(VentureSupplyPolicy.MatchReceipt(7,17,15000,13000,10) &&
            !VentureSupplyPolicy.MatchReceipt(7,17,15000,12000,10) && !VentureSupplyPolicy.MatchReceipt(7,15,15000,13000,10),"two-sided receipts");
        Test(VentureSupplyPolicy.ExchangePrompt("Exchange 2,000 seals for 10 Ventures?",10) &&
            !VentureSupplyPolicy.ExchangePrompt("Exchange 2,000 seals for 11 Ventures?",10) &&
            !VentureSupplyPolicy.ExchangePrompt("Exchange 2,000 seals for 10 other items?",10),"exact confirmation");
        var book=new VentureBook();
        book.Supplies.Overrides["a/11"]=new(41,"",500);
        book.Supplies.Ledger["a"]=[new(55,Spent:2)];
        book.Supplies.Locked.Add("b/11");
        var copy=book.Snapshot();
        book.Supplies.Ledger["a"].Clear();
        var saved=JsonSerializer.Deserialize<VentureBook>(JsonSerializer.Serialize(copy))!;
        Test(saved.Supplies.Overrides["a/11"].Original==41 && saved.Supplies.Ledger["a"].Count==1 &&
            saved.Supplies.Locked.SetEquals(["b/11"]) && saved.Local.Count==0,"isolated settings across save and pairing");
        Test(VentureSupplyPolicy.Cap(new(2,6,5000,30000,[0,64]),1)==64,"character-specific cap");
        var config=new Configuration();
        config.UseRetainerAssignments.Add(7);
        config.RetainerAssignments[7]=[new(123,[36,40,42],[501])];
        var protections=new VentureGearProtection(config,new(),7,[],null);
        foreach(var (item,category) in new (uint,uint)[]{(101,36),(102,40),(103,42),(501,35)})
        {
            Test(protections.DeliveryExclusion(item,category)==null,"storage destinations allow delivery");
            Test(protections.ReservedForPreparation(item,category),"preserve preparation reservations");
        }
        Test(!(protections with{Owner=8}).ReservedForPreparation(101,36),"no cross-character assignment");
        protections.Supplies.Protect.Add(101);
        Test(protections.DeliveryExclusion(101,36)=="Expert Delivery exclusion" &&
            protections.DeliveryExclusion(104,36)==null,"explicit Protect only covers that item");
        config.Seller.ExcludedItems.Add(102);
        config.Seller.MinimumPrices[103]=500;
        config.DuplicateDepositExclusions.Add(501);
        config.ArmoireExcludedItems[7]=[104];
        Test(protections.DeliveryExclusion(102,40)=="Seller exclusion" &&
            protections.DeliveryExclusion(103,42)=="Seller minimum price" &&
            protections.DeliveryExclusion(501,35)=="Duplicate deposit exclusion" &&
            protections.DeliveryExclusion(104,36)=="Armoire exclusion","independent exclusions still win");
        var active=protections with{Plan=[new(105,"Example",1)],Entrust=new([],[],[106])};
        Test(active.DeliveryExclusion(105,40)=="Current retrieval plan" &&
            active.DeliveryExclusion(106,42)=="Protected in Organizer","live reservations survive assignments");
        config.RetrievalPresets.Add(new("Saved",[new(107,"Example",1)],Entrust:new(
            new(){[108]=1},new(){[36]=1,[42]=0},[109])));
        Test(protections.DeliveryExclusion(107,40)=="Retrieval plan · Saved" &&
            protections.DeliveryExclusion(108,40)=="Keep item · Saved" &&
            protections.DeliveryExclusion(109,42)=="Protected by plan · Saved" &&
            protections.DeliveryExclusion(110,36)=="Keep category · Saved" &&
            protections.DeliveryExclusion(111,42)==null,"saved keep rules are independent of storage categories");
        Console.WriteLine("PASS Expert Delivery ignores item and category assignments while preserving exclusions and preparation");
        Console.WriteLine("PASS Adaptive Ventures coverage, recovery, price checks, receipts and persistence");
    }
}
