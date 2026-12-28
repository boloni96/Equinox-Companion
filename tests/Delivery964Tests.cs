using System.Runtime.CompilerServices;
using EquinoxCompanion;

internal static class Delivery964Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string reason){
            if(!ok)throw new InvalidOperationException("Delivery 964 · "+reason);
            checks++;
        }
        const uint wood=990, ore=991;
        var key=new TradeItemKey(wood,false);
        DeliveryRoundStop Stop(string id,int n)=>new(id,[new(wood,false,n)],true);
        int? Empty(string id,TradeItemKey k)=>0;
        ManualDeliveryStock Stock(int count,int reserve=0)=>new(
            k=>k==key?new DeliveryCopies(count,count):new DeliveryCopies(0,0),_=>reserve,Empty);
        var request=Stop("first",10);
        var partial=Stock(5);
        var actual=partial.Allocate([request],false);
        Check(actual.Single().Items.Single().Quantity==5 && partial.Skipped[key]==5,"10 requested, 5 available");
        Check(request.Items.Single().Quantity==10 && Stock(14).Allocate([request],false).Single().Items.Single().Quantity==10,
            "reopening a plan keeps the request and never oversends");
        Check(Stock(0).Allocate([request],false).Length==0,"no empty visits");
        Check(Stock(5,5).Allocate([request],false).Length==0,"reserved stock never moves");
        var mixed=new ManualDeliveryStock(k=>k==key?new DeliveryCopies(7,5):k.Hq?
            new DeliveryCopies(1,1):new DeliveryCopies(0,0),_=>0,Empty);
        var route=mixed.Allocate([new("empty",[new(ore,false,20)],false),Stop("a",3),Stop("b",4),Stop("c",10),
            new("last",[new(ore,false,4),new(wood,true,12)],false)],false);
        Check(route.Select(r=>r.Recipient).SequenceEqual(new[]{"a","b","last"}) &&
            route.Select(r=>r.Items.Single().Quantity).SequenceEqual(new[]{3,2,1}) && route[^1].Items[0].Hq,
            "visit order shares stock and skips empty donors, qualities stay separate");
        var top=new ManualDeliveryStock(_=>new DeliveryCopies(5,5),_=>0,(id,k)=>id=="stocked"?10:3);
        var visits=top.Allocate([Stop("stocked",10),request],true);
        Check(DeliveryRoundStop.Visits(visits,true,(id,k)=>id=="stocked"?10:3).Single().Items.Single().Quantity==8,
            "three held plus five deliverable yields an eight-item top-up target");
        var unknown=Stock(5).Allocate([request],true);
        Check(unknown.Single().Items.Single().Quantity==5,"empty destination takes all five");
        var kit=new DeliveryKitCheck("company",[2]);
        var part=Stock(5,1).Allocate([new("fc",[new(wood,false,7),new(ore,false,1)],true,kit)],
            true,protectedStock:[new(wood,false,2)]);
        Check(part.Single().Items.Single()==new DeliveryItem(wood,false,2) && part[0].Kit==kit && part[0].CheckEstate,
            "send partial kits without spending gardening or carrier FC reserves, retain slot and estate checks");
        var fixedRelay=Stock(5).Relay("main","alt",[Stop("regular",3)],[Stop("back",6),Stop("last",8)],false,_=>null);
        Check(fixedRelay.Stops[^1].Items.Single().Quantity==2 && fixedRelay.Returns.Single().Items.Single().Quantity==2,
            "fixed relay sends the remaining two once");
        var direct=Stock(5).Relay("main","alt",[request],[Stop("back",6)],false,_=>null,
            [new(wood,false,2)]);
        Check(direct.Returns.Length==0 && direct.Stops.Single().Items.Single().Quantity==3 &&
            direct.SourceReserve.Single().Quantity==2,"empty return route preserves outbound reserve");
        var relay=new ManualDeliveryStock(_=>new DeliveryCopies(5,5),_=>0,(id,k)=>id=="alt"?4:0)
            .Relay("main","alt",[Stop("regular",2)],[Stop("back",10)],true,_=>new DeliveryCopies(5,4),
                [new(wood,false,1)],[new(wood,false,2)]);
        Check(relay.Returns.Single().Items.Single().Quantity==4 && relay.Stops[^1].Items.Single().Quantity==6 &&
            relay.SourceReserve.Single().Quantity==1 && relay.SecondReserve.Single().Quantity==2,
            "two spare Alt copies plus two from Main fill a partial return");
        var noAlt=Stock(2).Relay("main","alt",[],[Stop("back",9)],true,_=>new DeliveryCopies(1,0),
            [],[new(wood,false,1)]);
        Check(noAlt.Returns.Single().Items.Single().Quantity==2 && noAlt.Stops.Single().Items.Single().Quantity==2,
            "bound Alt copy does not inflate load");

        TradeBagSlot[] bags=[new(0,0,wood,false,3,99,true),new(0,1,wood,false,5,99,false),
            new(0,2,wood,false,2,99,true),new(0,3,ore,false,1,99,false)];
        var offered=DeliveryAvailability.Offer([new(wood,false,10),new(ore,false,20)],bags,_=>1,[new(wood,false,1)]);
        Check(offered.Single()==new DeliveryItem(wood,false,3),"live supplier shrinks after reserves and excludes bound copies");
        Check(DeliveryAvailability.Offer(request.Items,[],_=>0,null).Length==0,"live sender with no stock");
        Check(DeliveryAvailability.Gap(request.Items[0],3,new(){{"990:false",5}})==5 &&
            DeliveryAvailability.Gap(request.Items[0],8,new(){{"990:false",5}})==2 &&
            DeliveryAvailability.Gap(request.Items[0],3,null)==7,"live top-ups check the smaller of stock and recipient gap");

        var preset=new RetrievalPreset("Gathering",[new(wood,"Wood",1),new(ore,"Ore",500)]);
        var rule=CollectionRule.Snapshot(preset,_=>1);
        var policy=new CollectionPolicy(new("alt",CollectionPlan.Bags,[rule,rule]));
        int Keep(TradeItemKey k)=>policy.Keep(k,_=>1);
        var tradable=DeliveryHoldings.Counts(bags,true);
        var all=CollectionPolicy.Select(tradable,Keep,true,new Dictionary<TradeItemKey,int>());
        Check(all.Single()==new DeliveryItem(wood,false,5),"collection ignores saved quantities and deduplicates overlapping plans");
        Check(CollectionPolicy.Select(new(){{new(ore,false),1}},Keep,true,new Dictionary<TradeItemKey,int>()).Single().Quantity==1,
            "one of a listed 500 is collected");
        Check(CollectionPolicy.Select(new(),Keep,true,new Dictionary<TradeItemKey,int>()).Length==0,
            "an empty donor offers nothing");
        var credited=new Dictionary<TradeItemKey,int>{{key,3}};
        Check(CollectionPolicy.Select(tradable,Keep,false,credited).Single().Quantity==3,
            "unselected bag stock is not collected");
        Check(CollectionPolicy.Select(tradable,k=>CollectionPolicy.Reserve(8,5,3,0),true,credited).Single().Quantity==3,
            "Alt forwards all credited cargo even when Keep exceeds its own stock");
        Console.WriteLine($"PASS 964 Delivery · {checks} checks · partial stock, live offers, relays, submarine reserves and collect all");
    }
}
