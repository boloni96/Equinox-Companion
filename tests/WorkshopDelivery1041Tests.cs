using System.Runtime.CompilerServices;
using EquinoxCompanion;
using D=EquinoxCompanion.SubmarineDelivery;
using W=EquinoxCompanion.WeeklySparePlan;

internal static class WorkshopDelivery1041Tests
{
    [ModuleInitializer] internal static void Run()
    {
        int checks=0;
        void Check(bool ok,string why){
            if(!ok)throw new InvalidOperationException("Workshop pickup · "+why);
            checks++;
        }
        static D.Contact Member(string id,string account,string service)=>
            new(new SharedCharacter(id,id,"Home","DC","Region",account,[],account,GameAccountKey:service),
                account,account);
        var carrier=Member("carrier","MAIN","1");
        var first=Member("first","ALT","2");
        var partner=Member("partner","MAIN","1");
        var choices=D.AccountRoutes(carrier,[(first,1),(partner,2)]);
        Check(choices.Length==3 && choices[0] is {Outbound:"ALT",Returning:"MAIN"} &&
            choices[0].Label.Contains("Both accounts"),"show both accounts by default");
        Check(choices[1] is {Outbound:"ALT",Returning:""} && choices[2] is {Outbound:"",Returning:"MAIN"},
            "one-way and return-only selections");
        Check(D.AccountRoutes(carrier,[(first,1)]).Single().Returning=="" &&
            D.AccountRoutes(carrier,[(partner,2)]).Single().Outbound=="","single account");
        Check(D.AccountRoutes(carrier,[(Member("same","alias","1"),1),(partner,2)]).Length==2,
            "two labels for one service cannot form a two-client route");
        Check(D.AccountRoutes(carrier,[(first,1),(partner,2),(Member("third","Other","3"),1)])
            .Count(o=>o.Returning=="MAIN" && o.Outbound!="")==2,"separate service pairs");

        Dictionary<uint,int> total=new(){{24358,8},{24352,8},{23905,6},{21795,2},{24351,6},{24361,6},{21796,3},{21797,2}};
        var local=total.Keys.Where(id=>id!=21797).ToDictionary(id=>id,id=>2);
        var now=DateTimeOffset.UtcNow;
        var pages=new W.Pages();
        pages.Observe("fc:home:20001",now,[],total.Select(p=>new StorageStack(p.Key,p.Value,false,"part")).ToArray());
        pages.Observe("fc:other:20001",now,[],[new(21797,99,false,"other FC")]);
        var records=new WorkshopPartPlan.PickupRecords();
        records.Chest(pages,"home",31,2,local,now);
        Check(local.Values.Sum()==14 && total.Sum(p=>records.ToCheck(p.Key,100))==27,
            "41 stored, 14 kept, 27 recorded pickup candidates");
        Check(records.ToCheck(21795,2)==0 && records.ToCheck(21797,2)==2 && records.ToCheck(21796,3)==1 &&
            records.Describe(21796,1).Contains("FC tab 2"),"correct copy counts per item");
        var more=new W.Pages();
        more.Observe("fc:home:20000",now,[],[new(1,2,false,"mixed",[new(1,1,true,false),new(2,1,false,true)]),
            new(1,20,true,"HQ")]);
        more.Observe("fc:home:20001",now,[],[new(2,2,false,"read only")]);
        more.Observe("fc:home:20002",now.AddDays(-8),[],[new(3,1,false,"old")]);
        more.Observe("fc:home:20003",now.AddMinutes(-1),[],[new(4,1,false,"old")]);
        more.Observe("fc:home:20003",now,[],[]);
        var notes=new WorkshopPartPlan.PickupRecords();
        notes.Chest(more,"home",29,1,new(){{1,1}},now);
        Check(notes.ToCheck(1,5)==1 && notes.Describe(1,5).Contains("cannot be traded"),
            "one bound local copy, one possible trade, HQ excluded");
        Check(notes.ToCheck(2,5)==0 && notes.Describe(2,5).Contains("no withdrawal access"),"read-only tab");
        Check(notes.ToCheck(3,5)==0 && notes.Describe(3,5).Contains("old record"),"stale source");
        Check(notes.ToCheck(4,5)==0 && notes.Describe(4,5).Contains("No recorded"),"newer empty page wins");
        notes.Retainer(2,"retainer",2,true);
        Check(notes.ToCheck(2,5)==2 && notes.Describe(2,5).Contains("3 without"),"partial retainer coverage");

        DeliveryItem[] ten=[new(23905,false,2),new(24351,false,2),new(24352,false,2),new(24358,false,2),new(24361,false,2)];
        DeliveryItem[] seven=[new(21796,false,1),new(21797,false,2),new(24352,false,2),new(24358,false,2)];
        DeliveryRelayPlan Route(ManualDeliveryStock pool)=>pool.Relay("home","relay",[new("alt",ten,false)],
            [new("main1",seven,false),new("main2",ten,false)],true,_=>new DeliveryCopies(0,0));
        var empty=new ManualDeliveryStock(_=>new DeliveryCopies(0,0),_=>0,(_,_)=>0){Evidence=[]};
        Check(Route(empty).Stops.Length==0 && empty.Skipped.Count==7 && empty.Skipped.Values.Sum()==27 &&
            empty.Skipped.All(p=>p.Value==records.ToCheck(p.Key.Item,100) &&
                p.Value==empty.Evidence![p.Key].Gaps.Sum(g=>g.Short)),"27 missing in bags, all covered on tab 2");
        DeliveryCopies? Bag(TradeItemKey key){int n=records.ToCheck(key.Item,100);return new DeliveryCopies(n,n);}
        var ready=new ManualDeliveryStock(Bag,_=>0,(_,_)=>0){Evidence=[]};
        var route=Route(ready);
        Check(ready.Skipped.Count==0 && route.Stops.Length==2 && route.Returns.Length==2 &&
            route.Stops[0].Items.Sum(i=>i.Quantity)==10 && route.Stops[1].Items.Sum(i=>i.Quantity)==17,
            "both legs after pickup");
        Check(route.Matches(Route(new(Bag,_=>0,(_,_)=>0))),"preview does not affect launch");
        var partial=new ManualDeliveryStock(_=>new DeliveryCopies(4,3),_=>0,(_,_)=>1){Evidence=[]};
        partial.Allocate([new("a",[new(1,false,5)],false)],true,protectedStock:[new(1,false,2)]);
        var why=partial.Evidence![new(1,false)];
        Check(why.Gaps.Single() is {Held:1,Assigned:1,Short:3} && why.Summary().Contains("1 cannot be traded") &&
            why.Summary().Contains("2 reserved"),"held, untradable and protected are separate");
        var priority=new ManualDeliveryStock(_=>new DeliveryCopies(2,2),_=>0,(_,_)=>0){Evidence=[]};
        priority.Prioritize("upgrade",[new(1,false,2)]);
        priority.Allocate([new("kit",[new(1,false,1)],false),new("upgrade",[new(1,false,2)],false)],true);
        Check(priority.Evidence![new(1,false)].Gaps.Single().Protected==2,"earlier kit sees protected upgrades");
        var handoff=new ManualDeliveryStock(_=>new DeliveryCopies(3,3),_=>0,(_,_)=>0){Evidence=[]};
        handoff.Relay("home","relay",[new("a",[new(1,false,3)],false)],[new("b",[new(1,false,2)],false)],
            true,_=>new DeliveryCopies(1,1));
        Check(handoff.Evidence![new(1,false)].Gaps.Single() is {Earlier:3,Assigned:1,Short:1},
            "earlier stops and second carrier stock");
        Console.WriteLine($"Workshop delivery 1041 · {checks} checks passed");
    }
}
