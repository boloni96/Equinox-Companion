using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;
using Gc=EquinoxCompanion.GcRequestPolicy;

internal static class GcDelivery1032Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool condition,string reason)
        {
            if(!condition)throw new InvalidOperationException("GC delivery · "+reason);
            checks++;
        }
        var legacy=new GcRequest(8,500,10,false,false,1000,100,3);
        var split=legacy with {Owned=10,HqOwned=6};
        Check(!JsonSerializer.Serialize(legacy).Contains("HqOwned") &&
            JsonSerializer.Deserialize<GcRequest>(JsonSerializer.Serialize(split))==split,"old and new scans");
        Check(!Gc.Valid([split with {HqOwned=11}]) && !Gc.Valid([split with {HqOwned=-1}]),"invalid quality count");
        var officer=Gc.Save(null,50000,true,[legacy]);
        var timers=Gc.Save(officer,50100,false,[split with {Exp=0,Seals=0}]);
        Check(timers.Rows.Single()==split && timers.Officer,"Timers refreshes both quantities without losing reward data");
        Check(Gc.Need([split])[500]==4,"4 NQ and 6 HQ cannot complete a request for 10");
        var second=split with {Job=9,Quantity=4};
        var first=split with {Quantity=6};
        Check(Gc.Need([first,second]).Count==0,"separate jobs can use separate complete stacks");
        Check(Gc.Need([first,second with {Quantity=5}])[500]==1,"reuse bag count once across jobs");
        Check(Gc.Combine("home",[("home",[split]),("a",[split]),("b",[legacy])])[500]==21,
            "full main requirement plus each separate shortage");
        Check(Gc.DeliveryHeld([legacy],0,0)==(3,0) && Gc.DeliveryHeld([legacy],null,null,true)==(0,0),
            "legacy credit without inventing tradable relay copies");
        Check(Gc.DeliveryHeld([split],0,0)==(4,6),"fresh quality counts override outdated bag pages");
        Check(Gc.DeliveryTarget([legacy],3,0,7,10,true)==(10,0),"finish partial NQ even with HQ preference");
        Check(Gc.DeliveryTarget([legacy],0,3,10,7,false)==(0,10),"complete partial HQ");
        Check(Gc.DeliveryTarget([first,second],0,0,4,6,true)==(4,6),"allocate two jobs from available stock");
        Check(Gc.DeliveryTarget([legacy],10,2,0,0,true)==(10,0),"reserve a whole set on the main");
        Check(Gc.DeliveryTarget([legacy],0,0,10,10,true)==(0,10),"HQ wins tied supplies");

        int? Held(string who,TradeItemKey key)=>who=="a"?3:0;
        var pool=new ManualDeliveryStock(_=>new DeliveryCopies(19,19),_=>0,Held);
        var route=pool.Relay("main","alt",[new("a",[new(500,false,10)],false)],
            [new("b",[new(500,false,2)],false)],true,_=>new DeliveryCopies(0,0),[new(500,false,10)]);
        Check(route.Stops.Length==2 && route.Stops[0].Recipient=="a" && route.Stops[0].Items.Single().Quantity==10 &&
            route.Stops[1].Recipient=="alt" && route.Stops[1].Items.Single().Quantity==2 &&
            route.Returns.Single().Recipient=="b" && pool.Skipped.Count==0,"reserve 10, top up 7, relay 2");
        Console.WriteLine($"GC delivery 1032 · {checks} checks passed");
    }
}
