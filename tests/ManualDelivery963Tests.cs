using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class ManualDelivery963Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string message){
            if(!ok)throw new InvalidOperationException("Manual delivery · "+message);
            checks++;
        }
        const uint gear=440, wood=990;
        IEnumerable<(uint Id,bool Untradable)> Catalog(string name)=>name.ToLowerInvariant() switch {
            "coat"=>[(gear,false)], "locked"=>[(441u,true)], "wood"=>[(wood,false)],
            "alias"=>[(443u,true),(444u,false)], "ambiguous"=>[(445u,false),(446u,false)], _=>[]
        };
        ManualDeliveryList Parse(string text)=>ManualDeliveryList.Parse(text,Catalog);
        bool Refused(string text){
            try{Parse(text);return false;}catch(InvalidOperationException){return true;}
        }
        var list=Parse("2x Coat\n1x Locked\n2x COAT\n2x Coat [HQ]\n7x Wood");
        Check(list.Rows.Length==4 && list.Rows[1].Untradable && list.Items.Length==3 &&
              list.Items[0]==new DeliveryItem(gear,false,4) && list.Items[1]==new DeliveryItem(gear,true,2),
            "draft keeps skipped rows, merges duplicates and separates quality");
        var locked=Parse("1x Locked");
        Check(locked.Rows.Length==1 && locked.Items.Length==0,"no empty handoff for a fully locked list");
        Check(Parse("1x Alias").Items.Single().ItemId==444,"one tradable homonym");
        Check(Refused("1x Wood\n2x Typo") && Refused("1x Ambiguous") && Refused("0x Locked"),
            "unrecognized, ambiguous and malformed entries still need correction");

        TradeBagSlot[] bags=[
            new(0,0,gear,false,1,1,false),new(0,1,gear,false,1,1,true),
            new(0,2,gear,false,1,1,false),new(0,3,gear,false,1,1,true),
            new(0,4,gear,true,2,99,false),new(0,5,wood,false,9,999,true)];
        var nq=new TradeItemKey(gear,false);
        var hq=new TradeItemKey(gear,true);
        var all=DeliveryHoldings.Counts(bags,false);
        var usable=DeliveryHoldings.Counts(bags,true);
        Check(all[nq]==4 && usable[nq]==2 && all[hq]==2 && !usable.ContainsKey(hq),
            "a carrier can only forward the tradable copies");
        DeliveryCopies? Copies(TradeItemKey k)=>new DeliveryCopies(all.GetValueOrDefault(k),usable.GetValueOrDefault(k));
        DeliveryRoundStop Stop(string id,int count)=>new(id,[new(gear,false,count)],false);
        int? None(string id,TradeItemKey k)=>0;
        var single=new ManualDeliveryStock(Copies,_=>0,None);
        var manifest=single.Allocate([new("other",list.Items,false)],false).Single().Items;
        Check(manifest.SequenceEqual(new DeliveryItem[]{new(gear,false,2),new(wood,false,7)}) &&
            single.Skipped[nq]==2 && single.Skipped[hq]==2 && list.Items[0].Quantity==4,
            "mixed stacks clip one quality, omit bound HQ and continue with wood without editing the draft");
        var trade=ItemTradePlan.Next(manifest.Select(i=>new TradeItemAmount(i.ItemId,i.Hq,i.Quantity)).ToArray(),bags);
        Check(trade.Select(b=>b.Source.Slot).SequenceEqual(new[]{1,3,5}) && trade.All(b=>b.Source.Tradable),
            "actual trade preparation selects eligible slots only");
        var fixedRoute=new ManualDeliveryStock(Copies,_=>0,None).Allocate(
            [new("blocked",locked.Items,false),Stop("regular",1),Stop("floater",2),Stop("last",1),
             new("wood",[new(wood,false,7)],false)],false);
        Check(fixedRoute.Select(s=>s.Recipient).SequenceEqual(new[]{"regular","floater","wood"}) &&
              fixedRoute[1].Items.Single().Quantity==1,"ordered recipients share one stock budget, empty stops removed");
        var top=new ManualDeliveryStock(Copies,_=>0,(id,k)=>id=="first"?3:2);
        var visits=top.Allocate([Stop("first",4),Stop("second",4),Stop("empty",4)],true);
        Check(visits.Length==2 && visits[0].Items.Single().Quantity==4 && visits[1].Items.Single().Quantity==3,
            "top-up charges only gaps and posts adjusted targets");
        Check(new ManualDeliveryStock(Copies,_=>1,None).Allocate([Stop("a",4)],false).Single().Items[0].Quantity==1,
            "garden reserve remains protected");
        Check(new ManualDeliveryStock(Copies,_=>0,None).Allocate(
            [new("hq",[new(gear,true,1)],false)],false).Length==0,"no visits for only bound copies");
        Check(new ManualDeliveryStock(_=>null,_=>0,None).Allocate([Stop("a",9)],false).Single().Items[0].Quantity==9 &&
            new ManualDeliveryStock(_=>new DeliveryCopies(1,1),_=>0,None).Allocate([Stop("a",9)],false).Single().Items[0].Quantity==1,
            "unobserved stock defers to live checks, known shortages reduce the offer");

        var pages=new DeliveryBagIndex();
        var now=DateTimeOffset.UtcNow;
        pages.Observe("other","bag:0",now,[gear],[new StorageStack(gear,3,false,"Coat",
            [new(1,1,true,false),new(2,2,false,true)])]);
        Check(pages.Copies("other",nq)==null,"partial pages cannot limit the sender");
        for(int i=1;i<4;i++)pages.Observe("other","bag:"+i,now,[],[]);
        Check(pages.Copies("other",nq)==new DeliveryCopies(3,2) && pages.Copies("main",nq)==null,
            "remote supplier mixed positions and character isolation");
        pages.Observe("other","bag:0",now.AddMinutes(1),[gear],[new StorageStack(gear,2,false,"Coat")]);
        Check(pages.Copies("other",nq)==null,"legacy stock has no copy evidence");

        int? Held(string id,TradeItemKey k)=>id=="alt"?2:0;
        var relay=new ManualDeliveryStock(_=>new DeliveryCopies(6,4),_=>0,Held)
            .Relay("main","alt",[Stop("alt",1),Stop("away",1)],[Stop("home",5)],true,_=>new DeliveryCopies(7,2));
        Check(relay.Stops.Length==2 && relay.Stops[0].Recipient=="away" && relay.Stops[1].Items.Single().Quantity==5 &&
              relay.SecondReserve.Single().Quantity==1 && relay.Returns.Single().Items.Single().Quantity==4,
            "top-up relay combines usable copies after outbound visits and the Alt's personal reserve");
        var reduced=new ManualDeliveryStock(_=>new DeliveryCopies(1,1),_=>0,Held)
            .Relay("main","alt",[],[Stop("home",5)],true,_=>new DeliveryCopies(7,2));
        Check(reduced.Returns.Single().Items.Single().Quantity==3,"a bound copy on the second carrier cannot fund a return");
        var personal=new ManualDeliveryStock(k=>k==nq?new DeliveryCopies(3,0):new DeliveryCopies(4,4),_=>0,
            (id,k)=>id=="alt" && k==nq?2:0).Relay("main","alt",[Stop("alt",3)],
            [new("home",[new(gear,false,2),new(wood,false,1)],false)],true,
            k=>k==nq?new DeliveryCopies(2,2):new DeliveryCopies(0,0));
        Check(personal.SecondReserve.Single()==new DeliveryItem(gear,false,2) &&
            personal.Returns.Single().Items.Single()==new DeliveryItem(wood,false,1),
            "unfilled personal top-up cannot donate the Alt's own stock to another character");
        var oneWay=new ManualDeliveryStock(Copies,_=>0,None)
            .Relay("main","alt",[Stop("away",2)],[Stop("home",1)],false,_=>null);
        Check(oneWay.SecondCarrier=="" && oneWay.Stops.Single().Recipient=="away" && oneWay.Returns.Length==0,
            "if the return is exhausted the outward route can still run");
        var noTrip=new ManualDeliveryStock(Copies,_=>0,None)
            .Relay("main","alt",[],[new("home",locked.Items,false)],true,_=>null);
        Check(noTrip.Stops.Length==0 && noTrip.Returns.Length==0,"nothing tradable never creates a relay");
        Console.WriteLine($"PASS 963 Manual deliveries · {checks} checks · drafts, mixed copies, stock, top-ups and relays");
    }
}
