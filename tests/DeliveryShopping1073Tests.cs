using EquinoxCompanion;
using System.Runtime.CompilerServices;
using Orders=EquinoxCompanion.WorkshopPurchaseOrders;
using Materials=EquinoxCompanion.VentureMaterialPolicy;

internal static class DeliveryShopping1073Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Delivery shopping · "+reason);
            checks++;
        }

        var cfg=new SupplySettings(Enabled:true,Buy:true,Deliver:true,KeepSeals:10000,Batch:200,Daily:2000)
            {BuyMaterials=true,WorkshopMaterials=true,MaterialHours=48,MaterialDailySeals=1000000};
        var now=DateTimeOffset.UnixEpoch.AddDays(12);
        const uint coke=5530,ore=5119;
        var plan=new WorkshopHelpPlan{Owner=1,Id=Guid.NewGuid(),Person="Sir",At=now,Projects=120,
            Signature="Main",Rows=[new(coke,"Coke",0,0,299),new(ore,"Peacock Ore",0,0,10)],
            Orders=[new(1,coke,150),new(2,ore,10),new(3,coke,149)]};
        Check(plan.ValidOrders(),"consistent group totals");
        Check(Orders.Offers(plan.SealNeeds(),plan.Orders,true).Single().Units==150,
            "a separate split emergency visit still buys only the current group");
        var covered=new SupplyForecast(2,1658,1,0);
        Check(Materials.Covered(cfg,covered,false) && !Materials.Covered(cfg,covered,true),
            "Venture funding and recovery stay ahead of materials");
        Check(Materials.ForSealRoom(cfg,covered,false,200)==0,"never dump spare seals into excess Ventures");
        Check(Materials.Quantity(cfg,89750,0,200,150,999)==99,"full quote when a single hand-in needed only 3");
        Check(Materials.Quantity(cfg,10600,0,200,150,999)==3,"protect seal floor");
        Check(Materials.Quantity(cfg,89750,999600,200,150,999)==2,"protect daily limit");
        Check(Materials.Quantity(cfg,89750,0,200,150,4)==4,"respect live bag capacity");
        Check(Materials.Quantity(cfg with{Batch=30},89750,0,200,150,999)==30,"smaller exchange setting");
        Check(Materials.Quantity(cfg with{BuyMaterials=false},89750,0,200,150,999)==0,"permission off");

        // Both the queue owner and a helper use the same sequence. A switch
        // to the quartermaster must keep the visit evidence across receipts.
        foreach(ulong buyer in new ulong[]{1,2})
        {
            var shared=plan;
            int seals=89750,spent=0;
            var bags=new Dictionary<uint,int>();
            (int Group,uint Item,int Amount)[] expected=[(1,coke,99),(1,coke,51),(2,ore,10),(3,coke,99),(3,coke,50)];
            foreach(var step in expected)
            {
                int? blocked=buyer==1?500:null;
                Check(VentureRecoveryPolicy.DeliveryShopping(cfg.Deliver,buyer==1?0:1,blocked),
                    "current blocked item or verified hand-in");
                var order=Orders.Offers(shared.SealNeeds(),shared.Orders).First();
                int units=Materials.Quantity(cfg,seals,spent,order.Price,order.Units,999);
                Check((order.Group,order.Item,units)==step,"fill earliest outstanding units");
                var quote=new VentureMaterialQuote(order.Item,order.Item==coke?"Coke":"Peacock Ore",
                    order.Price,units,bags.GetValueOrDefault(order.Item)){Plan=shared.Id,Order=order.Group};
                var pending=shared.Claim(buyer,quote);
                int cost=order.Price*units;
                Check(!Materials.MatchReceipt(quote,seals,seals-cost,quote.Before),"wait for stock");
                Check(Materials.MatchReceipt(quote,seals,seals-cost,quote.Before+units),"require both gains and payment");
                now=now.AddSeconds(1);
                shared=pending.Received(buyer,quote,now,"Buyer");
                bags[order.Item]=quote.Before+units;
                seals-=cost;
                spent+=cost;
            }
            Check(seals==27950 && spent==61800 && bags[coke]==299 && bags[ore]==10,"five receipts from one visit");
            Check(!Orders.Offers(shared.SealNeeds(),shared.Orders).Any(),"do not repeat fulfilled orders");
            Check(Materials.Source(true,shared.Projects,shared.Id,shared.Id,false,true)==Materials.Demand.Workshop,
                "no extra personal stock while the list exists");
            Check(Materials.Source(true,shared.Projects,Guid.NewGuid(),shared.Id,false,true)==Materials.Demand.Hold,
                "stop if the shared plan is replaced");
        }
        Console.WriteLine($"PASS Expert Delivery shopping 1073 · {checks} checks");
    }
}
