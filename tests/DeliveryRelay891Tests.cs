using System.Runtime.CompilerServices;
using System.Text.Json;
using EquinoxCompanion;
using D=EquinoxCompanion.SubmarineDelivery;
using K=EquinoxCompanion.SubmarineKits;

internal static class DeliveryRelay891Tests
{
    private static void Check(bool ok,string message)
    {
        if(!ok)throw new Exception("Two-way delivery · "+message);
    }
    private static void Refuses(Action run)
    {
        try{run();}catch(InvalidOperationException){return;}
        throw new Exception("Invalid two-way delivery accepted.");
    }
    private static int Count(DeliveryItem[] items,uint item,bool hq=false)=>
        items.SingleOrDefault(i=>i.ItemId==item && i.Hq==hq)?.Quantity??0;

    [ModuleInitializer] internal static void Run()
    {
        const uint tank=10155,repair=10373;
        DeliveryRoundStop Stop(string id,int n)=>new(id,[new(tank,false,n),new(repair,false,50)],true);
        int? Bag(string id,TradeItemKey key)=>id switch{
            "full"=>300,"home1"=>key.Item==tank?100:20,"home2"=>key.Item==tank?125:50,
            "second"=>key.Item==tank?180:45,_=>0};
        DeliveryRoundStop[] outward=[Stop("second",150),Stop("away",150),Stop("full",150)];
        DeliveryRoundStop[] home=[Stop("home1",150),Stop("home2",150)];
        var route=DeliveryRelayPlan.Build("first","second",outward,home,true,Bag);
        Check(route.Stops.Select(x=>x.Recipient).SequenceEqual(new[]{"away","second"}) &&
            route.Returns.Select(x=>x.Recipient).SequenceEqual(new[]{"home1","home2"}) &&
            !route.Stops[^1].CheckEstate && route.Returns.All(s=>s.CheckEstate),"Load last, then switch direction.");
        var load=route.Stops[^1].Items;
        Check(Count(load,tank)==225 && Count(load,repair)==80 && Count(route.SecondReserve,tank)==150 &&
            Count(route.SecondReserve,repair)==50,"Reserve personal stock and add only 75 tanks and 30 repairs.");
        Check(DeliverySupplyTotal.Missing(Count(load,tank),Bag("second",new(tank,false)))==45,
            "The second carrier receives only the difference.");
        var already=DeliveryRelayPlan.Build("first","second",[],home,true,(id,key)=>id=="second"?999:Bag(id,key));
        Check(already.Stops.Single().Recipient=="second" && already.Returns.Length==2,
            "A stocked second carrier still logs in and confirms live bags.");
        var noBack=DeliveryRelayPlan.Build("first","second",outward[..2],[Stop("full",150)],true,Bag);
        Check(noBack.Returns.Length==0 && noBack.SecondCarrier=="" && noBack.Stops.Length==2,
            "Skip the handoff when all return recipients are stocked.");
        var unknown=DeliveryRelayPlan.Build("first","second",[],home,true,(_,_)=>null);
        Check(Count(unknown.Stops.Single().Items,tank)==300 && Count(unknown.Stops.Single().Items,repair)==100,
            "Unknown bags allow for the full load.");
        var fixedSend=DeliveryRelayPlan.Build("first","second",[],[new("main",
            [new(123,false,4),new(123,true,3)],false)],false,(_,_)=>throw new Exception("Unexpected bag check"));
        Check(Count(fixedSend.Stops[0].Items,123)==4 && Count(fixedSend.Stops[0].Items,123,true)==3,
            "Fixed amounts keep NQ and HQ separate.");
        Check(route.Matches(DeliveryRelayPlan.Build("first","second",outward,home,true,Bag)) &&
            !route.Matches(DeliveryRelayPlan.Build("first","second",outward,home,true,(_,_)=>0)),
            "Recheck the handoff against fresh bags before launch.");
        Refuses(()=>DeliveryRelayPlan.Build("first","second",outward,[Stop("first",10)],true,Bag));
        Refuses(()=>DeliveryRelayPlan.Build("first","second",outward,[Stop("away",10)],true,Bag));

        SharedCharacter Character(string id,string account)=>new(id,"Same Name","World"+id,"DC","Region",account,[],
            AccountId:account,FcId:"fc"+id,FcMember:true,GameAccountKey:account,ContentId:id);
        var contacts=D.Contacts(new(1,default,[new("sir","Sir",[
            Character("1","main"),Character("2","alt"),Character("3","main"),Character("4","alt")])]));
        D.Contact Who(string id)=>contacts.Single(c=>c.Id==id);
        K.Company Company(string id,Dictionary<uint,int> bag)=>new("fc"+id,"FC",1,2,[],[new(id,id,false,false,bag)]);
        var slots=K.Plan([Company("2",new(){[K.Credit]=2}),Company("3",new(){[K.Credit]=1,[K.Hull]=1}),Company("4",new())],false);
        var rows=D.Targets(slots,contacts,[]);
        D.Target To(string id)=>rows.Single(t=>t.Receiver!.Id==id);
        int? Held(string id,TradeItemKey key)=>slots.Single(s=>s.Holder!.Owner==id).Holder!.Counts!.GetValueOrDefault(key.Item);
        var kits=D.Relay(Who("1"),Who("2"),[To("4")],[To("3")],rows,true,Held);
        Check(kits.Stops.Length==2 && kits.Stops[0].Kit?.Fc=="fc4" && kits.Returns.Single().Kit?.Fc=="fc3" &&
            Count(kits.Stops[^1].Items,K.Credit)==4 && Count(kits.Stops[^1].Items,K.Hull)==0 &&
            Count(kits.SecondReserve,K.Credit)==2,"Preserve relay credits, skip held hull and retain FC slot identity.");
        var serialized=JsonSerializer.SerializeToElement(kits,JsonSerializerOptions.Web);
        Check(serialized.GetProperty("secondCarrier").GetString()=="2" &&
            serialized.GetProperty("returns")[0].GetProperty("kit").GetProperty("slots")[0].GetInt32()==2,
            "Journal receives the return recipients in the same plan.");
        Refuses(()=>D.Relay(Who("1"),Who("3"),[To("4")],[To("3")],rows,true,Held));
        Refuses(()=>D.Relay(Who("1"),Who("2"),[To("4")],[To("3") with{Fc="fc4"}],rows,true,Held));
        Console.WriteLine("PASS delivery 891 · automatic carrier handoff for regular and submarine kit deliveries");
    }
}
